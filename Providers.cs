using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsageTray;

internal sealed record ProviderDefinition(string Id, string Name, string Initials, bool NeedsKey,
    string? IconPrefix = null, bool AcceptsKey = false);

internal sealed record UsageMetric(string Label, string Text, double? Percent = null, DateTimeOffset? ResetAt = null,
    bool ShowInWidget = true);
internal sealed record ProviderReading(IReadOnlyList<UsageMetric> Metrics, string? Error = null, DateTimeOffset? RetryAt = null,
    bool IsDemo = false);

internal static class UsageError
{
    // Hora local concreta; añade el día cuando el reintento no cae hoy.
    public static string RetryMoment(DateTimeOffset retryAt, DateTimeOffset? now = null)
    {
        var target = retryAt.ToLocalTime();
        var today = (now ?? DateTimeOffset.Now).ToLocalTime().Date;
        string time = target.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (target.Date == today)
            return $"las {time}";
        if (target.Date == today.AddDays(1))
            return $"mañana a las {time}";
        string date = target.Year == today.Year
            ? target.ToString("dd/MM", CultureInfo.InvariantCulture)
            : target.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        return $"el {date} a las {time}";
    }

    public static string Limited(string reason, DateTimeOffset retryAt, DateTimeOffset? now = null) =>
        $"{reason} hasta {RetryMoment(retryAt, now)}";
}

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
    public string Status => ConnectionStatus(Reading, UpdatedAt is not null);
    public static string ConnectionStatus(ProviderReading reading, bool read) =>
        reading.Error is null && (read || reading.IsDemo) ? "Conectado" : "No conectado";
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
    public bool InProgress => _inProgress;
    private bool _inProgress;

    public bool IsBlocked(DateTimeOffset now) => now < BlockedUntil;
    public bool CanRead(DateTimeOffset now) => !_inProgress && !IsBlocked(now);

    public async Task<ProviderReading> ReadAsync(ProviderDefinition definition, ProviderPreference preference,
        HttpClient? client = null)
    {
        var now = DateTimeOffset.Now;
        if (IsBlocked(now))
            return new([], UsageError.Limited($"{definition.Name} limitó las consultas", BlockedUntil, now), BlockedUntil);
        if (_inProgress) return new([], "Consulta en curso");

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
    public bool AlertsEnabled { get; set; } = true;
    public string? ProtectedKey { get; set; }

    public string ReadKey() => string.IsNullOrEmpty(ProtectedKey) ? "" : Encoding.UTF8.GetString(
        ProtectedData.Unprotect(Convert.FromBase64String(ProtectedKey), null, DataProtectionScope.CurrentUser));

    public void SetKey(string key) => ProtectedKey = string.IsNullOrWhiteSpace(key) ? null : Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), null, DataProtectionScope.CurrentUser));
}

internal enum WidgetLayout { SingleRow, TwoRows }

internal sealed record AlertRule(string ProviderId, string Label, bool Enabled, int Percent);

