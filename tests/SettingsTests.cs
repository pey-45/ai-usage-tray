using System.Globalization;
using System.Text.Json;
using UsageTray;

internal static class SettingsTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    public static void Run()
    {
        var originalCulture = CultureInfo.CurrentUICulture;
        string dir = Path.Combine(Path.GetTempPath(), "UsageTray-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("es-ES");
            string path = Path.Combine(dir, "settings.json");
            Check(SettingsStore.Load(path) is { Providers.Count: > 0, Language: AppLanguage.Spanish },
                "A missing settings file must use the detected language and default providers");
            Check(SettingsStore.Normalize([null!, new() { Id = "claude", Enabled = true }, new() { Id = "claude" },
                    new() { Id = "unknown" }]).Count == ProviderSources.All.Length,
                "Null, duplicate and unknown preferences must be normalized");
            Check(SettingsStore.Normalize([new() { Id = "opencode", Enabled = true }])[0].Id == "opencode",
                "Saved provider order must be preserved");

            File.WriteAllText(path, "{}");
            var empty = SettingsStore.Load(path);
            Check(empty.Providers.Count == ProviderSources.All.Length && empty.AlertRules is null,
                "Settings without providers must get the defaults");

            File.WriteAllText(path, "null");
            Exception? emptySettings = null;
            try { SettingsStore.Load(path); } catch (Exception error) { emptySettings = error; }
            Check(emptySettings is JsonException, "A null settings document must be rejected");

            File.WriteAllText(path, "not json");
            Exception? corrupt = null;
            try { SettingsStore.Load(path); } catch (Exception error) { corrupt = error; }
            Check(corrupt is JsonException, "Corrupt settings must not be silently ignored");

            File.WriteAllText(path, """[{"Id":"codex","Enabled":true}]""");
            Check(SettingsStore.Load(path).Providers[0].Id == "codex",
                "The legacy provider array must still load");

            File.WriteAllText(path, """
            {"Providers":[{"Id":"claude","Enabled":true,"AlertsEnabled":true}],
             "AlertsEnabled":true,
             "AlertRules":[
               {"ProviderId":null,"Window":"session","Enabled":true,"Percent":90},
               {"ProviderId":"claude","Window":null,"Enabled":true,"Percent":90},
               {"ProviderId":"claude","Label":"Sesión","Enabled":false,"Percent":75},
               {"ProviderId":"opencode","Window":"Mensual","Enabled":true,"Percent":90},
               {"ProviderId":"opencode","Window":"Semanal","Enabled":true},
               {"ProviderId":"opencode","Window":"5 horas","Percent":50}
             ]}
            """);
            var withRules = SettingsStore.Load(path);
            Check(withRules.Providers[0].AlertsEnabled && withRules.AlertRules is { } rules
                && rules.SequenceEqual([
                    new AlertRule("claude", MetricWindow.Session, false, 75),
                    new AlertRule("opencode", MetricWindow.Monthly, true, AlertRuleCatalog.DefaultPercent),
                    new AlertRule("opencode", MetricWindow.Weekly, true, AlertRuleCatalog.DefaultPercent),
                    new AlertRule("opencode", MetricWindow.Session, true, 50)
                ]),
                "Legacy and partial alert rules must migrate without inventing invalid ones");

            File.WriteAllText(path, """{"Providers":[],"AlertPercent":70}""");
            Check(SettingsStore.Load(path).EffectiveAlertRules.All(rule => rule.Percent == 70),
                "A legacy global percentage must seed the default rules");
            File.WriteAllText(path, """{"Providers":[],"AlertPercent":"high"}""");
            Check(SettingsStore.Load(path).AlertRules is null,
                "A non-numeric global percentage must be ignored");
            File.WriteAllText(path, """{"Providers":[],"AlertPercent":70.5}""");
            Check(SettingsStore.Load(path).AlertRules is null,
                "A fractional global percentage must be ignored");

            foreach (var (json, expected) in new[]
                     {
                         ("1", AppLanguage.Spanish), ("2", AppLanguage.English), ("0", AppLanguage.Spanish),
                         ("\"es\"", AppLanguage.Spanish), ("\"español\"", AppLanguage.Spanish),
                         ("\"english\"", AppLanguage.English), ("\"en\"", AppLanguage.English),
                         ("\"inglés\"", AppLanguage.English), ("\"english\"", AppLanguage.English),
                         ("true", AppLanguage.Spanish), ("null", AppLanguage.Spanish)
                     })
            {
                File.WriteAllText(path, "{\"Providers\":[],\"Language\":" + json + "}");
                Check(SettingsStore.Load(path).Language == expected,
                    $"Saved language {json} must become {expected}");
            }
            File.WriteAllText(path, """{"Providers":[]}""");
            Check(SettingsStore.Load(path).Language == AppLanguage.Spanish,
                "A missing language must use the detected Windows language");

            File.WriteAllText(path, """{"Providers":[],"Language":"English"}""");
            Check(SettingsStore.LoadLanguageOrDefault(path) == AppLanguage.English,
                "The startup language must read the saved language");
            File.WriteAllText(path, "{not json");
            Check(SettingsStore.LoadLanguageOrDefault(path) == AppLanguage.Spanish,
                "The startup language must fall back to the detected one");
            Check(SettingsStore.LoadLanguageOrDefault(Path.Combine(dir, "absent.json")) == AppLanguage.Spanish,
                "The startup language must fall back when the file is missing");

            var preferences = new TrayPreferences(SettingsStore.Normalize([]), true, WidgetLayout.TwoRows,
                [new AlertRule("claude", MetricWindow.Session, true, 80)], AppLanguage.English);
            string nested = Path.Combine(dir, "nested", "settings.json");
            SettingsStore.Save(preferences, nested);
            var loaded = SettingsStore.Load(nested);
            Check(loaded.DarkMode == true && loaded.Layout == WidgetLayout.TwoRows
                && loaded.Language == AppLanguage.English
                && loaded.AlertRules is { Count: 1 }
                && loaded.AlertRules[0] == new AlertRule("claude", MetricWindow.Session, true, 80),
                "Saved preferences must survive a reload");
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
            Directory.Delete(dir, true);
        }
        Console.WriteLine("OK: settings migration, languages, corrupt files and persistence.");
    }
}
