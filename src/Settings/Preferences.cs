using System.Text.Json.Serialization;

namespace UsageTray;

internal sealed class ProviderPreference
{
    public string Id { get; set; } = "";
    public bool Enabled { get; set; }
    public bool AlertsEnabled { get; set; } = true;
}

internal enum WidgetLayout { SingleRow, TwoRows }

internal sealed record TrayPreferences(List<ProviderPreference> Providers, bool? DarkMode = null,
    WidgetLayout Layout = WidgetLayout.SingleRow, List<AlertRule>? AlertRules = null,
    AppLanguage Language = AppLanguage.English)
{
    [JsonIgnore]
    public IReadOnlyList<AlertRule> EffectiveAlertRules =>
        AlertRuleCatalog.WithDefaults(AlertRules ?? [], Providers);
}
