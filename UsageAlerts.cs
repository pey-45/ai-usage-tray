using System.Globalization;

namespace UsageTray;

internal sealed record UsageAlertDetail(string Window, string PercentText, DateTimeOffset? ResetAt);
internal sealed record UsageAlertNotice(string ProviderId, string ProviderName, IReadOnlyList<UsageAlertDetail> Details);

internal static class AlertRuleCatalog
{
    public const int DefaultPercent = 90;

    public static IReadOnlyList<string> AvailableWindows(string providerId) => providerId switch
    {
        "claude" or "codex" or "gemini" => [MetricWindow.Session, MetricWindow.Weekly],
        "opencode" => [MetricWindow.Session, MetricWindow.Weekly, MetricWindow.Monthly],
        _ => []
    };

    public static string? AlertWindow(string providerId, UsageMetric metric) =>
        metric.ShowInWidget && AvailableWindows(providerId).Contains(metric.Window) ? metric.Window : null;

    public static List<AlertRule> Defaults(IEnumerable<ProviderPreference> providers, int percent = DefaultPercent)
    {
        int threshold = Math.Clamp(percent, 1, 100);
        return providers.SelectMany(provider => AvailableWindows(provider.Id).Select(window =>
            new AlertRule(provider.Id, window, true, threshold))).ToList();
    }

    // Saved rules win; any provider/window pair without one (e.g. a provider added later) gets the default.
    public static List<AlertRule> WithDefaults(IEnumerable<AlertRule> rules, IEnumerable<ProviderPreference> providers)
    {
        var result = Normalize(rules);
        foreach (var rule in Defaults(providers))
            if (!result.Any(item => item.ProviderId == rule.ProviderId && item.Window == rule.Window))
                result.Add(rule);
        return result;
    }

    public static List<AlertRule> Normalize(IEnumerable<AlertRule> rules)
    {
        var result = new List<AlertRule>();
        foreach (var rule in rules)
        {
            if (rule is null || NormalizeWindow(rule.ProviderId, rule.Window) is not { } window)
                continue;
            var normalized = rule with { Window = window, Percent = Math.Clamp(rule.Percent, 1, 100) };
            int existing = result.FindIndex(item =>
                item.ProviderId == normalized.ProviderId && item.Window == normalized.Window);
            if (existing >= 0) result[existing] = normalized;
            else result.Add(normalized);
        }
        return result;
    }

    internal static string? NormalizeWindow(string providerId, string? value)
    {
        const string geminiPrefix = "Gemini · ";
        if (providerId == "gemini" && value?.StartsWith(geminiPrefix, StringComparison.Ordinal) == true)
            value = value[geminiPrefix.Length..];
        // Acepta tanto los identificadores nuevos como las etiquetas guardadas por versiones anteriores.
        string? window = value?.Trim() switch
        {
            "Sesión" or "5 horas" or MetricWindow.Session => MetricWindow.Session,
            "Semanal" or MetricWindow.Weekly => MetricWindow.Weekly,
            "Mensual" or MetricWindow.Monthly => MetricWindow.Monthly,
            _ => null
        };
        return window is not null && AvailableWindows(providerId).Contains(window) ? window : null;
    }
}

internal sealed class UsageAlertTracker
{
    private readonly HashSet<string> _notified = [];

    public IReadOnlyList<UsageAlertNotice> Check(IEnumerable<ProviderState> providers,
        IReadOnlyList<AlertRule> rules, DateTimeOffset now)
    {
        var normalized = AlertRuleCatalog.Normalize(rules);
        var notices = new List<UsageAlertNotice>();
        foreach (var provider in providers)
        {
            if (!provider.Preference.AlertsEnabled || provider.Reading.Error is not null || provider.Reading.IsDemo)
                continue;
            var providerRules = normalized.Where(rule => rule.ProviderId == provider.Definition.Id).ToArray();
            if (providerRules.Length == 0) continue;
            var details = new List<UsageAlertDetail>();
            foreach (var metric in provider.Reading.Metrics)
            {
                var window = AlertRuleCatalog.AlertWindow(provider.Definition.Id, metric);
                if (window is null) continue;
                var rule = providerRules.FirstOrDefault(item => item.Window == window);
                if (rule is not { Enabled: true } || metric.Percent is not { } percent || percent < rule.Percent)
                    continue;
                string period = metric.ResetAt is { } reset
                    ? reset.UtcTicks.ToString(CultureInfo.InvariantCulture)
                    : FallbackWindow(window, now);
                string key = $"{provider.Definition.Id}|{window}|{period}|{rule.Percent}";
                if (!_notified.Add(key)) continue;
                details.Add(new(window, metric.Text, metric.ResetAt));
            }
            if (details.Count > 0)
                notices.Add(new(provider.Definition.Id, provider.Definition.Name, details));
        }
        return notices;
    }

    private static string FallbackWindow(string window, DateTimeOffset now)
    {
        // Sin fecha de reinicio, evita repetir el aviso en cada consulta y vuelve a avisar
        // cuando cambia el día, la semana o el mes.
        var local = now.ToLocalTime().DateTime;
        if (window == MetricWindow.Monthly)
            return "mes-" + local.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (window == MetricWindow.Weekly)
            return $"semana-{ISOWeek.GetYear(local)}-{ISOWeek.GetWeekOfYear(local):00}";
        return "dia-" + local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}

internal static class UsageAlertText
{
    // Una notificación de Windows muestra el título y unas pocas líneas de texto.
    public static (string Title, string Body) Build(IReadOnlyList<UsageAlertNotice> notices,
        DateTimeOffset? now = null)
    {
        if (notices.Count == 1)
            return (Texts.AlertsSingleTitle(notices[0].ProviderName), DetailLines(notices[0].Details, now));
        return (Texts.AlertsSeveralTitle, string.Join("\n", notices.SelectMany(notice =>
            DetailLines(notice.Details, now).Split('\n').Select(detail => $"{notice.ProviderName} · {detail}"))));
    }

    private static string DetailLines(IReadOnlyList<UsageAlertDetail> details, DateTimeOffset? now) =>
        string.Join("\n", details.Select(detail => detail.ResetAt is { } reset
            ? $"{Texts.Window(detail.Window)} {detail.PercentText} · {Texts.FormatReset(reset, now)}"
            : $"{Texts.Window(detail.Window)} {detail.PercentText}"));
}
