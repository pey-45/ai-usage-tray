using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UsageTray;

internal sealed record ProviderDefinition(string Id, string Name, string Initials, bool NeedsKey,
    string Help, string? IconPrefix = null, bool AcceptsKey = false);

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
    private TimeSpan NormalInterval => TimeSpan.FromMinutes(Definition.Id is "claude" or "opencode" ? 5 : 1);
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

internal enum WidgetLayout { SingleRow, TwoRows }

internal sealed record AlertRule(string ProviderId, string Label, bool Enabled, int Percent);

internal sealed record TrayPreferences(List<ProviderPreference> Providers, bool? DarkMode = null,
    WidgetLayout Layout = WidgetLayout.SingleRow, bool? AlertsEnabled = null, int? AlertPercent = null,
    int? AlertSeconds = null, bool? AlertPauseOnHover = null, List<AlertRule>? AlertRules = null)
{
    public bool EffectiveAlertsEnabled => AlertsEnabled ?? true;
    public int EffectiveAlertPercent => Math.Clamp(AlertPercent ?? 80, 1, 100);
    public int EffectiveAlertSeconds => Math.Clamp(AlertSeconds ?? 30, 0, 86_400);
    public bool EffectiveAlertPauseOnHover => AlertPauseOnHover ?? true;
    public IReadOnlyList<AlertRule> EffectiveAlertRules => AlertRules is null
        ? AlertRuleCatalog.Defaults(Providers, EffectiveAlertPercent)
        : AlertRuleCatalog.Normalize(AlertRules);
}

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
        new("opencode", "OpenCode Go", "Go", false, "Opcional: usa tu API key de OpenCode Go si la tienes. Sin clave consulta la sesión local de OpenCode en WSL. Muestra sesión, semanal y mensual.", "opencode", AcceptsKey: true)
    ];

    // OpenCode Go no deja una credencial legible en Windows y el plan Go no siempre ofrece una API
    // key en la consola. Si no hay clave se piden los límites a la API local de OpenCode en WSL,
    // que ya refresca el token por su cuenta; si la hay, se usa el endpoint oficial.
    private const string OpenCodeDistribution = "Ubuntu";
    private const string OpenCodeUsageRoute = "/api/experimental/usage/limits";
    private const string OpenCodeUsageEndpoint = "https://opencode.ai/inference/go/v1/usage";
    private static readonly TimeSpan OpenCodeTimeout = TimeSpan.FromSeconds(30);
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
            if (definition.Id == "opencode")
            {
                var key = preference.ReadKey();
                return string.IsNullOrEmpty(key)
                    ? await ReadOpenCodeLocalAsync()
                    : await ReadOpenCodeHttpAsync(key, client, cancellation);
            }
            throw new ArgumentException("Proveedor desconocido.");
        }
        catch (CryptographicException) { return new([], "Vuelve a introducir la API key en este usuario de Windows"); }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException
                                      or FormatException or ArgumentException or OverflowException)
        { return new([], "Respuesta del proveedor inesperada"); }
    }

    private static async Task<ProviderReading> ReadOpenCodeHttpAsync(string key, HttpClient? client,
        CancellationToken cancellation)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, OpenCodeUsageEndpoint);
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
            return ParseOpenCode(document.RootElement);
        }
        catch (OperationCanceledException) { return new([], "La consulta agotó el tiempo"); }
        catch (HttpRequestException error) { return new([], error.StatusCode is { } code ? $"Error HTTP {(int)code}" : "Error de conexión"); }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException
                                      or FormatException or ArgumentException or OverflowException)
        { return new([], "Respuesta del proveedor inesperada"); }
    }

    public static async Task<ProviderReading> ReadOpenCodeLocalAsync()
    {
        try
        {
            var output = await RunOpenCodeAsync();
            using var document = JsonDocument.Parse(output);
            return ParseOpenCode(document.RootElement);
        }
        catch (Win32Exception) { return new([], "No se pudo ejecutar WSL"); }
        catch (FileNotFoundException) { return new([], "No se pudo ejecutar WSL"); }
        catch (TimeoutException) { return new([], "OpenCode tardó demasiado"); }
        catch (OperationCanceledException) { return new([], "OpenCode tardó demasiado"); }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException
                                      or KeyNotFoundException or ArgumentException)
        { return new([], "Sin datos de OpenCode Go"); }
    }

    // WSL ejecuta el CLI de OpenCode con el usuario y el HOME de la distribución, donde vive la
    // sesión ya autorizada. Se oculta la consola para que no parpadee en cada consulta.
    private static async Task<string> RunOpenCodeAsync()
    {
        var startInfo = new ProcessStartInfo("wsl.exe")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in new[] { "-d", OpenCodeDistribution, "--", "bash", "-c",
                     $"exec \"$HOME/.opencode/bin/opencode\" api GET {OpenCodeUsageRoute}" })
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo) ?? throw new Win32Exception();
        using var timeout = new CancellationTokenSource(OpenCodeTimeout);

        // Hay que vaciar las dos tuberías a la vez: si una se llena, el proceso se queda bloqueado.
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token));
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // Puede haber terminado al vencer el plazo.
            catch (Win32Exception) { }
            throw new TimeoutException();
        }

        if (process.ExitCode != 0)
            throw new InvalidOperationException(errors.Result);

        return output.Result;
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
        // La API local responde data.go.*; el endpoint oficial con API key, usage.*.
        JsonElement usage;
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("go", out usage) || usage.ValueKind != JsonValueKind.Object)
        {
            if (!root.TryGetProperty("usage", out usage) || usage.ValueKind != JsonValueKind.Object)
                throw new KeyNotFoundException("usage");
        }

        var metrics = new List<UsageMetric>();
        foreach (var (id, label) in new[] { ("rolling", "Sesión"), ("weekly", "Semanal"), ("monthly", "Mensual") })
        {
            if (!usage.TryGetProperty(id, out var window) || window.ValueKind == JsonValueKind.Null) continue;
            var percent = window.GetProperty("percent").GetDouble();
            DateTimeOffset? reset = null;
            if (window.TryGetProperty("resetsAt", out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                reset = value.ValueKind == JsonValueKind.Number
                    ? DateTimeOffset.FromUnixTimeMilliseconds(value.GetInt64())
                    : value.GetDateTimeOffset();
            metrics.Add(Percentage(label, percent, reset));
        }
        return metrics.Count == 0 ? new([], "El proveedor no devolvió límites") : new(metrics);
    }

    private static UsageMetric Percentage(string label, double percent, DateTimeOffset? reset) =>
        double.IsFinite(percent) && percent >= 0 && percent <= 100
            ? new(label, $"{Math.Round(percent, MidpointRounding.AwayFromZero):0}%", percent, reset)
            : throw new FormatException("Porcentaje inválido.");
}
