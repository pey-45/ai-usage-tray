using System.Reflection;
using UsageTray;

internal static class TextsTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    public static void Run()
    {
        var original = Localization.Language;
        try
        {
            foreach (var language in new[] { AppLanguage.Spanish, AppLanguage.English })
            {
                Localization.SetLanguage(language);
                CheckAllProperties(language);
                CheckFormatting(language);
                CheckDescriptions(language);
            }
            Console.WriteLine("OK: every text, source, error and reset range in both languages.");
        }
        finally { Localization.SetLanguage(original); }
    }

    private static void CheckAllProperties(AppLanguage language)
    {
        var properties = typeof(Texts).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(property => property.PropertyType == typeof(string) && property.GetIndexParameters().Length == 0)
            .ToArray();
        Check(properties.Length >= 40, "The texts must expose the full UI vocabulary");
        foreach (var property in properties)
        {
            var value = (string?)property.GetValue(null);
            Check(!string.IsNullOrWhiteSpace(value), $"{property.Name} must have {language} text");
        }
    }

    private static void CheckFormatting(AppLanguage language)
    {
        var now = new DateTimeOffset(2024, 12, 26, 12, 0, 0,
            TimeZoneInfo.Local.GetUtcOffset(new DateTime(2024, 12, 26, 12, 0, 0)));
        bool spanish = language == AppLanguage.Spanish;

        Check(Texts.Window(MetricWindow.Session) == (spanish ? "Sesión" : "Session")
            && Texts.Window(MetricWindow.Weekly) == (spanish ? "Semanal" : "Weekly")
            && Texts.Window(MetricWindow.Monthly) == (spanish ? "Mensual" : "Monthly")
            && Texts.Window(MetricWindow.PartnerSession) == (spanish ? "Claude y GPT · Sesión" : "Claude and GPT · Session")
            && Texts.Window(MetricWindow.PartnerWeekly) == (spanish ? "Claude y GPT · Semanal" : "Claude and GPT · Weekly")
            && Texts.Window("custom") == "custom",
            "Every window must be translated and unknown windows kept");

        Check(Texts.WindowTag(null) == "" && Texts.WindowTag("custom") == ""
            && Texts.WindowTag(MetricWindow.Session) == "S"
            && Texts.WindowTag(MetricWindow.Monthly) == "M"
            && Texts.WindowTag(MetricWindow.Weekly) == (spanish ? "7d" : "W"),
            "Window tags must be short and localized");

        Check(Texts.MetricLabel(null) == ""
            && Texts.MetricLabel("gemini-session") == $"Gemini · {Texts.Window(MetricWindow.Session)}"
            && Texts.MetricLabel("gemini-weekly") == $"Gemini · {Texts.Window(MetricWindow.Weekly)}"
            && Texts.MetricLabel(MetricWindow.Session) == Texts.Window(MetricWindow.Session)
            && Texts.MetricLabel("custom") == "custom",
            "Metric labels must map Gemini keys and fall back to windows");

        string sameDay = Texts.FormatReset(new DateTimeOffset(2024, 12, 26, 21, 10, 0, now.Offset), now);
        string tomorrow = Texts.FormatReset(new DateTimeOffset(2024, 12, 27, 13, 30, 0, now.Offset), now);
        string later = Texts.FormatReset(new DateTimeOffset(2024, 12, 30, 23, 59, 0, now.Offset), now);
        string otherYear = Texts.FormatReset(new DateTimeOffset(2025, 1, 2, 8, 5, 0, now.Offset), now);
        Check(sameDay.StartsWith(spanish ? "Reinicio " : "Resets ", StringComparison.Ordinal)
            && tomorrow.Contains(spanish ? "mañana" : "tomorrow", StringComparison.Ordinal)
            && later.Contains("30", StringComparison.Ordinal)
            && otherYear.Contains("2025", StringComparison.Ordinal),
            "Reset formatting must cover today, tomorrow and later dates with their year when needed");

        string withoutNow = Texts.FormatReset(DateTimeOffset.Now.AddHours(1), null);
        Check(withoutNow.Length > 0, "Reset formatting must work without an explicit now");

        Check(Texts.AlertsSingleTitle("Claude").Contains("Claude", StringComparison.Ordinal)
            && Texts.AlertsFor("Claude").Contains("Claude", StringComparison.Ordinal)
            && Texts.ThresholdFor("Sesión").Contains("Sesión", StringComparison.Ordinal)
            && Texts.NotConnectedWith("detalle").Contains("detalle", StringComparison.Ordinal),
            "Formatted texts must include their arguments");
    }

    private static void CheckDescriptions(AppLanguage language)
    {
        bool spanish = language == AppLanguage.Spanish;
        string[] codes = [
            ErrorCode.Limited, ErrorCode.InProgress, ErrorCode.UnrecognizedProvider, ErrorCode.NotInstalled,
            ErrorCode.AntigravityNotInstalled, ErrorCode.CannotRun, ErrorCode.Timeout, ErrorCode.NoLimits,
            ErrorCode.Unrecognized, ErrorCode.OpenCodeNotInstalledWsl, ErrorCode.OpenCodeNotInstalled,
            ErrorCode.OpenCodeNoLimits, ErrorCode.OllamaNotRunning, ErrorCode.OllamaSignedOut,
            ErrorCode.OllamaCloudDisabled, ErrorCode.OllamaOutdated, ErrorCode.OllamaNoLimits,
            ErrorCode.SessionExpired, ErrorCode.SessionNotStarted,
            ErrorCode.NoPermissionRead, ErrorCode.CredentialsLocked, ErrorCode.ServerTimeout,
            ErrorCode.HttpError, ErrorCode.NoConnection, ErrorCode.NoPermission, ErrorCode.ConnectionClosed,
            ErrorCode.QueryRejected, ErrorCode.CodexNoLimits, ErrorCode.ApiKeyMode, ErrorCode.NoQuotas,
            ErrorCode.Network, ErrorCode.ProcessError, ErrorCode.UnsupportedUsage, ErrorCode.CheckFailed,
            "unknown-code"
        ];
        var now = new DateTimeOffset(2024, 12, 26, 12, 0, 0,
            TimeZoneInfo.Local.GetUtcOffset(new DateTime(2024, 12, 26, 12, 0, 0)));
        foreach (string code in codes)
        {
            var message = Texts.Describe(new ProviderError(code, SourceKey.Claude, 503, now.AddHours(1)), now);
            Check(!string.IsNullOrWhiteSpace(message), $"Error {code} must have {language} text");
        }
        Check(Texts.Describe(new ProviderError("unknown-code"), now) ==
            (spanish ? "Error desconocido" : "Unknown error"),
            "Unknown error codes must be described generically");

        string anonymous = Texts.Describe(new ProviderError(ErrorCode.NotInstalled));
        Check(anonymous.Contains(spanish ? "el proveedor" : "the provider", StringComparison.Ordinal),
            "Errors without a source must name the provider generically");
        var named = new HashSet<string>();
        foreach (string? source in new[]
                 {
                     SourceKey.Claude, SourceKey.ClaudeCode, SourceKey.Codex, SourceKey.Agy,
                     SourceKey.Antigravity, SourceKey.OpenCodeWindows, SourceKey.OpenCodeWsl, "custom-source"
                 })
        {
            var message = Texts.Describe(new ProviderError(ErrorCode.NotInstalled, source));
            // Cada origen se nombra: el texto no es el genérico y no coincide con el de otro origen.
            Check(message != anonymous && named.Add(message), $"Errors must name the source '{source}'");
        }

        Check(Texts.Describe(new ProviderError(ErrorCode.HttpError)).Contains(" 0", StringComparison.Ordinal),
            "Missing HTTP statuses must render as zero");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude, RetryAt: now.AddHours(1)), now)
            .Contains(spanish ? "13:00" : "1:00 PM", StringComparison.Ordinal),
            "Same-day limits must render the local 24-hour or 12-hour time");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude, RetryAt: now.AddDays(1)), now)
            .Contains(spanish ? "mañana" : "tomorrow", StringComparison.Ordinal),
            "Next-day limits must say tomorrow");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude, RetryAt: now.AddDays(4)), now)
            .Contains(spanish ? "30/12" : "12/30", StringComparison.Ordinal),
            "Later limits must include the date");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude, RetryAt: now.AddYears(1).AddDays(1)),
                now).Contains("2025", StringComparison.Ordinal),
            "Limits beyond the current year must include the year");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude), now).Length > 0,
            "Limits without a retry time must still be described");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude)).Length > 0,
            "Limits without any time must fall back to the current clock");
    }
}
