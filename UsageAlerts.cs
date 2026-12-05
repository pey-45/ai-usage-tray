using System.Globalization;

namespace UsageTray;

internal sealed record UsageAlertNotice(string ProviderId, string ProviderName, IReadOnlyList<string> Details);

internal static class AlertRuleCatalog
{
    public const int DefaultPercent = 90;

    public static IReadOnlyList<string> AvailableLabels(string providerId) => providerId switch
    {
        "claude" or "codex" or "gemini" => ["Sesión", "Semanal"],
        "opencode" => ["Sesión", "Semanal", "Mensual"],
        _ => []
    };

    public static string? MetricWindow(string providerId, UsageMetric metric) =>
        metric.ShowInWidget ? NormalizeLabel(providerId, metric.Label) : null;

    public static List<AlertRule> Defaults(IEnumerable<ProviderPreference> providers, int percent = DefaultPercent)
    {
        int threshold = Math.Clamp(percent, 1, 100);
        return providers.SelectMany(provider => AvailableLabels(provider.Id).Select(label =>
            new AlertRule(provider.Id, label, true, threshold))).ToList();
    }

    // Saved rules win; any provider/window pair without one (e.g. a provider added later) gets the default.
    public static List<AlertRule> WithDefaults(IEnumerable<AlertRule> rules, IEnumerable<ProviderPreference> providers)
    {
        var result = Normalize(rules);
        foreach (var rule in Defaults(providers))
            if (!result.Any(item => item.ProviderId == rule.ProviderId && item.Label == rule.Label))
                result.Add(rule);
        return result;
    }

    public static List<AlertRule> Normalize(IEnumerable<AlertRule> rules)
    {
        var result = new List<AlertRule>();
        foreach (var rule in rules)
        {
            if (rule is null || NormalizeLabel(rule.ProviderId, rule.Label) is not { } label)
                continue;
            var normalized = rule with { Label = label, Percent = Math.Clamp(rule.Percent, 1, 100) };
            int existing = result.FindIndex(item =>
                item.ProviderId == normalized.ProviderId && item.Label == normalized.Label);
            if (existing >= 0) result[existing] = normalized;
            else result.Add(normalized);
        }
        return result;
    }

    private static string? NormalizeLabel(string providerId, string? label)
    {
        const string geminiPrefix = "Gemini · ";
        if (providerId == "gemini" && label?.StartsWith(geminiPrefix, StringComparison.Ordinal) == true)
            label = label[geminiPrefix.Length..];
        return label is not null && AvailableLabels(providerId).Contains(label) ? label : null;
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
            var details = new List<string>();
            foreach (var metric in provider.Reading.Metrics)
            {
                var label = AlertRuleCatalog.MetricWindow(provider.Definition.Id, metric);
                if (label is null) continue;
                var rule = providerRules.FirstOrDefault(item => item.Label == label);
                if (rule is not { Enabled: true } || metric.Percent is not { } percent || percent < rule.Percent)
                    continue;
                string window = metric.ResetAt is { } reset
                    ? reset.UtcTicks.ToString(CultureInfo.InvariantCulture)
                    : FallbackWindow(label, now);
                string key = $"{provider.Definition.Id}|{label}|{window}|{rule.Percent}";
                if (!_notified.Add(key)) continue;
                details.Add(metric.ResetAt is { } resetAt
                    ? $"{label} {metric.Text} · {ProviderPanel.FormatReset(resetAt, now)}"
                    : $"{label} {metric.Text}");
            }
            if (details.Count > 0)
                notices.Add(new(provider.Definition.Id, provider.Definition.Name, details));
        }
        return notices;
    }

    private static string FallbackWindow(string label, DateTimeOffset now)
    {
        // Sin fecha de reinicio, evita repetir el aviso en cada consulta y vuelve a avisar
        // cuando cambia el día, la semana o el mes.
        var local = now.ToLocalTime().DateTime;
        if (label == "Mensual")
            return "mes-" + local.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (label == "Semanal")
            return $"semana-{ISOWeek.GetYear(local)}-{ISOWeek.GetWeekOfYear(local):00}";
        return "dia-" + local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}

internal static class UsageAlertText
{
    // Una notificación de Windows muestra el título y unas pocas líneas de texto.
    public static (string Title, string Body) Build(IReadOnlyList<UsageAlertNotice> notices)
    {
        if (notices.Count == 1)
            return ($"{notices[0].ProviderName}: cerca del límite", string.Join("\n", notices[0].Details));
        return ("Cerca del límite de uso", string.Join("\n", notices.SelectMany(notice =>
            notice.Details.Select(detail => $"{notice.ProviderName} · {detail}"))));
    }
}