internal sealed record TrayPreferences(List<ProviderPreference> Providers, bool? DarkMode = null,
    WidgetLayout Layout = WidgetLayout.SingleRow, List<AlertRule>? AlertRules = null)
{
    [JsonIgnore]
    public IReadOnlyList<AlertRule> EffectiveAlertRules =>
        AlertRuleCatalog.WithDefaults(AlertRules ?? [], Providers);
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
        var providers = Normalize(settings.Providers ?? []);
        if (root.TryGetProperty("AlertsEnabled", out var enabled) && enabled.ValueKind == JsonValueKind.False)
            foreach (var provider in providers)
                provider.AlertsEnabled = false;
        var rules = settings.AlertRules;
        if (rules is null && root.TryGetProperty("AlertPercent", out var percent)
            && percent.ValueKind == JsonValueKind.Number && percent.TryGetInt32(out int threshold))
            rules = AlertRuleCatalog.Defaults(providers, threshold);
        else if (rules is not null)
            rules = AlertRuleCatalog.Normalize(rules);
        return settings with { Providers = providers, AlertRules = rules };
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
        new("claude", "Claude", "Cl", false, "claude"),
        new("codex", "Codex", "Cx", false, "codex"),
        new("gemini", "Antigravity", "Ag", false, "antigravity"),
        new("opencode", "OpenCode Go", "Go", false, "opencode", AcceptsKey: true)
    ];

    // Sin clave guardada, el CLI de OpenCode consulta los límites con su propia sesión.
    private const string OpenCodeDistribution = "Ubuntu";
    private const string OpenCodeUsageRoute = "/api/experimental/usage/limits";
    private const string OpenCodeNotInstalledWsl = "OpenCode no está instalado en WSL";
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
        { return new([], "Respuesta del proveedor no reconocida"); }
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
        ProviderReading? windows = null;
        if (FindOpenCodeExecutable() is { } executable)
        {
            windows = await ReadOpenCodeCliAsync(executable, ["api", "GET", OpenCodeUsageRoute],
                "OpenCode en Windows");
            if (windows.Error is null) return windows;
        }

        var wsl = await ReadOpenCodeCliAsync("wsl.exe",
            ["-d", OpenCodeDistribution, "--", "bash", "-c",
                $"exec \"$HOME/.opencode/bin/opencode\" api GET {OpenCodeUsageRoute}"], "OpenCode en WSL");
        if (wsl.Error is null) return wsl;
        if (wsl.Error == OpenCodeNotInstalledWsl)
            return windows ?? new([], "OpenCode no está instalado en Windows ni en WSL");
        return windows ?? wsl;
    }

    private static string? FindOpenCodeExecutable()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(path => path.Trim().Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Concat([Path.Combine(profile, ".local", "bin"), Path.Combine(roaming, "npm")]);
        foreach (var path in paths)
        {
            var executable = Path.Combine(path, "opencode.exe");
            if (File.Exists(executable)) return executable;

            // npm añade un .cmd al PATH, pero el paquete incluye el ejecutable nativo.
            executable = Path.Combine(path, "node_modules", "@opencode", "cli", "bin", "opencode.exe");
            if (File.Exists(executable)) return executable;
        }
        return null;
    }

    private static async Task<ProviderReading> ReadOpenCodeCliAsync(string executable, string[] arguments,
        string source)
    {
        try
        {
            var output = await RunOpenCodeAsync(executable, arguments);
            using var document = JsonDocument.Parse(output);
            return ParseOpenCode(document.RootElement);
        }
        catch (Win32Exception error)
        {
            return new([], error.NativeErrorCode is 2 or 3 && executable == "wsl.exe"
                ? OpenCodeNotInstalledWsl
                : $"No se pudo ejecutar {source}");
        }
        catch (TimeoutException)
        {
            return new([], $"{source} no respondió a tiempo");
        }
        catch (OpenCodeExitException error)
        {
            return new([], OpenCodeExitError(source, executable == "wsl.exe", error.ExitCode));
        }
        catch (Exception error) when (error is JsonException or FormatException
                                      or KeyNotFoundException or ArgumentException or OverflowException)
        {
            return new([], $"Respuesta de {source} no reconocida");
        }
        catch (InvalidOperationException)
        {
            return new([], $"{source} no devolvió los límites");
        }
    }

    // En WSL, bash sale con 127 cuando no encuentra el CLI de OpenCode.
    internal static string OpenCodeExitError(string source, bool wsl, int exitCode) =>
        exitCode == 127 && wsl ? OpenCodeNotInstalledWsl : $"{source} no devolvió los límites";

    internal static async Task<string> RunOpenCodeAsync(string executable, string[] arguments)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo) ?? throw new Win32Exception();
        using var timeout = new CancellationTokenSource(OpenCodeTimeout);

        // Hay que vaciar las dos tuberías a la vez: si una se llena, el proceso se queda bloqueado.
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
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
            throw new OpenCodeExitException(process.ExitCode);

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
        return metrics.Count == 0
            ? new([], "OpenCode Go no devolvió límites")
            : new(metrics);
    }

    private static UsageMetric Percentage(string label, double percent, DateTimeOffset? reset) =>
        double.IsFinite(percent) && percent >= 0 && percent <= 100
            ? new(label, $"{Math.Round(percent, MidpointRounding.AwayFromZero):0}%", percent, reset)
            : throw new FormatException("Porcentaje inválido.");

    internal sealed class OpenCodeExitException(int exitCode) : Exception
    {
        public int ExitCode { get; } = exitCode;
    }
}
