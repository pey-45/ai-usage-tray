namespace UsageTray;

internal sealed record AlertRule(string ProviderId, string Window, bool Enabled, int Percent);

internal static class AlertRuleCatalog
{
    public const int DefaultPercent = 90;

    public static IReadOnlyList<string> AvailableWindows(string providerId) => providerId switch
    {
        "claude" or "codex" or "gemini" => [MetricWindow.Session, MetricWindow.Weekly],
        "opencode" or "ollama" => [MetricWindow.Session, MetricWindow.Weekly, MetricWindow.Monthly],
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

    private static string? NormalizeWindow(string providerId, string? value)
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
