using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UsageTray;

internal sealed record ProviderDefinition(string Id, string Name, string Initials, bool NeedsKey,
    string Help, string? IconPrefix = null);

internal sealed record UsageMetric(string Label, string Text, double? Percent = null, DateTimeOffset? ResetAt = null,
    bool ShowInWidget = true);
internal sealed record ProviderReading(IReadOnlyList<UsageMetric> Metrics, string? Error = null, DateTimeOffset? RetryAt = null,
    bool IsDemo = false);

internal sealed class ProviderState(ProviderDefinition definition, ProviderPreference preference, ProviderQueries? queries = null)
{
    public ProviderDefinition Definition { get; } = definition;
    public ProviderPreference Preference { get; } = preference;
    public ProviderReading Reading { get; set; } = new([]);
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public ProviderQueries Queries { get; } = queries ?? new ProviderQueries();
    private TimeSpan NormalInterval => TimeSpan.FromMinutes(Definition.Id == "claude" ? 5 : 1);
    private TimeSpan? _interval;
    public string DisplayName => Reading.IsDemo ? $"{Definition.Name} (demo)" : Definition.Name;
    public string Status => Reading.Error ?? (Reading.IsDemo ? "Datos de demo" : UpdatedAt is null ? "Sin consultar" : "Conectado");
    public bool ShouldRead(DateTimeOffset now, bool manual) => Preference.Enabled && Queries.CanRead(now) && (manual || now >= DueAt);

    public void ScheduleNext(ProviderReading reading, DateTimeOffset startedAt, DateTimeOffset completedAt)
    {
        _interval = reading.Error is null ? NormalInterval
            : TimeSpan.FromMinutes(Math.Min((_interval ?? NormalInterval).TotalMinutes * 2, 15));
        DueAt = reading.RetryAt ?? (reading.Error is null ? startedAt : completedAt).Add(_interval.Value);
    }
}

internal sealed class ProviderQueries
{
    public DateTimeOffset BlockedUntil { get; private set; }
    private bool _inProgress;

    public bool CanRead(DateTimeOffset now) => !_inProgress && now >= BlockedUntil;

    public async Task<ProviderReading> ReadAsync(ProviderDefinition definition, ProviderPreference preference,
        HttpClient? client = null)
    {
        if (DateTimeOffset.Now < BlockedUntil)
            return new([], $"Consulta limitada hasta las {BlockedUntil.ToLocalTime():HH:mm:ss}", BlockedUntil);
        if (_inProgress) return new([], "Ya hay una consulta en curso");

        _inProgress = true;
        try
        {
            var reading = await Providers.ReadAsync(definition, preference, client);
            if (reading.RetryAt is { } retryAt) BlockedUntil = retryAt;
            return reading;
        }
        finally { _inProgress = false; }
    }
}

internal sealed class ProviderPreference
{
    public string Id { get; set; } = "";
    public bool Enabled { get; set; }
    public string? ProtectedKey { get; set; }

    public string ReadKey() => string.IsNullOrEmpty(ProtectedKey) ? "" : Encoding.UTF8.GetString(
        ProtectedData.Unprotect(Convert.FromBase64String(ProtectedKey), null, DataProtectionScope.CurrentUser));

    public void SetKey(string key) => ProtectedKey = string.IsNullOrWhiteSpace(key) ? null : Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), null, DataProtectionScope.CurrentUser));
}

internal sealed record TrayPreferences(List<ProviderPreference> Providers, bool? DarkMode = null);

internal static class ProviderSettings
{
    internal static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI Usage Tray", "settings.json");

    public static TrayPreferences Load(string? path = null)
    {
        path ??= FilePath;
        if (!File.Exists(path)) return new(Normalize([]));
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
            return new(Normalize(root.Deserialize<List<ProviderPreference>>()!));
        var settings = root.Deserialize<TrayPreferences>() ?? throw new JsonException("Configuración vacía.");
        return settings with { Providers = Normalize(settings.Providers ?? []) };
    }

    internal static List<ProviderPreference> Normalize(IEnumerable<ProviderPreference> saved)
    {
        var result = new List<ProviderPreference>();
        foreach (var preference in saved)
            if (preference is not null && Providers.All.Any(p => p.Id == preference.Id) && result.All(p => p.Id != preference.Id))
                result.Add(preference);
        foreach (var provider in Providers.All)
            if (result.All(p => p.Id != provider.Id))
                result.Add(new() { Id = provider.Id, Enabled = provider.Id is "claude" or "codex" });
        return result;
    }

    public static void Save(TrayPreferences preferences, string? path = null)
    {
        path ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(preferences, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, path, overwrite: true);
    }
}

