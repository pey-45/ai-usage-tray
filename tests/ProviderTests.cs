using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using UsageTray;

internal static class ProviderTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    public static async Task RunAsync()
    {
        Localization.SetLanguage(AppLanguage.Spanish);
        await CheckDemoAsync();
        using var go = JsonDocument.Parse("""
        {"location":{},"data":{"go":{"rolling":{"percent":30,"resetsAt":1764349200000},
        "weekly":{"percent":100,"resetsAt":1764547200000},"monthly":{"percent":50,"resetsAt":null}}},"budgets":[]}
        """);
        var reading = OpenCodeSource.Parse(go.RootElement);
        Check(reading.Metrics.Count == 3 && reading.Metrics[0].Label == "Sesión" && reading.Metrics[0].Percent == 30
            && reading.Metrics[1].Label == "Semanal" && reading.Metrics[2].Label == "Mensual" && reading.Metrics[2].ResetAt is null,
            "Go windows, labels or null resets");
        var fromCodex = CodexSource.ParseLimits(JsonDocument.Parse("""
        {"rateLimits":{"primary":{"windowDurationMins":300,"usedPercent":40,"resetsAt":null},
        "secondary":{"windowDurationMins":10080,"usedPercent":70,"resetsAt":null}}}
        """).RootElement, DateTimeOffset.UtcNow);
        Check(fromCodex.Metrics[0].Label == "Sesión" && fromCodex.Metrics[1].Label == "Semanal",
            "Claude/Codex metric labels must use Sesión and Semanal");
        using var absent = JsonDocument.Parse("""{"data":{"go":{}}}""");
        Check(OpenCodeSource.Parse(absent.RootElement).Error is not null, "Absent Go windows shown as zero");

        Check(ProviderSources.All.All(p => p.Id != "openrouter")
              && ProviderSources.All.Any(p => p.Id == "ollama"),
            "OpenRouter must stay removed and Ollama Cloud must be available");
        var preferences = SettingsStore.Normalize([
            new() { Id = "opencode", Enabled = true }, new() { Id = "openrouter", Enabled = true },
            new() { Id = "ollama", Enabled = true }, new() { Id = "unknown", Enabled = true },
            new() { Id = "opencode", Enabled = false }
        ]);
        Check(preferences.Count == ProviderSources.All.Length && preferences[0].Id == "opencode", "Order, unknown IDs or duplicates");
        var started = DateTimeOffset.UtcNow;
        var hidden = new ProviderState(ProviderSources.All[1], new() { Id = "codex", Enabled = false });
        Check(hidden.ShouldRead(started, false), "Hidden providers must keep polling in the background");
        hidden.ScheduleNext(new([]), started, started);
        Check(!hidden.ShouldRead(started.AddMinutes(4), false) && hidden.ShouldRead(started.AddMinutes(5), false),
            "Hidden providers poll every 5 minutes");
        var failing = new ProviderState(ProviderSources.All[0], new() { Id = "claude", Enabled = true });
        var failure = new ProviderReading([], new(ErrorCode.NoConnection));
        failing.ScheduleNext(failure, started, started);
        Check(failing.DueAt == started.AddSeconds(30), "First retry after an error must be quick");
        failing.ScheduleNext(failure, started, started);
        Check(failing.DueAt == started.AddMinutes(1), "Retries must back off");
        for (int i = 0; i < 10; i++) failing.ScheduleNext(failure, started, started);
        Check(failing.DueAt == started.AddMinutes(15), "Retries must stop growing at 15 minutes");
        failing.ScheduleNext(new([]), started, started);
        failing.ScheduleNext(failure, started, started);
        Check(failing.DueAt == started.AddSeconds(30), "A success must reset the retry delay");
        var limited = new ProviderState(ProviderSources.All[0], new() { Id = "claude", Enabled = true });
        limited.ScheduleNext(new([], new(ErrorCode.Limited), started.AddMinutes(20)), started, started);
        Check(limited.DueAt == started.AddMinutes(20), "Retry-After must win over the quick retry");

        string cachePath = Path.Combine(Path.GetTempPath(), "UsageTray-cache-" + Guid.NewGuid() + ".json");
        try
        {
            var source = new ProviderState(ProviderSources.All[0], new() { Id = "claude", Enabled = true })
            {
                Reading = new([new("five_hour", 42, started.AddHours(1)), new("seven_day", 10, started.AddMinutes(-1))]),
                UpdatedAt = started
            };
            var demo = new ProviderState(ProviderSources.All[1], new() { Id = "codex" })
            {
                Reading = new([new("five_hour", 5, started.AddHours(1))], IsDemo: true), UpdatedAt = started
            };
            ReadingCache.Save([source, demo], cachePath);
            var restored = new ProviderState(ProviderSources.All[0], new() { Id = "claude", Enabled = true });
            var restoredDemo = new ProviderState(ProviderSources.All[1], new() { Id = "codex" });
            ReadingCache.Restore([restored, restoredDemo], started, cachePath);
            Check(restored.UpdatedAt == started && restored.Reading.Error is null
                && restored.Reading.Metrics.Count == 1 && restored.Reading.Metrics[0].Percent == 42,
                "The last reading must be restored without limits that already reset");
            Check(restoredDemo.UpdatedAt is null && restoredDemo.Reading.Metrics.Count == 0, "Demo readings must not be saved");
            File.WriteAllText(cachePath, "{not json");
            var broken = new ProviderState(ProviderSources.All[0], new() { Id = "claude", Enabled = true });
            ReadingCache.Restore([broken], started, cachePath);
            Check(broken.UpdatedAt is null, "A damaged cache must be ignored");
        }
        finally { File.Delete(cachePath); }

        var scheduled = new ProviderState(ProviderSources.All[0], new() { Id = "claude", Enabled = true });
        scheduled.ScheduleNext(new([]), started, started.AddSeconds(3));
        Check(!scheduled.ShouldRead(started.AddMinutes(4), false) && scheduled.ShouldRead(started.AddMinutes(5), false),
            "Claude interval must be counted from the start of the successful request");
        Check(scheduled.ShouldRead(started.AddSeconds(4), true), "Manual refresh may skip the normal interval");
        var minuteProvider = new ProviderState(ProviderSources.All[1], new() { Enabled = true });
        minuteProvider.ScheduleNext(new([]), started, started.AddSeconds(3));
        Check(minuteProvider.ShouldRead(started.AddMinutes(1), false), "A slow response must not skip the next minute");
        foreach (var p in preferences) p.Enabled = false;
        string temporary = Path.Combine(Path.GetTempPath(), "UsageTray-test-" + Guid.NewGuid() + ".json");
        try
        {
            var oldProviders = preferences.Select(p => new { p.Id, p.Enabled }).ToArray();
            File.WriteAllText(temporary, JsonSerializer.Serialize(oldProviders));
            var legacySettings = SettingsStore.Load(temporary);
            Check(legacySettings.DarkMode is null && legacySettings.Layout == WidgetLayout.SingleRow
                && legacySettings.Providers[0].Id == "opencode", "Legacy settings migration");
            Check(legacySettings.Providers.All(p => p.AlertsEnabled), "Missing alert preferences must default to enabled");
            File.WriteAllText(temporary, """
            {"Providers":[{"Id":"opencode","Enabled":true,"AlertsEnabled":true,"ProtectedKey":"c2VjcmV0"}]}
            """);
            var legacyKey = SettingsStore.Load(temporary);
            Check(legacyKey.Providers.Single(p => p.Id == "opencode").Enabled,
                "Settings saved with a retired credential field must still load");
            SettingsStore.Save(legacyKey, temporary);
            Check(!File.ReadAllText(temporary).Contains("ProtectedKey"),
                "Saved settings must not keep the retired credential field");
            var legacyRules = legacySettings.EffectiveAlertRules;
            Check(legacyRules.Count == 12 && legacyRules.All(rule => rule.Percent == 90 && rule.Enabled),
                "Legacy settings must default to every alert enabled at 90 %");
            File.WriteAllText(temporary, JsonSerializer.Serialize(new {
                Providers = oldProviders.Take(1), DarkMode = true, AlertsEnabled = false, AlertPercent = 70,
                AlertSeconds = 0, AlertPauseOnHover = false, UnknownSetting = true
            }));
            Check(SettingsStore.Load(temporary).Layout == WidgetLayout.SingleRow, "Existing settings must default to one row");
            var migrated = SettingsStore.Load(temporary);
            Check(migrated.Providers.Count == ProviderSources.All.Length && migrated.Providers.All(p => !p.AlertsEnabled),
                "A disabled global alert setting must migrate to every provider, including newly added providers");
            Check(migrated.EffectiveAlertRules.All(rule => rule.Percent == 70)
                && migrated.EffectiveAlertRules.Contains(new AlertRule("opencode", MetricWindow.Monthly, true, 70)),
                "The old global percentage must seed the migrated default rules");
            SettingsStore.Save(migrated, temporary);
            Check(SettingsStore.Load(temporary).EffectiveAlertRules.SequenceEqual(migrated.EffectiveAlertRules),
                "Migrated thresholds must survive a save and reload");
            var explicitRules = new List<AlertRule> {
                new("opencode", MetricWindow.Session, true, 75),
                new("opencode", MetricWindow.Weekly, false, 85),
                new("opencode", MetricWindow.Monthly, true, 90)
            };
            File.WriteAllText(temporary, JsonSerializer.Serialize(new {
                Providers = oldProviders, AlertPercent = 70, AlertRules = explicitRules.Concat([
                    new("gemini", "Gemini · Sesión", true, 80),
                    new("gemini", "Gemini · Semanal", false, 77),
                    new("gemini", "Claude y GPT · Semanal", true, 70)
                ])
            }));
            var migratedGemini = SettingsStore.Load(temporary);
            Check(migratedGemini.EffectiveAlertRules.Take(5).SequenceEqual(explicitRules.Concat([
                new("gemini", MetricWindow.Session, true, 80), new("gemini", MetricWindow.Weekly, false, 77)
            ])), "Legacy Gemini labels must migrate without changing explicit thresholds or enabled states");
            SettingsStore.Save(migratedGemini, temporary);
            Check(!File.ReadAllText(temporary).Contains("Gemini"), "Saved Gemini window labels must be short");
            preferences[0].AlertsEnabled = false;
            SettingsStore.Save(new TrayPreferences(preferences, true, WidgetLayout.TwoRows, explicitRules), temporary);
            var disk = File.ReadAllText(temporary);
            using var json = JsonDocument.Parse(disk);
            Check(!json.RootElement.TryGetProperty("AlertsEnabled", out _) && !json.RootElement.TryGetProperty("AlertPercent", out _),
                "Global alert settings must be removed from the saved JSON");
            var savedSettings = SettingsStore.Load(temporary);
            Check(savedSettings.DarkMode == true, "Theme preference is not persisted");
            Check(savedSettings.Layout == WidgetLayout.TwoRows, "Widget layout preference is not persisted");
            Check(!savedSettings.Providers[0].AlertsEnabled && savedSettings.Providers.Skip(1).All(p => p.AlertsEnabled),
                "Per-provider alert preferences are not persisted");
            Check(savedSettings.EffectiveAlertRules.Take(3).SequenceEqual(explicitRules),
                "Per-limit alert rules are not persisted");
            Check(savedSettings.EffectiveAlertRules.Count == 12
                && savedSettings.EffectiveAlertRules.Skip(3).All(rule => rule.Enabled && rule.Percent == 90),
                "Providers without saved rules must get every window enabled at 90 %");
            var loaded = savedSettings.Providers;
            Check(loaded.All(p => !p.Enabled), "Persistence of zero visible providers");
            File.WriteAllText(temporary, "not json");
            bool failed = false;
            try { SettingsStore.Load(temporary); } catch (JsonException) { failed = true; }
            Check(failed && File.ReadAllText(temporary) == "not json", "Corrupt settings must not be silently overwritten");
        }
        finally { File.Delete(temporary); }

        var definition = ProviderSources.All.Single(p => p.Id == "opencode");
        Check(OpenCodeSource.Parse(go.RootElement).Metrics[0].Text == "30%", "Local OpenCode payload parsing");

        foreach (var provider in ProviderSources.All)
        {
            string[] windows = provider.Id is "opencode" or "ollama"
                ? [MetricWindow.Session, MetricWindow.Weekly, MetricWindow.Monthly]
                : [MetricWindow.Session, MetricWindow.Weekly];
            Check(AlertRuleCatalog.AvailableWindows(provider.Id).SequenceEqual(windows),
                $"{provider.Name} must expose its fixed catalog of stable window identifiers");
        }
        var alertNow = new DateTimeOffset(2024, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var weeklyReset = alertNow.AddDays(2);
        var alertState = new ProviderState(definition, new() { Id = "opencode", Enabled = true })
        {
            Reading = new([
                new(MetricWindow.Session, 95, alertNow.AddHours(1)),
                new(MetricWindow.Weekly, 85, weeklyReset),
                new(MetricWindow.Monthly, 50, alertNow.AddDays(10))
            ])
        };
        var rules = new List<AlertRule> {
            new("opencode", MetricWindow.Session, false, 80),
            new("opencode", MetricWindow.Weekly, true, 80),
            new("opencode", MetricWindow.Monthly, true, 80)
        };
        var alerts = new UsageAlertTracker();
        var firstAlerts = alerts.Check([alertState], rules, alertNow);
        Check(firstAlerts.Count == 1 && firstAlerts[0].Details.Count == 1
            && firstAlerts[0].Details[0] is { Window: MetricWindow.Weekly, PercentText: "85%" },
            "Only enabled rules above their threshold must alert");
        Check(alerts.Check([alertState], rules, alertNow).Count == 0, "The same reset window must not alert on every refresh");
        alertState.Reading = alertState.Reading with { Metrics = [
            new(MetricWindow.Session, 95, alertNow.AddHours(1)),
            new(MetricWindow.Weekly, 85, weeklyReset.AddDays(7)),
            new(MetricWindow.Monthly, 50, alertNow.AddDays(10))
        ] };
        Check(alerts.Check([alertState], rules, alertNow).Count == 1, "A new reset window must alert again");
        var sessionTracker = new UsageAlertTracker();
        var sessionRules = rules.Select(rule => rule with { Enabled = rule.Window == MetricWindow.Session }).ToList();
        alertState.Reading = new([new(MetricWindow.Session, 95, alertNow.AddHours(1))]);
        var sessionAlerts = sessionTracker.Check([alertState], sessionRules, alertNow);
        Check(sessionAlerts.Count == 1 && sessionAlerts[0].Details.Count == 1
            && sessionAlerts[0].Details[0] is { Window: MetricWindow.Session, PercentText: "95%" },
            "Session limits must be configurable per provider");
        alertState.Reading = alertState.Reading with { IsDemo = true };
        Check(alerts.Check([alertState], rules, alertNow).Count == 0, "Fictitious demo data must not raise alerts");
        alertState.Reading = alertState.Reading with { IsDemo = false, Error = new ProviderError(ErrorCode.NoConnection) };
        Check(alerts.Check([alertState], rules, alertNow).Count == 0, "Stale readings must not raise alerts");
        alertState.Reading = new([new(MetricWindow.Weekly, 82, null)]);
        Check(alerts.Check([alertState], rules, alertNow).Count == 1 && alerts.Check([alertState], rules, alertNow).Count == 0,
            "Metrics without a reset date must still alert once per period");
        alertState.Preference.AlertsEnabled = false;
        alertState.Reading = new([new(MetricWindow.Monthly, 95, alertNow.AddDays(3))]);
        var codex = ProviderSources.All.Single(provider => provider.Id == "codex");
        var otherAlertState = new ProviderState(codex, new() { Id = codex.Id, Enabled = true })
        {
            Reading = new([new(MetricWindow.Weekly, 95, weeklyReset)])
        };
        rules.Add(new(codex.Id, MetricWindow.Weekly, true, 80));
        Check(alerts.Check([alertState, otherAlertState], rules, alertNow).Select(notice => notice.ProviderName)
                .SequenceEqual([codex.Name]), "Only the provider with alerts enabled must notify");
        alertState.Preference.AlertsEnabled = true;
        Check(alerts.Check([alertState], rules, alertNow).Count == 1, "Disabling alerts must not consume the reset window");

        var geminiAlerts = new UsageAlertTracker();
        var gemini = ProviderSources.All.Single(provider => provider.Id == "gemini");
        var geminiState = new ProviderState(gemini, new() { Id = gemini.Id })
        {
            Reading = new([
                new(MetricWindow.Session, 90, alertNow.AddHours(1), LabelKey: "gemini-session"),
                new(MetricWindow.Weekly, 99, weeklyReset, ShowInWidget: false, LabelKey: "gemini-weekly"),
                new(MetricWindow.PartnerWeekly, 100, weeklyReset, LabelKey: "partner-weekly"),
                new("gemini-monthly", 100)
            ])
        };
        AlertRule[] geminiRules = [new("gemini", MetricWindow.Session, true, 90),
            new("gemini", MetricWindow.Weekly, true, 90), new("gemini", MetricWindow.Monthly, true, 90)];
        var geminiNotice = geminiAlerts.Check([geminiState], geminiRules, alertNow).Single();
        Check(geminiNotice.Details.Count == 1
            && geminiNotice.Details[0] is { Window: MetricWindow.Session, PercentText: "90%" },
            "Gemini must use short window rules and ignore hidden, partner and unsupported metrics");
        geminiState.Reading = new([new(MetricWindow.Weekly, 90, weeklyReset, LabelKey: "gemini-weekly")]);
        Check(geminiAlerts.Check([geminiState], geminiRules, alertNow).Single().Details.Single()
                is { Window: MetricWindow.Weekly, PercentText: "90%" },
            "A visible Gemini weekly metric must match the weekly rule");

        var morning = new DateTimeOffset(2026, 12, 26, 9, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 26, 9, 0, 0)));
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude, RetryAt: morning), morning)
                == "Claude limitó las consultas hasta las 09:00",
            "Same-day limited messages must show the real source and only the local time");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude, RetryAt: morning.AddDays(1)), morning)
                == "Claude limitó las consultas hasta mañana a las 09:00",
            "Next-day limited messages must say mañana and the local time");
        Check(Texts.Describe(new ProviderError(ErrorCode.Limited, SourceKey.Claude, RetryAt: morning.AddDays(4)), morning)
                == "Claude limitó las consultas hasta el 30/12 a las 09:00",
            "Later limited messages must show the date and the local time");

        // OpenCode en WSL: bash sale con 127 cuando no encuentra el CLI en $HOME/.opencode/bin.
        Check(OpenCodeSource.ExitError(SourceKey.OpenCodeWsl, exitCode: 127).Message
                == "OpenCode no está instalado en WSL",
            "Exit 127 from WSL must mean OpenCode is not installed in WSL");
        Check(OpenCodeSource.ExitError(SourceKey.OpenCodeWsl, exitCode: 1).Message
                == "OpenCode en WSL no devolvió los límites",
            "Other WSL exit codes must stay as missing limits");
        Check(OpenCodeSource.ExitError(SourceKey.OpenCodeWindows, exitCode: 127).Message
                == "OpenCode en Windows no devolvió los límites",
            "Exit 127 must only mean not installed for WSL");
        Exception? exitFailure = null;
        try { await OpenCodeSource.RunAsync("cmd.exe", ["/c", "exit", "127"]); }
        catch (Exception error) { exitFailure = error; }
        Check(exitFailure is OpenCodeSource.OpenCodeExitException { ExitCode: 127 },
            "A non-zero OpenCode exit must fail and preserve its exit code");

        // Gemini (Antigravity) default position, `agy -p "/usage"` parsing and widget/panel split
        Check(ProviderSources.All[0].Id == "claude" && ProviderSources.All[1].Id == "codex" && ProviderSources.All[2].Id == "gemini",
            "Gemini must appear right after Claude and Codex by default");
        Check(AntigravitySource.UsageArguments.SequenceEqual(["-p", "/usage", "--output-format", "json", "--print-timeout", "30s"]),
            "Gemini must query agy's non-interactive /usage command");
        var claudeStart = ClaudeSource.CreateRefreshStartInfo();
        Check(claudeStart.Environment["DISABLE_AUTOUPDATER"] == "1"
            && claudeStart.ArgumentList.SequenceEqual(["mcp", "list"]),
            "Claude refresh must use a command that renews the token and disable the auto-updater");
        var codexStart = CodexSource.CreateStartInfo("codex.exe");
        Check(codexStart.ArgumentList.SequenceEqual(["-c", "check_for_update_on_startup=false", "app-server"]),
            "Codex must disable startup update checks");
        string work = SilentProcessJob.WorkingDirectory();
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Check(Directory.Exists(work) && Path.GetFullPath(work).StartsWith(
                Path.GetFullPath(localAppData) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "The CLI work folder must exist under LocalAppData");
        Check(claudeStart.WorkingDirectory == work && codexStart.WorkingDirectory == work
            && AntigravitySource.CreateStartInfo("agy.exe", "agy.log").WorkingDirectory == work,
            "Every CLI must run in the private work folder instead of %TEMP%");
        string? originalPath = Environment.GetEnvironmentVariable("PATH");
        string claudeDir = Path.Combine(Path.GetTempPath(), $"usage-tray-claude-{Guid.NewGuid():N}");
        Directory.CreateDirectory(claudeDir);
        try
        {
            string claudeExecutable = Path.Combine(claudeDir, "claude.exe");
            File.WriteAllText(claudeExecutable, "");
            Environment.SetEnvironmentVariable("PATH", claudeDir + Path.PathSeparator + originalPath);
            Check(ClaudeSource.FindExecutable() == claudeExecutable,
                "Claude must be located by its absolute path on PATH");
            Check(ClaudeSource.CreateRefreshStartInfo().FileName == claudeExecutable,
                "The token refresh must run the located absolute path");
            string claudeFallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
            Check(ClaudeSource.CreateRefreshStartInfo(null).FileName == claudeFallback,
                "Without a located CLI the refresh must still use an absolute fallback path");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Directory.Delete(claudeDir, true);
        }
        {
            var probeInfo = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--fake-spawn-child");
            using var job = SilentProcessJob.Start(probeInfo);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            string outcome = (await job.StandardOutput.ReadToEndAsync(deadline.Token).WaitAsync(deadline.Token)).Trim();
            await job.Process.WaitForExitAsync(deadline.Token);
            Check(outcome == "BLOCKED" && job.Process.ExitCode == 0,
                $"The CLI must start without a console on its own desktop and be unable to spawn a child, got '{outcome}'");
            job.Dispose(); // Un segundo Dispose no debe cerrar un handle ajeno reutilizado.
        }
        string agyUsage = """
        {"conversation_id":"","status":"SUCCESS","response":"...","num_turns":0,
         "command":{"name":"usage","data":{"groups":[
          {"name":"Gemini Models","buckets":[
            {"id":"gemini-weekly","window":"weekly","remaining_fraction":0.96,"reset_time":"2026-12-06T00:00:00Z"},
            {"id":"gemini-5h","window":"5h","remaining_fraction":0.92,"reset_time":"2026-11-29T15:00:00Z"}]},
          {"name":"Claude and GPT models","buckets":[
            {"id":"3p-weekly","window":"weekly","remaining_fraction":0.92,"reset_time":"2026-12-06T00:00:00Z"},
            {"id":"3p-5h","window":"5h","remaining_fraction":0.95,"reset_time":"2026-11-29T15:30:00Z"},
            {"id":"3p-other","window":"5h","remaining_fraction":0.0,"disabled":true}]}]}}}
        """;
        var parsed = AntigravitySource.ParseUsage(agyUsage, new DateTimeOffset(2026, 11, 29, 11, 0, 0, TimeSpan.Zero));
        Check(parsed.Error is null && parsed.Metrics.Count == 4, "Gemini must parse 4 metrics (Gemini + Claude/GPT)");
        Check(parsed.Metrics[0] is { Window: MetricWindow.Session, Label: "Gemini · Sesión", Text: "8%", ShowInWidget: true },
            "Gemini session metric mismatch");
        Check(parsed.Metrics[1] is { Window: MetricWindow.Weekly, Label: "Gemini · Semanal", Text: "4%", ShowInWidget: true },
            "Gemini weekly metric mismatch");
        Check(parsed.Metrics[2] is { Window: MetricWindow.PartnerSession, Label: "Claude y GPT · Sesión", Text: "5%", ShowInWidget: false },
            "Claude/GPT session must be popup-only");
        Check(parsed.Metrics[3] is { Window: MetricWindow.PartnerWeekly, Label: "Claude y GPT · Semanal", Text: "8%", ShowInWidget: false },
            "Claude/GPT weekly must be popup-only");
        Check(parsed.Metrics[0].ResetAt == new DateTimeOffset(2026, 11, 29, 15, 0, 0, TimeSpan.Zero), "Gemini reset time must be kept");
        var afterReset = AntigravitySource.ParseUsage(agyUsage, new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));
        Check(afterReset.Metrics.All(m => m.Percent == 0), "Expired reset windows must clamp used percent to 0");
        Check(AntigravitySource.ParseUsage("""{"status":"SUCCESS","response":"hi","num_turns":1}""", DateTimeOffset.UtcNow).Error is not null,
            "A model reply instead of the /usage payload must be reported as an error");

        var agyDir = Path.Combine(Path.GetTempPath(), $"usage-tray-agy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(agyDir);
        try
        {
            var agyOutput = Path.Combine(agyDir, "usage.json");
            File.WriteAllText(agyOutput, agyUsage.ReplaceLineEndings(""));
            var fromProcess = await AntigravitySource.ReadFromProcessAsync(
                new System.Diagnostics.ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "type", agyOutput } });
            Check(fromProcess.Error is null && fromProcess.Metrics.Count == 4, "Gemini must read the /usage payload from agy's stdout");
            var apiKeyMode = await AntigravitySource.ReadFromProcessAsync(
                new System.Diagnostics.ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "exit", "2" } });
            Check(apiKeyMode.Error?.Message == "agy usa una API key, que no informa de cuotas",
                "agy exit code 2 (API key mode) must explain the missing account quota without prescribing Google");

            System.Diagnostics.ProcessStartInfo FakeAgy(params string[] arguments)
            {
                var info = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!);
                info.ArgumentList.Add("--fake-agy");
                foreach (var argument in arguments) info.ArgumentList.Add(argument);
                return info;
            }

            var interactiveLog = Path.Combine(agyDir, "interactive.log");
            var oauthTimer = System.Diagnostics.Stopwatch.StartNew();
            var oauthWait = await AntigravitySource.ReadFromProcessAsync(
                FakeAgy("interactive-log", interactiveLog), TimeSpan.FromSeconds(10), interactiveLog);
            Check(oauthWait.Error is { } oauthError
                && oauthError.Message == "Sesión de Antigravity no iniciada"
                && !oauthError.Message.Contains("Google", StringComparison.OrdinalIgnoreCase)
                && oauthTimer.Elapsed < TimeSpan.FromSeconds(5),
                "The exact 'triggering interactive OAuth' log line must end promptly with a short session message");

            var ignoredLog = Path.Combine(agyDir, "ignored.log");
            Exception? ignoredFailure = null;
            try
            {
                await AntigravitySource.ReadFromProcessAsync(
                    FakeAgy("ignored-oauth-log", ignoredLog), TimeSpan.FromMilliseconds(700), ignoredLog);
            }
            catch (Exception error) { ignoredFailure = error; }
            Check(ignoredFailure is OperationCanceledException,
                "Non-interactive or failed OAuth text must not be treated as a pending session");

            var previousLog = Path.Combine(agyDir, "previous.log");
            File.WriteAllText(previousLog, "triggering interactive OAuth\n");
            Exception? previousFailure = null;
            try
            {
                await AntigravitySource.ReadFromProcessAsync(
                    FakeAgy("hang"), TimeSpan.FromMilliseconds(700), previousLog);
            }
            catch (Exception error) { previousFailure = error; }
            Check(previousFailure is OperationCanceledException,
                "A marker left in an old log must not be treated as a pending session");

            Exception? unreadableFailure = null;
            try
            {
                await AntigravitySource.ReadFromProcessAsync(FakeAgy("hang"), TimeSpan.FromMilliseconds(700), agyDir);
            }
            catch (Exception error) { unreadableFailure = error; }
            Check(unreadableFailure is OperationCanceledException,
                "A log read failure must not be treated as a pending session");

            var timeoutTimer = System.Diagnostics.Stopwatch.StartNew();
            Exception? timeoutFailure = null;
            try
            {
                await AntigravitySource.ReadFromProcessAsync(FakeAgy("hang"), TimeSpan.FromMilliseconds(500));
            }
            catch (Exception error) { timeoutFailure = error; }
            Check(timeoutFailure is OperationCanceledException && timeoutTimer.Elapsed < TimeSpan.FromSeconds(5),
                "A silent agy wait must hit the total deadline");

            var network = await AntigravitySource.ReadFromProcessAsync(FakeAgy("network"), TimeSpan.FromSeconds(10));
            Check(network.Error?.Message == "Sin conexión con Antigravity",
                "A network failure must stay distinguishable from a missing session");

            var processError = await AntigravitySource.ReadFromProcessAsync(FakeAgy("error"), TimeSpan.FromSeconds(10));
            Check(processError.Error?.Message == "agy terminó con un error",
                "A process failure must stay distinguishable from a missing session");
        }
        finally { Directory.Delete(agyDir, true); }

        var localNow = new DateTimeOffset(2024, 12, 26, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2024, 12, 26, 12, 0, 0)));
        Check(Texts.FormatReset(new DateTimeOffset(2024, 12, 26, 21, 10, 0, localNow.Offset), localNow) == "Reinicio 21:10",
            "Same-day reset must show only the time without colon");
        Check(Texts.FormatReset(new DateTimeOffset(2024, 12, 27, 13, 30, 0, localNow.Offset), localNow) == "Reinicio mañana 13:30",
            "Next-day reset must show mañana and time");
        Check(Texts.FormatReset(new DateTimeOffset(2024, 12, 30, 23, 59, 0, localNow.Offset), localNow) == "Reinicio lun 30/12 23:59",
            "Later reset must show abbreviated weekday, date and time without colon or trailing dot");

        Console.WriteLine("OK: Go/Gemini parsing, Antigravity auth wait and deadline, reset formatting, backoff, settings and ordering.");
    }

    public static void Preview(string directory)
    {
        Localization.SetLanguage(AppLanguage.Spanish);
        Exception? failure = null;
        var thread = new Thread(() => {
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                Application.EnableVisualStyles();
                Directory.CreateDirectory(directory);
                var states = ProviderSources.All.Select(d => new ProviderState(d, new() { Id = d.Id, Enabled = true }) {
                    UpdatedAt = DateTimeOffset.Now,
                    Reading = new([new(MetricWindow.Session, 30, DateTimeOffset.Now.AddHours(2)),
                        new(MetricWindow.Weekly, 75, DateTimeOffset.Now.AddDays(1).AddHours(1))])
                }).ToArray();
                states.Single(s => s.Definition.Id == "claude").Reading = states.Single(s => s.Definition.Id == "claude").Reading with {
                    Error = new ProviderError(ErrorCode.Limited, "Claude", RetryAt: DateTimeOffset.Now.AddMinutes(10)),
                    RetryAt = DateTimeOffset.Now.AddMinutes(10)
                };
                states.Single(s => s.Definition.Id == "gemini").Reading = AntigravitySource.DemoReading(DateTimeOffset.Now);
                var openCode = states.Single(s => s.Definition.Id == "opencode");
                openCode.Reading = new([new(MetricWindow.Session, 30, DateTimeOffset.Now.AddHours(2)),
                    new(MetricWindow.Weekly, 75, DateTimeOffset.Now.AddDays(3)),
                    new(MetricWindow.Monthly, 50, DateTimeOffset.Now.AddDays(12))]);
                using var form = new ConfigurationForm(states, null, WidgetLayout.SingleRow, true, (_, _) => { }) { Opacity = 0, ShowInTaskbar = false };
                form.Show();
                Application.DoEvents();
                form.PerformLayout();
                using var image = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(Path.Combine(directory, "providers.png"));
                IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>()
                    .SelectMany(c => new[] { c }.Concat(Descendants(c)));
                var anchor = new Rectangle(900, 1000, 300, 48);
                ProviderPanel.AnimationsEnabled = false;
                using var panel = new ProviderPanel(() => Task.CompletedTask, () => { });
                Check(panel.FormBorderStyle == FormBorderStyle.None && string.IsNullOrEmpty(panel.Text),
                    "Panel must not have a title bar or caption");
                Check(panel.IsHandleCreated && !panel.Visible, "Panel must pre-create its handle while hidden");
                var handle = panel.Handle;
                panel.UpdateReading(states, false);
                panel.Prepare(anchor);
                var preparedBounds = panel.Bounds;
                panel.OpenAt(anchor);
                Check(panel.Visible && panel.Handle == handle && panel.Bounds == preparedBounds,
                    "Panel must be positioned before it becomes visible and reuse its prepared handle");
                Check(panel.Controls.Count == 0, "Panel must draw its content and footer without child controls");
                using var details = new Bitmap(panel.Width, panel.Height);
                panel.DrawToBitmap(details, new Rectangle(Point.Empty, details.Size));
                details.Save(Path.Combine(directory, "details.png"));
                var panelTexts = panel.AccessibleDescription!.Split(Environment.NewLine);
                Check(states.All(p => panelTexts.Contains(p.DisplayName)) && panelTexts.Contains("Sesión"),
                    "Provider names and metrics must be exposed as accessible text");
                Check(!panelTexts.Any(t => t.Contains("OpenRouter")),
                    "Removed providers must not appear in ProviderPanel");
                Check(!panelTexts.Any(t => t.Contains("Consultado a las", StringComparison.OrdinalIgnoreCase)
                    || t.Contains("limitado hasta", StringComparison.OrdinalIgnoreCase)
                    || t.Contains("último dato válido", StringComparison.OrdinalIgnoreCase)),
                    "Query tracking and rate-limit timestamps must be hidden from ProviderPanel");
                Check(!panelTexts.Any(t => t.StartsWith("Reinicio:", StringComparison.Ordinal)),
                    "Reset labels must not include a colon");
                panel.ScrollWheel(-30, 3);
                panel.ScrollWheel(-30, 3);
                panel.ScrollWheel(-30, 3);
                Check(panel.ScrollOffset == 0, "Partial wheel steps should accumulate");
                panel.ScrollWheel(-30, 3);
                Check(panel.ScrollOffset == 3 * panel.ScrollLineHeight, "Partial wheel steps must sum to a full movement");
                panel.ScrollWheel(120, 0);
                Check(panel.ScrollOffset == 3 * panel.ScrollLineHeight, "Respect the Windows setting that disables wheel scrolling");
                panel.ScrollTo(int.MaxValue);
                int bottomOffset = panel.ScrollOffset;
                Check(bottomOffset > 0, "Details must scroll when content exceeds the viewport");
                panel.ScrollWheel(120, -1);
                Check(panel.ScrollOffset == Math.Max(0, bottomOffset - panel.ScrollPageHeight),
                    "Respect the Windows setting that scrolls one page at a time");
                panel.ScrollTo(bottomOffset);
                states[0].Reading = states[0].Reading with {
                    Metrics = states[0].Reading.Metrics.Select(metric => metric with { Percent = 91 }).ToArray()
                };
                panel.UpdateReading(states, true);
                Check(panel.AccessibleDescription!.Contains("91%"), "Refresh must update the rendered content");
                Check(panel.ScrollOffset == bottomOffset, "Refresh must preserve scroll position");
                panel.UpdateReading(states, false);
                panel.DrawToBitmap(details, new Rectangle(Point.Empty, details.Size));
                details.Save(Path.Combine(directory, "details-bottom.png"));
                panel.Dismiss();
                Check(!panel.Visible && !panel.IsDisposed, "Dismissing the panel must leave it available");
                panel.OpenAt(anchor);
                Check(panel.Visible && panel.Handle == handle && panel.ScrollOffset == bottomOffset,
                    "Reopening must reuse the same window and scroll position");
                panel.Close();
                Check(!panel.Visible && panel.Handle == handle, "Closing from Windows must also keep the panel reusable");
                if (ProviderPanel.SystemAnimations())
                {
                    ProviderPanel.AnimationsEnabled = true;
                    // La animación bloquea el hilo; se capturan fotogramas desde otro hilo.
                    var frameArea = Screen.FromRectangle(preparedBounds).Bounds;
                    bool aboveTaskbar = false;
                    var frames = Task.Run(() =>
                    {
                        var shots = new List<(long Ms, Bitmap Image)>();
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        foreach (int at in new[] { 40, 90, 150 })
                        {
                            while (clock.ElapsedMilliseconds < at) Thread.Sleep(1);
                            var shot = new Bitmap(preparedBounds.Width + 16, frameArea.Bottom - preparedBounds.Top + 8);
                            using (var g = Graphics.FromImage(shot))
                                g.CopyFromScreen(preparedBounds.Left - 8, preparedBounds.Top - 8, 0, 0, shot.Size);
                            shots.Add((at, shot));
                            if (!BelowTaskbar(handle)) aboveTaskbar = true;
                        }
                        return shots;
                    });
                    panel.OpenAt(anchor);
                    Check(panel.Visible && panel.Bounds == preparedBounds, "Opening animation must end exactly at the prepared position");
                    foreach (var (ms, shotImage) in frames.GetAwaiter().GetResult())
                        using (shotImage) shotImage.Save(Path.Combine(directory, $"animation-{ms}ms.png"));
                    Check(!aboveTaskbar, "The panel must slide behind the taskbar, never in front of it");
                    panel.DismissAnimated();
                    Check(!panel.Visible && panel.Handle == handle, "Closing animation must hide the reusable panel");
                    panel.OpenAt(anchor);
                    Check(panel.Bounds == preparedBounds, "Reopening after an animated close must return to the same position");
                    void Pump(int milliseconds)
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        while (clock.ElapsedMilliseconds < milliseconds) { Application.DoEvents(); Thread.Sleep(5); }
                    }
                    // Resaltado del pie: mensaje de ratón simulado sobre "Configuración…" (a la derecha del pie).
                    var button = new Point(panel.ClientSize.Width * 3 / 4, panel.ClientSize.Height - panel.LogicalToDeviceUnits(24));
                    int Shade()
                    {
                        using var bitmap = new Bitmap(panel.ClientSize.Width, panel.ClientSize.Height);
                        panel.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                        return bitmap.GetPixel(button.X - panel.LogicalToDeviceUnits(60), button.Y).R;
                    }
                    int idle = Shade();
                    // Se invocan los eventos sin pasar por Windows, que con el ratón real fuera mandaría WM_MOUSELEAVE al momento.
                    typeof(Control).GetMethod("OnMouseMove", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(panel, [new MouseEventArgs(MouseButtons.None, 0, button.X, button.Y, 0)]);
                    int start = Shade();
                    Pump(45);
                    int middle = Shade();
                    Pump(250);
                    int full = Shade();
                    Check(start < full && idle < middle && middle < full,
                        $"Footer hover must fade in instead of appearing at once ({idle}, {start}, {middle}, {full})");
                    typeof(Control).GetMethod("OnMouseLeave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(panel, [EventArgs.Empty]);
                    Pump(300);
                    Check(Shade() == idle, "Footer hover must fade out completely");
                    panel.Dismiss();
                    ProviderPanel.AnimationsEnabled = false;
                }
                var sample = new ProviderState(states[0].Definition, states[0].Preference);
                var area = Screen.FromRectangle(anchor).WorkingArea;
                var cursorAnchor = new Rectangle(area.Right - 1, area.Bottom - 1, 0, 0);
                panel.UpdateReading([sample], false);
                panel.Prepare(cursorAnchor);
                int shortHeight = panel.Height;
                Check(shortHeight < details.Height && area.Contains(panel.Bounds)
                    && panel.Right == cursorAnchor.Right
                    && panel.Bottom == cursorAnchor.Top - panel.LogicalToDeviceUnits(8),
                    "Short details must fit their content and align above the cursor within the working area");
                Check(panel.AccessibleDescription!.Contains("Esperando la primera consulta…"),
                    "Providers without readings must show a waiting message");
                sample.Reading = new([], new ProviderError(ErrorCode.Unrecognized,
                    string.Join(' ', Enumerable.Repeat("Error de conexión", 14))));
                panel.UpdateReading([sample], false);
                Check(panel.Height > shortHeight && panel.AccessibleDescription!.Contains(sample.Reading.Error!.Message),
                    "Long errors must wrap and grow the panel");
                using var themeImage = new Bitmap(panel.Width, panel.Height);
                var panelBounds = new Rectangle(Point.Empty, themeImage.Size);
                panel.SetTheme(true);
                panel.DrawToBitmap(themeImage, panelBounds);
                Check(themeImage.GetPixel(5, 5).R == 43, "Forced dark theme must apply to the existing window");
                panel.SetTheme(false);
                panel.DrawToBitmap(themeImage, panelBounds);
                Check(themeImage.GetPixel(5, 5).R == 249, "Forced light theme must apply to the existing window");
                form.Close();
                var now = new DateTimeOffset(2024, 12, 26, 12, 0, 0,
                    TimeZoneInfo.Local.GetUtcOffset(new DateTime(2024, 12, 26, 12, 0, 0)));
                var single = UsageAlertText.Build([
                    new("OpenCode Go", [
                        new(MetricWindow.Weekly, "85%", new DateTimeOffset(2024, 12, 30, 23, 59, 0, now.Offset)),
                        new(MetricWindow.Monthly, "82%", null)
                    ])
                ], now);
                Check(single.Title == "OpenCode Go: cerca del límite", "A single-provider notification names the provider");
                Check(single.Body == "Semanal 85% · Reinicio lun 30/12 23:59\nMensual 82%", "Each window goes on its own line");
                var several = UsageAlertText.Build([
                    new("Claude", [new(MetricWindow.Weekly, "91%", null)]),
                    new("Codex", [new(MetricWindow.Session, "95%", null)])
                ]);
                Check(several.Title == "Cerca del límite de uso", "Several providers share a generic title");
                Check(several.Body == "Claude · Semanal 91%\nCodex · Sesión 95%", "Each line names its provider");

                TrayPreferences? savedSettings = null;
                bool? savedStartup = null;
#if DEBUG
                string? previewProvider = null;
                IReadOnlyList<AlertRule> previewRules = [];
#endif
                states.Single(s => s.Definition.Id == "gemini").Reading =
                    new([new(MetricWindow.Weekly, 4, LabelKey: "gemini-weekly")]);
                using var editor = new ConfigurationForm(states, null, WidgetLayout.TwoRows, true, (preferences, startup) => {
                    savedSettings = preferences;
                    savedStartup = startup;
                }
#if DEBUG
                    , previewAlert: (provider, rules, _) => {
                        previewProvider = provider.Definition.Id;
                        previewRules = rules;
                    }
#endif
                ) { Opacity = 0, ShowInTaskbar = false };
                editor.Show();
                Application.DoEvents();
                var controls = Descendants(editor).ToArray();
                var tabs = controls.OfType<TabControl>().Single();
                Check(tabs.TabPages.Cast<TabPage>().Select(tab => tab.Text)
                    .SequenceEqual(["Proveedores", "Apariencia", "Otras opciones"]), "Configuration tab order");
                var list = Descendants(tabs.TabPages[0]).OfType<ListView>().Single();
                Check(list.CheckBoxes && list.FullRowSelect
                    && list.Columns.Cast<ColumnHeader>().Select(column => column.Text).SequenceEqual(["Servicio", "Estado", "Avisos"])
                    && list.Columns.Cast<ColumnHeader>().Sum(column => column.Width) == list.ClientSize.Width,
                    "The provider list must have three columns that fit its width");
                var checkLink = controls.OfType<LinkLabel>().Single(link => link.Text == "Comprobar conexión");
                var upButton = controls.OfType<Button>().Single(b => b.Text == "Subir");
                Check(!controls.OfType<Button>().Any(b => b.Text == "Comprobar conexión")
                    && checkLink.RectangleToScreen(checkLink.ClientRectangle).Top >= upButton.RectangleToScreen(upButton.ClientRectangle).Bottom,
                    "The connection check must be a link below Subir / Bajar");
                Check(!controls.OfType<Label>().Any(label => label.Text.StartsWith("Usa la sesión")),
                    "Configuration must not describe how each provider connects");
                Check(list.Items.Cast<ListViewItem>().All(item => item.SubItems[1].Text is "Conectado" or "No conectado"),
                    "Provider status must be Conectado or No conectado");
                var listedIds = list.Items.Cast<ListViewItem>().Select(i => ((ProviderPreference)i.Tag!).Id).ToArray();
                Check(!listedIds.Contains("openrouter") && listedIds.Contains("ollama")
                    && listedIds.Length == ProviderSources.All.Length,
                    "Configuration must only list active providers");
                Check(list.Items[^1].Bounds.Bottom <= list.ClientSize.Height, "Configuration must show every provider initially");
                var geminiItem = list.Items.Cast<ListViewItem>().Single(item => item.Text == "Antigravity");
                Check(geminiItem.SubItems[2].Text == "S 90% · 7d 90%", "Gemini must start with every window active at 90 %");
                geminiItem.Selected = true;
                Application.DoEvents();
                var limits = Descendants(tabs.TabPages[0]).OfType<GroupBox>().Single();
                var receive = Descendants(limits).OfType<CheckBox>().Single(check => check.Text == "Recibir avisos");
                Check(limits.Text == "Avisos de Antigravity"
                    && Descendants(limits).OfType<CheckBox>().Where(check => check != receive).Select(check => check.Text)
                        .SequenceEqual(["Sesión", "Semanal"])
                    && Descendants(limits).OfType<CheckBox>().Single(check => check.Text == "Sesión") is { Enabled: true, Checked: true },
                    "Gemini must offer both short window labels even when only weekly data is present");
                tabs.SelectedIndex = 2;
                Application.DoEvents();
                using (var optionsImage = new Bitmap(editor.Width, editor.Height))
                {
                    editor.DrawToBitmap(optionsImage, new Rectangle(Point.Empty, optionsImage.Size));
                    optionsImage.Save(Path.Combine(directory, "options.png"));
                }
                tabs.SelectedIndex = 1;
                var theme = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Tema");
                theme.Focus();
                theme.DroppedDown = true;
                Check(theme.DroppedDown, "Theme selector must open its native dropdown");
                theme.DroppedDown = false;
                theme.SelectedIndex = 2;
                var distribution = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Distribución del widget");
                Check(distribution.SelectedIndex == 1, "The layout selector must reflect the current setting");
                distribution.SelectedIndex = 0;
                tabs.SelectedIndex = 0;
                foreach (ListViewItem item in list.Items) item.Selected = false;
                int openCodeIndex = list.Items.Cast<ListViewItem>().ToList().FindIndex(i => ((ProviderPreference)i.Tag!).Id == "opencode");
                var openCodeItem = list.Items[openCodeIndex];
                openCodeItem.Selected = true;
                Application.DoEvents();
                controls.OfType<Button>().Single(b => b.Text == "Subir").PerformClick();
                foreach (ListViewItem item in list.Items) item.Checked = false;
                tabs.SelectedIndex = 2;
                var startup = controls.OfType<CheckBox>().Single(c => c.Text == "Arrancar con Windows");
                Check(startup.Checked, "Startup checkbox must reflect the current setting");
                startup.Checked = false;
                tabs.SelectedIndex = 0;
                Application.DoEvents();
                Check(list.Items[openCodeIndex - 1] == openCodeItem && openCodeItem.Selected && !openCodeItem.Checked
                    && receive.Checked && openCodeItem.SubItems[2].Text == "S 90% · 7d 90% · M 90%",
                    "Moving or hiding a provider must preserve its alert settings");
                Check(limits.Text == "Avisos de OpenCode Go", "The selected provider must show its limits");
                var limitChecks = Descendants(limits).OfType<CheckBox>().Where(check => check != receive).ToArray();
                Check(limitChecks.Select(check => check.Text).SequenceEqual(["Sesión", "Semanal", "Mensual"]),
                    "OpenCode must show all three alert rows");
                var providerPage = tabs.TabPages[0];
                Check(editor.Height == Screen.FromControl(editor).WorkingArea.Height
                    || providerPage.RectangleToClient(limits.RectangleToScreen(limits.ClientRectangle)).Bottom <= providerPage.ClientSize.Height,
                    "The initial window height must fit the provider alert editor when screen space allows");
                var session = limitChecks.Single(check => check.Text == "Sesión");
                var sessionPercent = Descendants(limits).OfType<NumericUpDown>()
                    .Single(input => input.AccessibleName == "Umbral de Sesión");
                Check(session.Checked && sessionPercent.Enabled && sessionPercent.Value == 90
                    && sessionPercent.Minimum == 1 && sessionPercent.Maximum == 100,
                    "Every limit must start active at the default threshold");
                session.Checked = false;
                Check(!sessionPercent.Enabled && sessionPercent.Value == 90 && openCodeItem.SubItems[2].Text == "7d 90% · M 90%",
                    "Inactive limits must keep their threshold and disable their inputs");
                session.Checked = true;
                Check(openCodeItem.SubItems[2].Text == "S 90% · 7d 90% · M 90%", "The summary must follow window order");
                foreach (var check in limitChecks) check.Checked = false;
                Check(openCodeItem.SubItems[2].Text == "—", "Missing active limit summary");
                session.Checked = true;
                sessionPercent.Value = 92;
                Check(sessionPercent.Enabled && openCodeItem.SubItems[2].Text == "S 92%",
                    "The summary must reflect each threshold edit");
                using (var alertsImage = new Bitmap(editor.Width, editor.Height))
                {
                    editor.DrawToBitmap(alertsImage, new Rectangle(Point.Empty, alertsImage.Size));
                    alertsImage.Save(Path.Combine(directory, "provider-alerts.png"));
                }
#if DEBUG
                var previewButton = controls.OfType<Button>().Single(b => b.Text == "Probar aviso");
                Check(previewButton.Enabled, "The alert preview must be available for the selected provider");
                previewButton.PerformClick();
                Check(previewProvider == "opencode" && previewRules.SequenceEqual([new AlertRule("opencode", MetricWindow.Session, true, 92)]),
                    "Alert preview must use the selected provider and its current active rules");
#else
                Check(!controls.OfType<Button>().Any(b => b.Text == "Probar aviso"), "Release must omit the preview button");
#endif
                receive.Checked = false;
                Check(openCodeItem.SubItems[2].Text == "—" && !session.Enabled && !sessionPercent.Enabled && receive.Enabled,
                    "A disabled provider must disable the detail rows and summarize its state");
                receive.Checked = true;
                Check(session.Enabled && sessionPercent.Enabled && openCodeItem.SubItems[2].Text == "S 92%",
                    "Re-enabling alerts must restore the selected limits and thresholds");
                receive.Checked = false;
                geminiItem.Selected = true;
                openCodeItem.Selected = true;
                Application.DoEvents();
                Check(!receive.Checked
                    && Descendants(limits).OfType<NumericUpDown>().Single(n => n.AccessibleName == "Umbral de Sesión").Value == 92,
                    "Changing the selected provider must preserve edited thresholds");
                var languageSelector = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Idioma");
                Check(languageSelector.Items.Cast<object>().Select(item => item.ToString())
                    .SequenceEqual(["Español", "English"]),
                    "Language selector must offer exactly Spanish and English");
                Check(languageSelector.SelectedIndex
                    == (Localization.Language == AppLanguage.Spanish ? 0 : 1),
                    "The language selector must start on the current language without a Windows option");
                var selectedLanguage = languageSelector.SelectedIndex == 1 ? 0 : 1;
                languageSelector.SelectedIndex = selectedLanguage;
                controls.OfType<Button>().Single(b => b.Text == "Guardar").PerformClick();
                var saved = savedSettings?.Providers;
                Check(savedSettings?.DarkMode == true && savedStartup == false, "Configuration UI failed to save theme or startup");
                Check(savedSettings?.Layout == WidgetLayout.SingleRow, "Configuration UI failed to save the selected layout");
                Check(savedSettings?.Language
                    == (selectedLanguage == 1 ? AppLanguage.English : AppLanguage.Spanish),
                    "Configuration UI failed to save the selected language");
                Check(saved?.Single(p => p.Id == "opencode").AlertsEnabled == false
                    && saved.Where(p => p.Id != "opencode").All(p => p.AlertsEnabled),
                    "Configuration UI failed to save per-provider alert preferences");
                Check(savedSettings?.EffectiveAlertRules.Contains(new AlertRule("opencode", MetricWindow.Session, true, 92)) == true
                    && savedSettings.EffectiveAlertRules.Contains(new AlertRule("opencode", MetricWindow.Monthly, false, 90)),
                    "Configuration UI failed to save edited limit rules");
                Check(saved is not null && saved.All(p => !p.Enabled) && saved[openCodeIndex - 1].Id == "opencode",
                    "Configuration UI must preserve provider order and hidden state");

                TrayPreferences? unchangedSettings = null;
                using (var unchanged = new ConfigurationForm(states, null, WidgetLayout.SingleRow, false,
                    (preferences, _) => unchangedSettings = preferences,
                    language: AppLanguage.English) { Opacity = 0, ShowInTaskbar = false })
                {
                    unchanged.Show();
                    Application.DoEvents();
                    var unchangedSelector = Descendants(unchanged).OfType<ComboBox>()
                        .Single(combo => combo.AccessibleName == "Idioma");
                    Check(unchangedSelector.Items.Cast<object>().Select(item => item.ToString())
                        .SequenceEqual(["Español", "English"]),
                        "Language selector must offer exactly Spanish and English");
                    Check(unchangedSelector.SelectedIndex == 1,
                        "The language selector must show the current language");
                    Descendants(unchanged).OfType<Button>().Single(button => button.Text == "Guardar").PerformClick();
                }
                Check(unchangedSettings?.Language == AppLanguage.English,
                    "Saving other settings without touching the selector must keep the displayed language");
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
        Console.WriteLine("OK: configuration and details previews rendered.");
    }

    // Recorre el orden Z desde la barra hacia abajo: si aparece el panel, está detrás de ella.
    private static bool BelowTaskbar(nint panel)
    {
        nint window = FindWindow("Shell_TrayWnd", null);
        if (window == 0) return true;
        while ((window = GetWindow(window, 2)) != 0)
            if (window == panel) return true;
        return false;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? windowName);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    private static async Task CheckDemoAsync()
    {
        const string variable = "AI_USAGE_TRAY_FAKE";
        var original = Environment.GetEnvironmentVariable(variable);
        try
        {
            foreach (var id in new[] { "opencode" })
            {
                var definition = ProviderSources.All.Single(p => p.Id == id);
                Environment.SetEnvironmentVariable(variable, null);
                var normal = await ProviderSources.ReadAsync(definition);
                Check(!normal.IsDemo, $"{id}: demo must be off by default");

                Environment.SetEnvironmentVariable(variable, "1");
                var now = DateTimeOffset.UtcNow;
                var demo = await ProviderSources.ReadAsync(definition);
                Check(demo.IsDemo && demo.Error is null && demo.Metrics.Count > 1, $"{id}: missing demo metrics");
                Check(demo.Metrics[0].Percent is >= 0 and <= 100 && demo.Metrics[0].ResetAt > now,
                    $"{id}: widget must show a demo percentage with a future reset");
            }
        }
        finally { Environment.SetEnvironmentVariable(variable, original); }
        Console.WriteLine("OK: demo opt-in, metrics and future resets.");
    }
}
