using UsageTray;

internal static class AlertsTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    public static void Run()
    {
        Localization.SetLanguage(AppLanguage.Spanish);
        TestRuleCatalog();
        TestAlertText();
        TestTracker();
        Localization.SetLanguage(AppLanguage.Spanish);
        Console.WriteLine("OK: alert rules, notification text and periods without reset dates.");
    }

    private static void TestRuleCatalog()
    {
        Check(AlertRuleCatalog.AvailableWindows("unknown").Count == 0,
            "Unknown providers must expose no alert windows");
        Check(AlertRuleCatalog.AvailableWindows("opencode").SequenceEqual(
                [MetricWindow.Session, MetricWindow.Weekly, MetricWindow.Monthly]),
            "OpenCode must expose session, weekly and monthly windows");

        Check(AlertRuleCatalog.AlertWindow("opencode", new UsageMetric(MetricWindow.Monthly, 50)) == MetricWindow.Monthly
            && AlertRuleCatalog.AlertWindow("opencode",
                new UsageMetric(MetricWindow.Monthly, 50, ShowInWidget: false)) is null
            && AlertRuleCatalog.AlertWindow("claude", new UsageMetric(MetricWindow.Monthly, 50)) is null,
            "Only visible, supported windows may alert");

        var providers = new[]
        {
            new ProviderPreference { Id = "claude" }, new ProviderPreference { Id = "opencode" },
            new ProviderPreference { Id = "unknown" }
        };
        var defaults = AlertRuleCatalog.Defaults(providers);
        Check(defaults.Count == 5 && defaults.All(rule => rule.Enabled && rule.Percent == 90),
            "Default rules must cover every supported window of known providers");
        Check(AlertRuleCatalog.Defaults(providers, 0).All(rule => rule.Percent == 1)
            && AlertRuleCatalog.Defaults(providers, 500).All(rule => rule.Percent == 100),
            "Default thresholds must be clamped");

        var saved = new List<AlertRule> { new("claude", MetricWindow.Session, false, 70) };
        var withDefaults = AlertRuleCatalog.WithDefaults(saved, providers);
        Check(withDefaults.Count == 5
            && withDefaults.Single(rule => rule.ProviderId == "claude" && rule.Window == MetricWindow.Session)
                == saved[0],
            "Saved rules must win over the defaults");

        var normalized = AlertRuleCatalog.Normalize([
            null!,
            new("unknown", MetricWindow.Session, true, 90),
            new("claude", "bogus", true, 90),
            new("claude", MetricWindow.Monthly, true, 90),
            new("gemini", "Gemini · Sesión", true, 0),
            new("gemini", "Gemini · Mensual", true, 90),
            new("opencode", "Mensual", false, 1000),
            new("opencode", "Mensual", true, 150),
            new("opencode", " Semanal ", true, 80),
            new("opencode", "5 horas", true, 90),
            new("opencode", MetricWindow.Session, true, 95)
        ]);
        Check(normalized.SequenceEqual([
                new AlertRule("gemini", MetricWindow.Session, true, 1),
                new AlertRule("opencode", MetricWindow.Monthly, true, 100),
                new AlertRule("opencode", MetricWindow.Weekly, true, 80),
                new AlertRule("opencode", MetricWindow.Session, true, 95)
            ]),
            "Rules must normalize legacy labels, duplicates, thresholds and invalid windows");
    }

    private static void TestAlertText()
    {
        var now = new DateTimeOffset(2024, 12, 26, 12, 0, 0,
            TimeZoneInfo.Local.GetUtcOffset(new DateTime(2024, 12, 26, 12, 0, 0)));
        var empty = UsageAlertText.Build([], now);
        Check(empty.Title == "Cerca del límite de uso" && empty.Body == "",
            "An empty notification must keep the generic title and no body");

        var single = UsageAlertText.Build([
            new UsageAlertNotice("Claude", [
                new UsageAlertDetail(MetricWindow.Session, "95%", now.AddHours(2)),
                new UsageAlertDetail(MetricWindow.Weekly, "90%", null)
            ])
        ], now);
        Check(single.Title == "Claude: cerca del límite"
            && single.Body == "Sesión 95% · Reinicio 14:00\nSemanal 90%",
            "A single provider must name it and list every detail");

        var several = UsageAlertText.Build([
            new UsageAlertNotice("Claude", [new UsageAlertDetail(MetricWindow.Session, "95%", null)]),
            new UsageAlertNotice("Codex", [new UsageAlertDetail(MetricWindow.Weekly, "91%", now.AddDays(1))])
        ], now);
        Check(several.Title == "Cerca del límite de uso"
            && several.Body == "Claude · Sesión 95%\nCodex · Semanal 91% · Reinicio mañana 12:00",
            "Several providers must prefix each detail with their name");
    }

    private static void TestTracker()
    {
        var definition = ProviderSources.All.Single(provider => provider.Id == "opencode");
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var state = new ProviderState(definition, new() { Id = definition.Id, Enabled = true, AlertsEnabled = true })
        {
            Reading = new([new UsageMetric(MetricWindow.Monthly, 95, null)])
        };
        AlertRule[] rules = [new("opencode", MetricWindow.Monthly, true, 90)];
        var tracker = new UsageAlertTracker();
        Check(tracker.Check([state], rules, now).Single().Details.Single().Window == MetricWindow.Monthly,
            "A monthly limit without a reset date must alert");
        Check(tracker.Check([state], rules, now).Count == 0,
            "The same month must not alert twice");
        Check(tracker.Check([state], rules, now.AddMonths(1)).Count == 1,
            "A new month must alert again");

        state.Reading = new([new UsageMetric(MetricWindow.Session, 95, null)]);
        rules = [new("opencode", MetricWindow.Session, true, 90)];
        var daily = new UsageAlertTracker();
        Check(daily.Check([state], rules, now).Count == 1 && daily.Check([state], rules, now).Count == 0,
            "A session limit without a reset date must alert once per day");
        Check(daily.Check([state], rules, now.AddDays(1)).Count == 1,
            "A new day must alert again");

        state.Reading = new([new UsageMetric(MetricWindow.Weekly, 95, null)]);
        rules = [new("opencode", MetricWindow.Weekly, true, 90)];
        var weekly = new UsageAlertTracker();
        Check(weekly.Check([state], rules, now).Count == 1 && weekly.Check([state], rules, now).Count == 0,
            "A weekly limit without a reset date must alert once per week");
        Check(weekly.Check([state], rules, now.AddDays(7)).Count == 1,
            "A new week must alert again");
    }
}
