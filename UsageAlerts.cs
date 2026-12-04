using System.Globalization;

namespace UsageTray;

internal sealed record UsageAlertNotice(string ProviderId, string ProviderName, IReadOnlyList<string> Details);

internal static class AlertRuleCatalog
{
    public static bool IsAlertable(string label) =>
        label.Contains("Sesión", StringComparison.OrdinalIgnoreCase)
        || label.Contains("Semanal", StringComparison.OrdinalIgnoreCase)
        || label.Contains("Mensual", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> DefaultLabels(string providerId) => providerId switch
    {
        "claude" => ["Sesión", "Semanal"],
        "codex" => ["Sesión", "Semanal"],
        "gemini" => ["Gemini · Sesión", "Gemini · Semanal"],
        "opencode" => ["Sesión", "Semanal", "Mensual"],
        _ => []
    };

    public static IReadOnlyList<string> AvailableLabels(ProviderState provider)
    {
        var labels = new List<string>();
        foreach (var label in provider.Reading.Metrics.Where(metric => metric.ShowInWidget && IsAlertable(metric.Label))
                     .Select(metric => metric.Label))
            if (!labels.Contains(label))
                labels.Add(label);
        foreach (var label in DefaultLabels(provider.Definition.Id))
            if (!labels.Contains(label))
                labels.Add(label);
        return labels.OrderBy(WindowOrder).ThenBy(label => label, StringComparer.CurrentCulture).ToArray();
    }

    public static List<AlertRule> Defaults(IEnumerable<ProviderPreference> providers, int percent)
    {
        int threshold = Math.Clamp(percent, 1, 100);
        return providers.SelectMany(provider => DefaultLabels(provider.Id).Select(label =>
            new AlertRule(provider.Id, label,
                label.Contains("Semanal", StringComparison.OrdinalIgnoreCase)
                || label.Contains("Mensual", StringComparison.OrdinalIgnoreCase), threshold))).ToList();
    }

    public static List<AlertRule> Normalize(IEnumerable<AlertRule> rules)
    {
        var result = new List<AlertRule>();
        foreach (var rule in rules)
        {
            if (rule is null || string.IsNullOrWhiteSpace(rule.Label) || !IsAlertable(rule.Label)
                || !Providers.All.Any(provider => provider.Id == rule.ProviderId))
                continue;
            var normalized = rule with { Percent = Math.Clamp(rule.Percent, 1, 100) };
            int existing = result.FindIndex(item =>
                item.ProviderId == normalized.ProviderId && item.Label == normalized.Label);
            if (existing >= 0) result[existing] = normalized;
            else result.Add(normalized);
        }
        return result;
    }

    private static int WindowOrder(string label) =>
        label.Contains("Sesión", StringComparison.OrdinalIgnoreCase) ? 0
        : label.Contains("Semanal", StringComparison.OrdinalIgnoreCase) ? 1
        : label.Contains("Mensual", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
}

internal sealed class UsageAlertTracker
{
    private readonly HashSet<string> _notified = [];

    public bool Enabled { get; set; } = true;

    public IReadOnlyList<UsageAlertNotice> Check(IEnumerable<ProviderState> providers,
        IReadOnlyList<AlertRule> rules, DateTimeOffset now)
    {
        if (!Enabled) return [];
        var normalized = AlertRuleCatalog.Normalize(rules);
        var notices = new List<UsageAlertNotice>();
        foreach (var provider in providers)
        {
            if (provider.Reading.Error is not null || provider.Reading.IsDemo) continue;
            var providerRules = normalized.Where(rule => rule.ProviderId == provider.Definition.Id).ToArray();
            if (providerRules.Length == 0) continue;
            var details = new List<string>();
            foreach (var metric in provider.Reading.Metrics)
            {
                var rule = providerRules.FirstOrDefault(item => item.Label == metric.Label);
                if (rule is not { Enabled: true } || metric.Percent is not { } percent || percent < rule.Percent)
                    continue;
                string window = metric.ResetAt is { } reset
                    ? reset.UtcTicks.ToString(CultureInfo.InvariantCulture)
                    : FallbackWindow(metric.Label, now);
                string key = $"{provider.Definition.Id}|{metric.Label}|{window}|{rule.Percent}";
                if (!_notified.Add(key)) continue;
                details.Add(metric.ResetAt is { } resetAt
                    ? $"{metric.Label} {metric.Text} · {ProviderPanel.FormatReset(resetAt, now)}"
                    : $"{metric.Label} {metric.Text}");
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
        if (label.Contains("Mensual", StringComparison.OrdinalIgnoreCase))
            return "mes-" + local.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (label.Contains("Semanal", StringComparison.OrdinalIgnoreCase))
            return $"semana-{ISOWeek.GetYear(local)}-{ISOWeek.GetWeekOfYear(local):00}";
        return "dia-" + local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
