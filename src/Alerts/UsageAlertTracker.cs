using System.Globalization;

namespace UsageTray;

internal sealed record UsageAlertDetail(string Window, string PercentText, DateTimeOffset? ResetAt);
internal sealed record UsageAlertNotice(string ProviderName, IReadOnlyList<UsageAlertDetail> Details);

internal sealed class UsageAlertTracker
{
    private readonly HashSet<string> _notified = [];

    public IReadOnlyList<UsageAlertNotice> Check(IEnumerable<ProviderState> providers,
        IReadOnlyList<AlertRule> rules, DateTimeOffset now)
    {
        var notices = new List<UsageAlertNotice>();
        foreach (var provider in providers)
        {
            if (!provider.Preference.AlertsEnabled || provider.Reading.Error is not null || provider.Reading.IsDemo)
                continue;
            var providerRules = rules.Where(rule => rule.ProviderId == provider.Definition.Id).ToArray();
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
                notices.Add(new(provider.Definition.Name, details));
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
