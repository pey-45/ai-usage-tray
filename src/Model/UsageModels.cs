using System.Text.Json.Serialization;

namespace UsageTray;

internal sealed record ProviderDefinition(string Id, string Name, string Initials, string? IconPrefix = null);

internal sealed record UsageMetric(string Window, double? Percent = null, DateTimeOffset? ResetAt = null,
    bool ShowInWidget = true, string? LabelKey = null)
{
    [JsonIgnore]
    public string Label => Texts.MetricLabel(LabelKey ?? Window);
    [JsonIgnore]
    public string Text => Percent is { } percent
        ? $"{Math.Round(percent, MidpointRounding.AwayFromZero):0}%" : "--";

    internal static UsageMetric Percentage(string window, double percent, DateTimeOffset? reset) =>
        double.IsFinite(percent) && percent >= 0 && percent <= 100
            ? new(window, percent, reset)
            : throw new FormatException("Porcentaje inválido.");
}

internal sealed record ProviderReading(IReadOnlyList<UsageMetric> Metrics, ProviderError? Error = null,
    DateTimeOffset? RetryAt = null, bool IsDemo = false);

internal static class MetricWindow
{
    public const string Session = "session";
    public const string Weekly = "weekly";
    public const string Monthly = "monthly";
    public const string PartnerSession = "partner-session";
    public const string PartnerWeekly = "partner-weekly";
}

internal static class SourceKey
{
    public const string Claude = "claude";
    public const string ClaudeCode = "claude-code";
    public const string Codex = "codex";
    public const string Agy = "agy";
    public const string Antigravity = "antigravity";
    public const string OpenCodeWindows = "opencode-windows";
    public const string OpenCodeWsl = "opencode-wsl";
    public const string Ollama = "ollama";
}

internal static class ErrorCode
{
    public const string Limited = "limited";
    public const string InProgress = "in-progress";
    public const string UnrecognizedProvider = "unrecognized-provider";
    public const string NotInstalled = "not-installed";
    public const string AntigravityNotInstalled = "antigravity-not-installed";
    public const string CannotRun = "cannot-run";
    public const string Timeout = "timeout";
    public const string NoLimits = "no-limits";
    public const string Unrecognized = "unrecognized";
    public const string OpenCodeNotInstalledWsl = "opencode-not-installed-wsl";
    public const string OpenCodeNotInstalled = "opencode-not-installed";
    public const string OpenCodeNoLimits = "opencode-no-limits";
    public const string OllamaNotRunning = "ollama-not-running";
    public const string OllamaSignedOut = "ollama-signed-out";
    public const string OllamaCloudDisabled = "ollama-cloud-disabled";
    public const string OllamaOutdated = "ollama-outdated";
    public const string OllamaNoLimits = "ollama-no-limits";
    public const string SessionExpired = "session-expired";
    public const string SessionNotStarted = "session-not-started";
    public const string NoPermissionRead = "no-permission-read";
    public const string CredentialsLocked = "credentials-locked";
    public const string ServerTimeout = "server-timeout";
    public const string HttpError = "http-error";
    public const string NoConnection = "no-connection";
    public const string NoPermission = "no-permission";
    public const string ConnectionClosed = "connection-closed";
    public const string QueryRejected = "query-rejected";
    public const string CodexNoLimits = "codex-no-limits";
    public const string ApiKeyMode = "api-key-mode";
    public const string NoQuotas = "no-quotas";
    public const string Network = "network";
    public const string ProcessError = "process-error";
    public const string UnsupportedUsage = "unsupported-usage";
    public const string CheckFailed = "check-failed";
}

// Error propio con clave e identidad estables: el texto se compone al mostrarlo, nunca al leerlo.
internal sealed record ProviderError(string Code, string? Source = null, int? Status = null,
    DateTimeOffset? RetryAt = null)
{
    [JsonIgnore]
    public string Message => Texts.Describe(this);
}
