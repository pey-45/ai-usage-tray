using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsageTray;

internal sealed record ProviderDefinition(string Id, string Name, string Initials, bool NeedsKey,
    string? IconPrefix = null);

internal sealed record UsageMetric(string Window, double? Percent = null, DateTimeOffset? ResetAt = null,
    bool ShowInWidget = true, string? LabelKey = null)
{
    [JsonIgnore]
    public string Label => Texts.MetricLabel(LabelKey ?? Window);
    [JsonIgnore]
    public string Text => Percent is { } percent
        ? $"{Math.Round(percent, MidpointRounding.AwayFromZero):0}%" : "--";
}
internal sealed record ProviderReading(IReadOnlyList<UsageMetric> Metrics, ProviderError? Error = null,
    DateTimeOffset? RetryAt = null, bool IsDemo = false);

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
    public string DisplayName => Reading.IsDemo ? $"{Definition.Name} {Texts.Demo}" : Definition.Name;
    public string Status => ConnectionStatus(Reading, UpdatedAt is not null);
    public static string ConnectionStatus(ProviderReading reading, bool read) =>
        reading.Error is null && (read || reading.IsDemo) ? Texts.Connected : Texts.NotConnected;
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

    public async Task<ProviderReading> ReadAsync(ProviderDefinition definition)
    {
        var now = DateTimeOffset.Now;
        if (IsBlocked(now))
            return new([], new(ErrorCode.Limited, definition.Name, RetryAt: BlockedUntil), BlockedUntil);
        if (_inProgress) return new([], new(ErrorCode.InProgress));

        _inProgress = true;
        try
        {
            var reading = await Providers.ReadAsync(definition);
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
}

internal enum WidgetLayout { SingleRow, TwoRows }

internal sealed record AlertRule(string ProviderId, string Window, bool Enabled, int Percent);

internal sealed record TrayPreferences(List<ProviderPreference> Providers, bool? DarkMode = null,
    WidgetLayout Layout = WidgetLayout.SingleRow, List<AlertRule>? AlertRules = null,
    AppLanguage Language = AppLanguage.English)
{
    [JsonIgnore]
    public IReadOnlyList<AlertRule> EffectiveAlertRules =>
        AlertRuleCatalog.WithDefaults(AlertRules ?? [], Providers);
}

internal static class ProviderSettings
{
    internal static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI Usage Tray", "settings.json");

    public static AppLanguage LoadLanguageOrDefault()
    {
        try { return Load().Language; }
        catch { return Localization.Detect(); }
    }

    public static TrayPreferences Load(string? path = null)
    {
        path ??= FilePath;
        if (!File.Exists(path)) return new(Normalize([]), Language: Localization.Detect());
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
            return new(Normalize(root.Deserialize<List<ProviderPreference>>()!), Language: Localization.Detect());
        var settings = root.Deserialize<TrayPreferences>() ?? throw new JsonException("Configuración vacía.");
        var providers = Normalize(settings.Providers ?? []);
        if (root.TryGetProperty("AlertsEnabled", out var enabled) && enabled.ValueKind == JsonValueKind.False)
            foreach (var provider in providers)
                provider.AlertsEnabled = false;
        List<AlertRule>? rules = null;
        // Las versiones anteriores guardaban "Label" con textos en español.
        if (root.TryGetProperty("AlertRules", out var rulesElement) && rulesElement.ValueKind == JsonValueKind.Array)
            rules = ReadRules(rulesElement);
        if (rules is null && root.TryGetProperty("AlertPercent", out var percent)
            && percent.ValueKind == JsonValueKind.Number && percent.TryGetInt32(out int threshold))
            rules = AlertRuleCatalog.Defaults(providers, threshold);
        if (rules is not null)
            rules = AlertRuleCatalog.Normalize(rules);
        // Sin idioma guardado se usa el detectado; los valores no válidos ya los resuelve el conversor.
        var language = root.TryGetProperty("Language", out _) ? settings.Language : Localization.Detect();
        return settings with { Providers = providers, AlertRules = rules, Language = language };
    }

    private static List<AlertRule> ReadRules(JsonElement element)
    {
        var rules = new List<AlertRule>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string? providerId = Text(item, "ProviderId");
            string? window = Text(item, "Window") ?? Text(item, "Label");
            if (providerId is null || window is null) continue;
            bool enabled = !item.TryGetProperty("Enabled", out var enabledElement)
                || enabledElement.ValueKind != JsonValueKind.False;
            int percent = AlertRuleCatalog.DefaultPercent;
            if (item.TryGetProperty("Percent", out var percentElement)
                && percentElement.ValueKind == JsonValueKind.Number && percentElement.TryGetInt32(out int value))
                percent = value;
            rules.Add(new(providerId, window, enabled, percent));
        }
        return rules;

        static string? Text(JsonElement item, string name) =>
            item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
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
        new("opencode", "OpenCode Go", "Go", false, "opencode")
    ];

    // El CLI de OpenCode consulta los límites con su propia sesión.
    private const string OpenCodeDistribution = "Ubuntu";
    private const string OpenCodeUsageRoute = "/api/experimental/usage/limits";
    private static readonly TimeSpan OpenCodeTimeout = TimeSpan.FromSeconds(30);

    public static async Task<ProviderReading> ReadAsync(ProviderDefinition definition)
    {
        try
        {
            if (definition.Id == "claude") return FromWindows(await UsageSources.ReadClaudeAsync());
            if (definition.Id == "codex") return FromWindows(await CodexUsageSource.ReadAsync());
            if (definition.Id == "gemini") return await AntigravityUsageSource.ReadAsync();
            if (Environment.GetEnvironmentVariable("AI_USAGE_TRAY_FAKE") == "1"
                && DemoReading(definition.Id, DateTimeOffset.UtcNow) is { } demo) return demo;
            if (definition.Id == "opencode") return await ReadOpenCodeLocalAsync();
            throw new ArgumentException("Proveedor desconocido.");
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException
                                      or FormatException or ArgumentException or OverflowException)
        { return new([], new(ErrorCode.UnrecognizedProvider)); }
    }

    public static async Task<ProviderReading> ReadOpenCodeLocalAsync()
    {
        ProviderReading? windows = null;
        if (FindOpenCodeExecutable() is { } executable)
        {
            windows = await ReadOpenCodeCliAsync(executable, ["api", "GET", OpenCodeUsageRoute],
                SourceKey.OpenCodeWindows);
            if (windows.Error is null) return windows;
        }

        var wsl = await ReadOpenCodeCliAsync(FindWslExecutable(),
            ["-d", OpenCodeDistribution, "--", "bash", "-c",
                $"OPENCODE_DISABLE_AUTOUPDATE=1 exec \"$HOME/.opencode/bin/opencode\" api GET {OpenCodeUsageRoute}"],
            SourceKey.OpenCodeWsl, wsl: true);
        if (wsl.Error is null) return wsl;
        if (wsl.Error.Code == ErrorCode.OpenCodeNotInstalledWsl)
            return windows ?? new([], new(ErrorCode.OpenCodeNotInstalled));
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

    internal static string FindWslExecutable()
    {
        // The System32 launcher can spawn a second wsl.exe, which the single-process job blocks.
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WSL", "wsl.exe");
        if (File.Exists(installed)) return installed;

        var packaged = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "MicrosoftCorporationII.WindowsSubsystemForLinux_8wekyb3d8bbwe", "wsl.exe");
        if (File.Exists(packaged)) return packaged;

        return Path.Combine(Environment.SystemDirectory, "wsl.exe");
    }

    private static async Task<ProviderReading> ReadOpenCodeCliAsync(string executable, string[] arguments,
        string source, bool wsl = false)
    {
        try
        {
            var output = await RunOpenCodeAsync(executable, arguments);
            using var document = JsonDocument.Parse(output);
            return ParseOpenCode(document.RootElement);
        }
        catch (Win32Exception error)
        {
            return new([], error.NativeErrorCode is 2 or 3 && wsl
                ? new(ErrorCode.OpenCodeNotInstalledWsl)
                : new(ErrorCode.CannotRun, source));
        }
        catch (TimeoutException)
        {
            return new([], new(ErrorCode.Timeout, source));
        }
        catch (OpenCodeExitException error)
        {
            return new([], OpenCodeExitError(source, wsl, error.ExitCode));
        }
        catch (Exception error) when (error is JsonException or FormatException
                                      or KeyNotFoundException or ArgumentException or OverflowException)
        {
            return new([], new(ErrorCode.Unrecognized, source));
        }
        catch (InvalidOperationException)
        {
            return new([], new(ErrorCode.NoLimits, source));
        }
    }

    // En WSL, bash sale con 127 cuando no encuentra el CLI de OpenCode.
    internal static ProviderError OpenCodeExitError(string source, bool wsl, int exitCode) =>
        exitCode == 127 && wsl
            ? new(ErrorCode.OpenCodeNotInstalledWsl)
            : new(ErrorCode.NoLimits, source);

    internal static async Task<string> RunOpenCodeAsync(string executable, string[] arguments)
    {
        var startInfo = new ProcessStartInfo(executable);
        startInfo.Environment["OPENCODE_DISABLE_AUTOUPDATE"] = "1";

        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var job = SilentProcessJob.Start(startInfo);
        var process = job.Process;
        job.StandardInput.Close();
        using var timeout = new CancellationTokenSource(OpenCodeTimeout);

        // Hay que vaciar las dos tuberías a la vez: si una se llena, el proceso se queda bloqueado.
        var output = job.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = job.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
        try
        {
            await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token)).WaitAsync(timeout.Token);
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
            Percentage(MetricWindow.Session, 91, now.AddHours(2)),
            Percentage(MetricWindow.Weekly, 78, now.AddDays(3)),
            Percentage(MetricWindow.Monthly, 36, now.AddDays(12))
        ], IsDemo: true),
        _ => null
    };

    internal static ProviderReading FromWindows(UsageReading reading)
    {
        var metrics = new List<UsageMetric>();
        if (reading.Session is { } session) metrics.Add(Percentage(MetricWindow.Session, session.Percent, session.ResetAt));
        if (reading.Week is { } week) metrics.Add(Percentage(MetricWindow.Weekly, week.Percent, week.ResetAt));
        return new(metrics, reading.Error, reading.RetryAt);
    }

    internal static ProviderReading ParseOpenCode(JsonElement root)
    {
        // La API local responde data.go.*.
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("go", out var usage) || usage.ValueKind != JsonValueKind.Object)
            throw new KeyNotFoundException("usage");

        var metrics = new List<UsageMetric>();
        foreach (var (id, windowKey) in new[] {
                     ("rolling", MetricWindow.Session), ("weekly", MetricWindow.Weekly), ("monthly", MetricWindow.Monthly) })
        {
            if (!usage.TryGetProperty(id, out var window) || window.ValueKind == JsonValueKind.Null) continue;
            var percent = window.GetProperty("percent").GetDouble();
            DateTimeOffset? reset = null;
            if (window.TryGetProperty("resetsAt", out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                reset = value.ValueKind == JsonValueKind.Number
                    ? DateTimeOffset.FromUnixTimeMilliseconds(value.GetInt64())
                    : value.GetDateTimeOffset();
            metrics.Add(Percentage(windowKey, percent, reset));
        }
        return metrics.Count == 0
            ? new([], new(ErrorCode.OpenCodeNoLimits))
            : new(metrics);
    }

    private static UsageMetric Percentage(string window, double percent, DateTimeOffset? reset) =>
        double.IsFinite(percent) && percent >= 0 && percent <= 100
            ? new(window, percent, reset)
            : throw new FormatException("Porcentaje inválido.");

    internal sealed class OpenCodeExitException(int exitCode) : Exception
    {
        public int ExitCode { get; } = exitCode;
    }
}
