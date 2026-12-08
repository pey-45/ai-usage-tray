using System.Globalization;
using System.Text.Json;
using UsageTray;

internal static class LocalizationTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    public static void Run()
    {
        var originalLanguage = Localization.Language;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            Check(Localization.Detect(CultureInfo.GetCultureInfo("es-ES")) == AppLanguage.Spanish,
                "Spanish UI cultures must select Spanish");
            Check(Localization.Detect(CultureInfo.GetCultureInfo("es-MX")) == AppLanguage.Spanish,
                "Regional Spanish variants must select Spanish");
            Check(Localization.Detect(CultureInfo.GetCultureInfo("es-419")) == AppLanguage.Spanish,
                "The Latin American regional variant must select Spanish");
            Check(Localization.Detect(CultureInfo.GetCultureInfo("en-GB")) == AppLanguage.English,
                "English UI cultures must select English");
            Check(Localization.Detect(CultureInfo.GetCultureInfo("fr-FR")) == AppLanguage.English,
                "Untranslated UI cultures must fall back to English");

            TestPersistence();
            TestFormatting();
            TestAlerts();
            Console.WriteLine("OK: language detection, persistence, formatting and alert identities.");
        }
        finally
        {
            Localization.SetLanguage(originalLanguage);
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    private static void TestPersistence()
    {
        string temporary = Path.Combine(Path.GetTempPath(), "UsageTray-language-" + Guid.NewGuid() + ".json");
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("es-ES");
            var preferences = new TrayPreferences(ProviderSettings.Normalize([]), Language: AppLanguage.English);
            ProviderSettings.Save(preferences, temporary);
            Check(File.ReadAllText(temporary).Contains("\"Language\": \"English\"", StringComparison.Ordinal),
                "Saved settings must write English explicitly");
            Check(ProviderSettings.Load(temporary).Language == AppLanguage.English,
                "An explicit English language preference must survive a save and reload");

            ProviderSettings.Save(preferences with { Language = AppLanguage.Spanish }, temporary);
            Check(File.ReadAllText(temporary).Contains("\"Language\": \"Spanish\"", StringComparison.Ordinal),
                "Saved settings must accept Spanish");

            File.WriteAllText(temporary, """{"Providers":[{"Id":"claude","Enabled":true}]}""");
            var withoutLanguage = ProviderSettings.Load(temporary);
            Check(withoutLanguage.Language == AppLanguage.Spanish,
                "Settings without a language must use the detected Windows language");
            Check(withoutLanguage.Providers.Count == Providers.All.Length,
                "Settings without a language must not be lost");

            File.WriteAllText(temporary, """{"Providers":[],"Language":"System"}""");
            var oldSystem = ProviderSettings.Load(temporary);
            Check(oldSystem.Language == AppLanguage.Spanish,
                "The old System value must use the detected Windows language");
            Check(oldSystem.Providers.Count == Providers.All.Length,
                "An old System value must not lose the settings file");

            File.WriteAllText(temporary, """{"Providers":[],"Language":0}""");
            Check(ProviderSettings.Load(temporary).Language == AppLanguage.Spanish,
                "Numeric values other than 1 and 2 must use the detected language");

            File.WriteAllText(temporary, """{"Providers":[],"Language":"unsupported"}""");
            Check(ProviderSettings.Load(temporary).Language == AppLanguage.Spanish,
                "Unknown saved language values must fall back to the detected language");

            File.WriteAllText(temporary, """{"Providers":[],"Language":2}""");
            Check(ProviderSettings.Load(temporary).Language == AppLanguage.English,
                "Numeric language value 2 must select English");

            File.WriteAllText(temporary, """{"Providers":[],"Language":"English"}""");
            Check(ProviderSettings.Load(temporary).Language == AppLanguage.English,
                "English must be kept even when Windows is Spanish");

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            File.WriteAllText(temporary, """{"Providers":[]}""");
            Check(ProviderSettings.Load(temporary).Language == AppLanguage.English,
                "A missing language must default to English when Windows is not Spanish");

            File.Delete(temporary);
            Check(ProviderSettings.Load(temporary).Language == AppLanguage.English,
                "A missing settings file must use the detected language");
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalUiCulture;
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static void TestFormatting()
    {
        var now = new DateTimeOffset(2024, 12, 26, 12, 0, 0,
            TimeZoneInfo.Local.GetUtcOffset(new DateTime(2024, 12, 26, 12, 0, 0)));
        Localization.SetLanguage(AppLanguage.Spanish);
        Check(Texts.WindowTag(MetricWindow.Session) == "S"
            && Texts.WindowTag(MetricWindow.Weekly) == "7d"
            && Texts.WindowTag(MetricWindow.Monthly) == "M",
            "Spanish metric tags must avoid W for the weekly window");
        Check(ProviderPanel.FormatReset(new DateTimeOffset(2024, 12, 26, 21, 10, 0, now.Offset), now) == "Reinicio 21:10",
            "Spanish same-day resets must keep the 24-hour time");
        Check(ProviderPanel.FormatReset(new DateTimeOffset(2024, 12, 27, 13, 30, 0, now.Offset), now) == "Reinicio mañana 13:30",
            "Spanish next-day resets must say mañana");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude,
                RetryAt: new DateTimeOffset(2024, 12, 26, 9, 0, 0, now.Offset)), now)
                == "Claude limitó las consultas hasta las 09:00",
            "Spanish same-day limits must show the real source and only the local time");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude,
                RetryAt: new DateTimeOffset(2024, 12, 27, 9, 0, 0, now.Offset)), now)
                == "Claude limitó las consultas hasta mañana a las 09:00",
            "Spanish next-day limits must use mañana and 24-hour time");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude,
                RetryAt: new DateTimeOffset(2024, 12, 30, 9, 0, 0, now.Offset)), now)
                == "Claude limitó las consultas hasta el 30/12 a las 09:00",
            "Spanish later limits must use day/month order and 24-hour time");

        Localization.SetLanguage(AppLanguage.English);
        Check(Texts.WindowTag(MetricWindow.Session) == "S"
            && Texts.WindowTag(MetricWindow.Weekly) == "W"
            && Texts.WindowTag(MetricWindow.Monthly) == "M",
            "English metric tags must stay S/W/M");
        Check(ProviderPanel.FormatReset(new DateTimeOffset(2024, 12, 26, 21, 10, 0, now.Offset), now) == "Resets 9:10 PM",
            "English same-day resets must use the 12-hour clock");
        Check(ProviderPanel.FormatReset(new DateTimeOffset(2024, 12, 27, 13, 30, 0, now.Offset), now) == "Resets tomorrow 1:30 PM",
            "English next-day resets must say tomorrow");
        Check(ProviderPanel.FormatReset(new DateTimeOffset(2024, 12, 30, 23, 59, 0, now.Offset), now) == "Resets Mon 12/30 11:59 PM",
            "English later resets must use the English weekday and month/day order");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude,
                RetryAt: new DateTimeOffset(2024, 12, 26, 9, 0, 0, now.Offset)), now)
                == "Claude limited queries until 9:00 AM",
            "English same-day limits must use the 12-hour clock");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude,
                RetryAt: new DateTimeOffset(2024, 12, 27, 9, 0, 0, now.Offset)), now)
                == "Claude limited queries until tomorrow at 9:00 AM",
            "English next-day limits must say tomorrow");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude,
                RetryAt: new DateTimeOffset(2024, 12, 30, 9, 0, 0, now.Offset)), now)
                == "Claude limited queries until 12/30 at 9:00 AM",
            "English later limits must use month/day order and 12-hour time");
    }

    private static void TestAlerts()
    {
        var now = new DateTimeOffset(2024, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var provider = new ProviderState(Providers.All.Single(item => item.Id == "opencode"),
            new ProviderPreference { Id = "opencode", Enabled = true, AlertsEnabled = true })
        {
            Reading = new([new(MetricWindow.Weekly, 90, now.AddDays(2))])
        };
        var rules = new List<AlertRule> { new("opencode", MetricWindow.Weekly, true, 90) };

        Localization.SetLanguage(AppLanguage.Spanish);
        var tracker = new UsageAlertTracker();
        var spanish = tracker.Check([provider], rules, now);
        Check(spanish.Count == 1 && spanish[0].Details[0].Window == MetricWindow.Weekly,
            "The Spanish run must alert on the stable window identifier");
        Check(UsageAlertText.Build(spanish, now).Title == "OpenCode Go: cerca del límite",
            "The Spanish notification title must be localized");

        Localization.SetLanguage(AppLanguage.English);
        Check(tracker.Check([provider], rules, now).Count == 0,
            "Changing language must not re-fire the same saved alert window");
        var english = new UsageAlertTracker().Check([provider], rules, now);
        Check(english.Count == 1 && UsageAlertText.Build(english, now).Body.StartsWith("Weekly 90%", StringComparison.Ordinal),
            "A later English run must render the same stable alert in English");

        string temporary = Path.Combine(Path.GetTempPath(), "UsageTray-alert-language-" + Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(temporary, """
            {"Providers":[{"Id":"opencode","Enabled":true}],"Language":"English","AlertRules":[
              {"ProviderId":"opencode","Label":"Sesión","Enabled":true,"Percent":75},
              {"ProviderId":"opencode","Label":"Semanal","Enabled":false,"Percent":85},
              {"ProviderId":"opencode","Label":"Mensual","Enabled":true,"Percent":90}
            ]}
            """);
            var migrated = ProviderSettings.Load(temporary);
            Check(migrated.Language == AppLanguage.English
                && migrated.EffectiveAlertRules.Take(3).SequenceEqual([
                    new AlertRule("opencode", MetricWindow.Session, true, 75),
                    new AlertRule("opencode", MetricWindow.Weekly, false, 85),
                    new AlertRule("opencode", MetricWindow.Monthly, true, 90)
                ]), "Spanish legacy rule labels must migrate to stable window identifiers");
            ProviderSettings.Save(migrated, temporary);
            string json = File.ReadAllText(temporary);
            Check(!json.Contains("\"Sesión\"", StringComparison.Ordinal)
                && !json.Contains("\"Semanal\"", StringComparison.Ordinal)
                && !json.Contains("\"Mensual\"", StringComparison.Ordinal)
                && json.Contains("\"Window\": \"session\"", StringComparison.Ordinal),
                "Saved rules must use stable identifiers rather than localized labels");
        }
        finally { File.Delete(temporary); }

        Localization.SetLanguage(AppLanguage.English);
        Check(new ProviderError(ErrorCode.Timeout, SourceKey.Codex).Message == "Codex did not respond in time",
            "Structured provider errors must be translated when displayed");
        Check(new UsageMetric(MetricWindow.Session, 10, LabelKey: "gemini-session").Label == "Gemini · Session"
            && new ProviderError(ErrorCode.Limited, "Claude", RetryAt: now).Message.StartsWith("Claude limited queries until",
                StringComparison.Ordinal),
            "Metric labels and limited-query messages must be localized without changing their identities");
    }
}