internal static class Providers
{
    public static readonly ProviderDefinition[] All = [
        new("claude", "Claude", "Cl", false, "Usa la sesión de Claude Code. Inicia sesión con claude auth login.", "claude"),
        new("codex", "Codex", "Cx", false, "Usa la sesión de ChatGPT de Codex Desktop o CLI.", "codex"),
        new("gemini", "Gemini", "Gm", false, "Usa la sesión de Antigravity CLI (agy). Inicia sesión una vez abriendo agy; después se consulta solo, sin gastar cuota.", "gemini"),
        new("opencode", "OpenCode Go", "Go", true, "Introduce tu API key de OpenCode Go. Muestra sesión, semanal y mensual.", "opencode")
    ];
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<ProviderReading> ReadAsync(ProviderDefinition definition, ProviderPreference preference,
        HttpClient? client = null, CancellationToken cancellation = default)
    {
        try
        {
            if (definition.Id == "claude") return FromWindows(await UsageSources.ReadClaudeAsync());
            if (definition.Id == "codex") return FromWindows(await CodexUsageSource.ReadAsync());
            if (definition.Id == "gemini") return await AntigravityUsageSource.ReadAsync();
            if (Environment.GetEnvironmentVariable("AI_USAGE_TRAY_FAKE") == "1"
                && DemoReading(definition.Id, DateTimeOffset.UtcNow) is { } demo) return demo;
            var key = preference.ReadKey();
            if (string.IsNullOrEmpty(key)) return new([], "Falta la API key, abre Configuración → Proveedores");
            using var request = new HttpRequestMessage(HttpMethod.Get, definition.Id switch {
                "opencode" => "https://opencode.ai/inference/go/v1/usage",
                _ => throw new ArgumentException("Proveedor desconocido.")
            });
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await (client ?? Client).SendAsync(request, cancellation);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = response.Headers.RetryAfter;
                var at = retry?.Date ?? DateTimeOffset.Now.Add(retry?.Delta ?? TimeSpan.FromMinutes(5));
                return new([], "Consultas limitadas temporalmente", at);
            }
            if (response.StatusCode == HttpStatusCode.Unauthorized) return new([], "API key no válida o caducada");
            if (response.StatusCode == HttpStatusCode.Forbidden) return new([], "La clave no tiene acceso; comprueba el plan y los permisos");
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellation);
            return definition.Id switch {
                "opencode" => ParseOpenCode(document.RootElement),
                _ => throw new ArgumentException("Proveedor desconocido.")
            };
        }
        catch (CryptographicException) { return new([], "Vuelve a introducir la API key en este usuario de Windows"); }
        catch (OperationCanceledException) { return new([], "La consulta agotó el tiempo"); }
        catch (HttpRequestException error) { return new([], error.StatusCode is { } code ? $"Error HTTP {(int)code}" : "Error de conexión"); }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException
                                      or FormatException or ArgumentException or OverflowException)
        { return new([], "Respuesta del proveedor inesperada"); }
    }

    private static ProviderReading? DemoReading(string id, DateTimeOffset now) => id switch
    {
        "opencode" => new([
            Percentage("Sesión", 91, now.AddHours(2)),
            Percentage("Semanal", 78, now.AddDays(3)),
            Percentage("Mensual", 36, now.AddDays(12))
        ], IsDemo: true),
        _ => null
    };

    internal static ProviderReading FromWindows(UsageReading reading)
    {
        var metrics = new List<UsageMetric>();
        if (reading.Session is { } session) metrics.Add(Percentage("Sesión", session.Percent, session.ResetAt));
        if (reading.Week is { } week) metrics.Add(Percentage("Semanal", week.Percent, week.ResetAt));
        return new(metrics, reading.Error, reading.RetryAt);
    }

    internal static ProviderReading ParseOpenCode(JsonElement root)
    {
        var usage = root.GetProperty("usage");
        var metrics = new List<UsageMetric>();
        foreach (var (id, label) in new[] { ("rolling", "Sesión"), ("weekly", "Semanal"), ("monthly", "Mensual") })
        {
            if (!usage.TryGetProperty(id, out var window) || window.ValueKind == JsonValueKind.Null) continue;
            var percent = window.GetProperty("percent").GetDouble();
            DateTimeOffset? reset = window.TryGetProperty("resetsAt", out var value) && value.ValueKind != JsonValueKind.Null
                ? value.GetDateTimeOffset() : null;
            metrics.Add(Percentage(label, percent, reset));
        }
        return metrics.Count == 0 ? new([], "El proveedor no devolvió límites") : new(metrics);
    }

    private static UsageMetric Percentage(string label, double percent, DateTimeOffset? reset) =>
        double.IsFinite(percent) && percent >= 0 && percent <= 100
            ? new(label, $"{Math.Round(percent, MidpointRounding.AwayFromZero):0}%", percent, reset)
            : throw new FormatException("Porcentaje inválido.");
}
