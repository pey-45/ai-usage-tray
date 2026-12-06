using System.Drawing;
using System.Net;
using System.Text.Json;
using System.Windows.Forms;
using UsageTray;

internal static class ProviderTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    public static async Task RunAsync()
    {
        await CheckDemoAsync();
        using var go = JsonDocument.Parse("""
        {"location":{},"data":{"go":{"rolling":{"percent":30,"resetsAt":1764349200000},
        "weekly":{"percent":100,"resetsAt":1764547200000},"monthly":{"percent":50,"resetsAt":null}}},"budgets":[]}
        """);
        var reading = Providers.ParseOpenCode(go.RootElement);
        Check(reading.Metrics.Count == 3 && reading.Metrics[0].Label == "Sesión" && reading.Metrics[0].Percent == 30
            && reading.Metrics[1].Label == "Semanal" && reading.Metrics[2].Label == "Mensual" && reading.Metrics[2].ResetAt is null,
            "Go windows, labels or null resets");
        var fromWindows = Providers.FromWindows(new(new(40, null), new(70, null)));
        Check(fromWindows.Metrics[0].Label == "Sesión" && fromWindows.Metrics[1].Label == "Semanal",
            "Claude/Codex metric labels must use Sesión and Semanal");
        using var absent = JsonDocument.Parse("""{"data":{"go":{}}}""");
        Check(Providers.ParseOpenCode(absent.RootElement).Error is not null, "Absent Go windows shown as zero");

        Check(Providers.All.All(p => p.Id is not ("openrouter" or "ollama")), "OpenRouter and Ollama Cloud must be removed");
        var preferences = ProviderSettings.Normalize([
            new() { Id = "opencode", Enabled = true }, new() { Id = "openrouter", Enabled = true },
            new() { Id = "ollama", Enabled = true }, new() { Id = "unknown", Enabled = true },
            new() { Id = "opencode", Enabled = false }
        ]);
        Check(preferences.Count == Providers.All.Length && preferences[0].Id == "opencode", "Order, unknown IDs or duplicates");
        var scheduled = new ProviderState(Providers.All[0], new() { Id = "claude", Enabled = false });
        Check(!scheduled.ShouldRead(DateTimeOffset.Now, true), "Hidden providers must never poll");
        scheduled.Preference.Enabled = true;
        var started = DateTimeOffset.UtcNow;
        scheduled.ScheduleNext(new([]), started, started.AddSeconds(3));
        Check(!scheduled.ShouldRead(started.AddMinutes(4), false) && scheduled.ShouldRead(started.AddMinutes(5), false),
            "Claude interval must be counted from the start of the successful request");
        Check(scheduled.ShouldRead(started.AddSeconds(4), true), "Manual refresh may skip the normal interval");
        var minuteProvider = new ProviderState(Providers.All[1], new() { Enabled = true });
        minuteProvider.ScheduleNext(new([]), started, started.AddSeconds(3));
        Check(minuteProvider.ShouldRead(started.AddMinutes(1), false), "A slow response must not skip the next minute");
        foreach (var p in preferences) p.Enabled = false;
        preferences[0].SetKey("test-secret-for-provider-tests");
        Check(preferences[0].ReadKey() == "test-secret-for-provider-tests", "DPAPI round trip");
        string temporary = Path.Combine(Path.GetTempPath(), "UsageTray-test-" + Guid.NewGuid() + ".json");
        try
        {
            var oldProviders = preferences.Select(p => new { p.Id, p.Enabled, p.ProtectedKey }).ToArray();
            File.WriteAllText(temporary, JsonSerializer.Serialize(oldProviders));
            var legacySettings = ProviderSettings.Load(temporary);
            Check(legacySettings.DarkMode is null && legacySettings.Layout == WidgetLayout.SingleRow
                && legacySettings.Providers[0].Id == "opencode"
                && legacySettings.Providers[0].ReadKey() == "test-secret-for-provider-tests", "Legacy settings migration");
            Check(legacySettings.Providers.All(p => p.AlertsEnabled), "Missing alert preferences must default to enabled");
            var legacyRules = legacySettings.EffectiveAlertRules;
            Check(legacyRules.Count == 9 && legacyRules.All(rule => rule.Percent == 90 && rule.Enabled),
                "Legacy settings must default to every alert enabled at 90 %");
            File.WriteAllText(temporary, JsonSerializer.Serialize(new {
                Providers = oldProviders.Take(1), DarkMode = true, AlertsEnabled = false, AlertPercent = 70,
                AlertSeconds = 0, AlertPauseOnHover = false, UnknownSetting = true
            }));
            Check(ProviderSettings.Load(temporary).Layout == WidgetLayout.SingleRow, "Existing settings must default to one row");
            var migrated = ProviderSettings.Load(temporary);
            Check(migrated.Providers.Count == Providers.All.Length && migrated.Providers.All(p => !p.AlertsEnabled),
                "A disabled global alert setting must migrate to every provider, including newly added providers");
            Check(migrated.EffectiveAlertRules.All(rule => rule.Percent == 70)
                && migrated.EffectiveAlertRules.Contains(new AlertRule("opencode", "Mensual", true, 70)),
                "The old global percentage must seed the migrated default rules");
            ProviderSettings.Save(migrated, temporary);
            Check(ProviderSettings.Load(temporary).EffectiveAlertRules.SequenceEqual(migrated.EffectiveAlertRules),
                "Migrated thresholds must survive a save and reload");
            var explicitRules = new List<AlertRule> {
                new("opencode", "Sesión", true, 75),
                new("opencode", "Semanal", false, 85),
                new("opencode", "Mensual", true, 90)
            };
            File.WriteAllText(temporary, JsonSerializer.Serialize(new {
                Providers = oldProviders, AlertPercent = 70, AlertRules = explicitRules.Concat([
                    new("gemini", "Gemini · Sesión", true, 80),
                    new("gemini", "Gemini · Semanal", false, 77),
                    new("gemini", "Claude y GPT · Semanal", true, 70)
                ])
            }));
            var migratedGemini = ProviderSettings.Load(temporary);
            Check(migratedGemini.EffectiveAlertRules.Take(5).SequenceEqual(explicitRules.Concat([
                new("gemini", "Sesión", true, 80), new("gemini", "Semanal", false, 77)
            ])), "Legacy Gemini labels must migrate without changing explicit thresholds or enabled states");
            ProviderSettings.Save(migratedGemini, temporary);
            Check(!File.ReadAllText(temporary).Contains("Gemini"), "Saved Gemini window labels must be short");
            preferences[0].AlertsEnabled = false;
            ProviderSettings.Save(new TrayPreferences(preferences, true, WidgetLayout.TwoRows, explicitRules), temporary);
            var disk = File.ReadAllText(temporary);
            Check(!disk.Contains("test-secret-for-provider-tests"), "Secret written in plaintext");
            using var json = JsonDocument.Parse(disk);
            Check(!json.RootElement.TryGetProperty("AlertsEnabled", out _) && !json.RootElement.TryGetProperty("AlertPercent", out _),
                "Global alert settings must be removed from the saved JSON");
            var savedSettings = ProviderSettings.Load(temporary);
            Check(savedSettings.DarkMode == true, "Theme preference is not persisted");
            Check(savedSettings.Layout == WidgetLayout.TwoRows, "Widget layout preference is not persisted");
            Check(!savedSettings.Providers[0].AlertsEnabled && savedSettings.Providers.Skip(1).All(p => p.AlertsEnabled),
                "Per-provider alert preferences are not persisted");
            Check(savedSettings.EffectiveAlertRules.Take(3).SequenceEqual(explicitRules),
                "Per-limit alert rules are not persisted");
            Check(savedSettings.EffectiveAlertRules.Count == 9
                && savedSettings.EffectiveAlertRules.Skip(3).All(rule => rule.Enabled && rule.Percent == 90),
                "Providers without saved rules must get every window enabled at 90 %");
            var loaded = savedSettings.Providers;
            Check(loaded.All(p => !p.Enabled) && loaded[0].ReadKey() == "test-secret-for-provider-tests", "Persistence of zero visible providers or encrypted key");
            loaded[0].SetKey("");
            Check(loaded[0].ProtectedKey is null, "Removing a credential");
            File.WriteAllText(temporary, "not json");
            bool failed = false;
            try { ProviderSettings.Load(temporary); } catch (JsonException) { failed = true; }
            Check(failed && File.ReadAllText(temporary) == "not json", "Corrupt settings must not be silently overwritten");
        }
        finally { File.Delete(temporary); }

        var definition = Providers.All.Single(p => p.Id == "opencode");
        Check(!definition.NeedsKey && definition.AcceptsKey, "OpenCode Go must work without a key and accept an optional one");
        Check(Providers.ParseOpenCode(go.RootElement).Metrics[0].Text == "30%", "Local OpenCode payload parsing");

        // La misma respuesta del endpoint oficial con API key debe parsearse igual.
        using var goHttp = JsonDocument.Parse("""
        {"usage":{"rolling":{"percent":30,"resetsAt":"2026-11-28T17:00:00Z"},
        "weekly":{"percent":100,"resetsAt":"2026-12-01T00:00:00Z"},"monthly":{"percent":50,"resetsAt":null}}}
        """);
        var httpParsed = Providers.ParseOpenCode(goHttp.RootElement);
        Check(httpParsed.Metrics.Count == 3 && httpParsed.Metrics[0].Percent == 30 && httpParsed.Metrics[2].ResetAt is null,
            "HTTP OpenCode payload parsing");

        foreach (var provider in Providers.All)
        {
            string[] windows = provider.Id == "opencode" ? ["Sesión", "Semanal", "Mensual"] : ["Sesión", "Semanal"];
            Check(AlertRuleCatalog.AvailableLabels(provider.Id).SequenceEqual(windows),
                $"{provider.Name} must expose its fixed catalog of short window labels");
        }
        var alertNow = new DateTimeOffset(2024, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var weeklyReset = alertNow.AddDays(2);
        var alertState = new ProviderState(definition, new() { Id = "opencode", Enabled = true })
        {
            Reading = new([
                new("Sesión", "95%", 95, alertNow.AddHours(1)),
                new("Semanal", "85%", 85, weeklyReset),
                new("Mensual", "50%", 50, alertNow.AddDays(10))
            ])
        };
        var rules = new List<AlertRule> {
            new("opencode", "Sesión", false, 80),
            new("opencode", "Semanal", true, 80),
            new("opencode", "Mensual", true, 80)
        };
        var alerts = new UsageAlertTracker();
        var firstAlerts = alerts.Check([alertState], rules, alertNow);
        Check(firstAlerts.Count == 1 && firstAlerts[0].Details.Count == 1
            && firstAlerts[0].Details[0].StartsWith("Semanal 85%"), "Only enabled rules above their threshold must alert");
        Check(alerts.Check([alertState], rules, alertNow).Count == 0, "The same reset window must not alert on every refresh");
        alertState.Reading = alertState.Reading with { Metrics = [
            new("Sesión", "95%", 95, alertNow.AddHours(1)),
            new("Semanal", "85%", 85, weeklyReset.AddDays(7)),
            new("Mensual", "50%", 50, alertNow.AddDays(10))
        ] };
        Check(alerts.Check([alertState], rules, alertNow).Count == 1, "A new reset window must alert again");
        var sessionTracker = new UsageAlertTracker();
        var sessionRules = rules.Select(rule => rule with { Enabled = rule.Label == "Sesión" }).ToList();
        alertState.Reading = new([new("Sesión", "95%", 95, alertNow.AddHours(1))]);
        var sessionAlerts = sessionTracker.Check([alertState], sessionRules, alertNow);
        Check(sessionAlerts.Count == 1 && sessionAlerts[0].Details.Count == 1
            && sessionAlerts[0].Details[0].StartsWith("Sesión 95%"),
            "Session limits must be configurable per provider");
        alertState.Reading = alertState.Reading with { IsDemo = true };
        Check(alerts.Check([alertState], rules, alertNow).Count == 0, "Fictitious demo data must not raise alerts");
        alertState.Reading = alertState.Reading with { IsDemo = false, Error = "sin conexión" };
        Check(alerts.Check([alertState], rules, alertNow).Count == 0, "Stale readings must not raise alerts");
        alertState.Reading = new([new("Semanal", "82%", 82, null)]);
        Check(alerts.Check([alertState], rules, alertNow).Count == 1 && alerts.Check([alertState], rules, alertNow).Count == 0,
            "Metrics without a reset date must still alert once per period");
        alertState.Preference.AlertsEnabled = false;
        alertState.Reading = new([new("Mensual", "95%", 95, alertNow.AddDays(3))]);
        var codex = Providers.All.Single(provider => provider.Id == "codex");
        var otherAlertState = new ProviderState(codex, new() { Id = codex.Id, Enabled = true })
        {
            Reading = new([new("Semanal", "95%", 95, weeklyReset)])
        };
        rules.Add(new(codex.Id, "Semanal", true, 80));
        Check(alerts.Check([alertState, otherAlertState], rules, alertNow).Select(notice => notice.ProviderId)
                .SequenceEqual([codex.Id]), "Only the provider with alerts enabled must notify");
        alertState.Preference.AlertsEnabled = true;
        Check(alerts.Check([alertState], rules, alertNow).Count == 1, "Disabling alerts must not consume the reset window");

        var geminiAlerts = new UsageAlertTracker();
        var gemini = Providers.All.Single(provider => provider.Id == "gemini");
        var geminiState = new ProviderState(gemini, new() { Id = gemini.Id })
        {
            Reading = new([
                new("Gemini · Sesión", "90%", 90, alertNow.AddHours(1)),
                new("Gemini · Semanal", "99%", 99, weeklyReset, ShowInWidget: false),
                new("Claude y GPT · Semanal", "100%", 100, weeklyReset),
                new("Gemini · Mensual", "100%", 100)
            ])
        };
        AlertRule[] geminiRules = [new("gemini", "Sesión", true, 90), new("gemini", "Semanal", true, 90),
            new("gemini", "Mensual", true, 90)];
        var geminiNotice = geminiAlerts.Check([geminiState], geminiRules, alertNow).Single();
        Check(geminiNotice.Details.Count == 1 && geminiNotice.Details[0].StartsWith("Sesión 90%"),
            "Gemini must use short window rules and ignore hidden, partner and unsupported metrics");
        geminiState.Reading = new([new("Gemini · Semanal", "90%", 90, weeklyReset)]);
        Check(geminiAlerts.Check([geminiState], geminiRules, alertNow).Single().Details.Single().StartsWith("Semanal 90%"),
            "A visible Gemini weekly metric must match the weekly rule");

        var keyed = new ProviderPreference { Id = "opencode" };
        keyed.SetKey("test-secret-for-provider-tests");
        using var success = new HttpClient(new MockHandler(request => {
            Check(request.RequestUri!.AbsoluteUri == "https://opencode.ai/inference/go/v1/usage", "Wrong API endpoint");
            Check(request.Headers.Authorization?.Parameter == "test-secret-for-provider-tests", "Bearer token missing");
            return new(HttpStatusCode.OK) { Content = new StringContent(goHttp.RootElement.GetRawText()) };
        }));
        Check((await Providers.ReadAsync(definition, keyed, success)).Metrics[0].Text == "30%", "API key integration");
        using var unauthorized = new HttpClient(new MockHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        Check((await Providers.ReadAsync(definition, keyed, unauthorized)).Error?.Contains("API key") == true,
            "Invalid API key must be reported");

        var damagedKey = new ProviderPreference { Id = "opencode", ProtectedKey = Convert.ToBase64String([1, 2, 3]) };
        using var noRequests = new HttpClient(new MockHandler(_ => throw new Exception("A damaged key must not query")));
        var damagedReading = await Providers.ReadAsync(definition, damagedKey, noRequests);
        Check(damagedReading.Error == "Vuelve a introducir la API key en este usuario de Windows",
            "An unreadable DPAPI key must point to the Windows user that saved it");

        using var offline = new HttpClient(new MockHandler(_ => throw new HttpRequestException("sin red")));
        var offlineReading = await Providers.ReadAsync(definition, keyed, offline);
        Check(offlineReading.Error == "Error de conexión",
            "Network failures must report the missing connection");

        var retryAt = DateTimeOffset.Now.AddMinutes(10);
        long requests = 0;
        using var limited = new HttpClient(new MockHandler(_ => {
            requests++;
            var response = new HttpResponseMessage((HttpStatusCode)429);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(retryAt);
            return response;
        }));
        var queries = new ProviderQueries();
        var limitedFirst = await queries.ReadAsync(definition, keyed, limited);
        Check(limitedFirst.RetryAt is not null && limitedFirst.Error == "Consultas limitadas temporalmente",
            "A 429 must report the temporary limit with its retry time");
        var limitedAgain = await queries.ReadAsync(definition, keyed, limited);
        Check(requests == 1 && limitedAgain.RetryAt == limitedFirst.RetryAt
            && limitedAgain.Error is { } blockedError
            && blockedError.StartsWith("OpenCode Go limitó las consultas hasta "),
            "An existing block must not start a second query and must keep its retry time");
        var morning = new DateTimeOffset(2026, 12, 26, 9, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 26, 9, 0, 0)));
        Check(UsageError.RetryMoment(morning, morning).StartsWith("las 09:00"), "Same-day retries must show only the local time");
        Check(UsageError.RetryMoment(morning.AddDays(1), morning).StartsWith("mañana a las 09:00"),
            "Next-day retries must show mañana and the local time");
        Check(UsageError.RetryMoment(morning.AddDays(4), morning).Contains("el 30/12 a las 09:00"),
            "Later retries must show the date and the local time");

        // Sin clave no debe salir a la red: se usa la sesión local de OpenCode en WSL.
        var noKey = new ProviderPreference { Id = "opencode" };
        using var unreachable = new HttpClient(new MockHandler(_ => throw new Exception("A missing key must use the local session")));
        var localReading = await Providers.ReadAsync(definition, noKey, unreachable);
        Check(localReading.Error is not null || localReading.Metrics.Count > 0, "Missing key must fall back to the local session");

        // OpenCode en WSL: bash sale con 127 cuando no encuentra el CLI en $HOME/.opencode/bin.
        Check(Providers.OpenCodeExitError("OpenCode en WSL", wsl: true, exitCode: 127) == "OpenCode no está instalado en WSL",
            "Exit 127 from WSL must mean OpenCode is not installed in WSL");
        Check(Providers.OpenCodeExitError("OpenCode en WSL", wsl: true, exitCode: 1) == "OpenCode en WSL no devolvió los límites",
            "Other WSL exit codes must stay as missing limits");
        Check(Providers.OpenCodeExitError("OpenCode en Windows", wsl: false, exitCode: 127) == "OpenCode en Windows no devolvió los límites",
            "Exit 127 must only mean not installed for WSL");
        Exception? exitFailure = null;
        try { await Providers.RunOpenCodeAsync("cmd.exe", ["/c", "exit", "127"]); }
        catch (Exception error) { exitFailure = error; }
        Check(exitFailure is Providers.OpenCodeExitException { ExitCode: 127 },
            "A non-zero OpenCode exit must fail and preserve its exit code");

        // Gemini (Antigravity) default position, `agy -p "/usage"` parsing and widget/panel split
        Check(Providers.All[0].Id == "claude" && Providers.All[1].Id == "codex" && Providers.All[2].Id == "gemini",
            "Gemini must appear right after Claude and Codex by default");
        Check(AntigravityUsageSource.UsageArguments.SequenceEqual(["-p", "/usage", "--output-format", "json", "--print-timeout", "30s"]),
            "Gemini must query agy's non-interactive /usage command");
        var agyStart = AntigravityUsageSource.CreateStartInfo("agy.exe", "agy.log");
        Check(agyStart.CreateNoWindow && !agyStart.UseShellExecute
            && agyStart.WindowStyle == System.Diagnostics.ProcessWindowStyle.Hidden
            && agyStart.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] == "true",
            "Gemini must launch agy hidden with AGY_CLI_DISABLE_AUTO_UPDATE=true to prevent updater console flashes");
        var claudeStart = UsageSources.CreateClaudeRefreshStartInfo();
        Check(claudeStart.CreateNoWindow && !claudeStart.UseShellExecute && claudeStart.RedirectStandardInput
            && claudeStart.WindowStyle == System.Diagnostics.ProcessWindowStyle.Hidden
            && claudeStart.Environment["DISABLE_AUTOUPDATER"] == "1"
            && claudeStart.Environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] == "1",
            "Claude refresh must run hidden with auto-updater and nonessential traffic disabled");
        var codexStart = CodexUsageSource.CreateStartInfo("codex.exe");
        Check(codexStart.CreateNoWindow && !codexStart.UseShellExecute
            && codexStart.WindowStyle == System.Diagnostics.ProcessWindowStyle.Hidden
            && codexStart.ArgumentList.SequenceEqual(["-c", "check_for_update_on_startup=false", "app-server"]),
            "Codex must run hidden with startup update checks disabled");
        {
            var probeInfo = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--fake-spawn-child")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            SilentProcessJob.ConfigureHidden(probeInfo);
            using var probe = System.Diagnostics.Process.Start(probeInfo)!;
            using var job = SilentProcessJob.Attach(probe);
            Check(job is not null, "SilentProcessJob must attach to background CLI processes");
            await probe.StandardInput.WriteLineAsync("go");
            probe.StandardInput.Close();
            string outcome = (await probe.StandardOutput.ReadToEndAsync()).Trim();
            await probe.WaitForExitAsync();
            Check(outcome == "BLOCKED", $"SilentProcessJob must block child process creation, got '{outcome}'");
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
        var parsed = AntigravityUsageSource.ParseUsage(agyUsage, new DateTimeOffset(2026, 11, 29, 11, 0, 0, TimeSpan.Zero));
        Check(parsed.Error is null && parsed.Metrics.Count == 4, "Gemini must parse 4 metrics (Gemini + Claude/GPT)");
        Check(parsed.Metrics[0] is { Label: "Gemini · Sesión", Text: "8%", ShowInWidget: true }, "Gemini session metric mismatch");
        Check(parsed.Metrics[1] is { Label: "Gemini · Semanal", Text: "4%", ShowInWidget: true }, "Gemini weekly metric mismatch");
        Check(parsed.Metrics[2] is { Label: "Claude y GPT · Sesión", Text: "5%", ShowInWidget: false }, "Claude/GPT session must be popup-only");
        Check(parsed.Metrics[3] is { Label: "Claude y GPT · Semanal", Text: "8%", ShowInWidget: false }, "Claude/GPT weekly must be popup-only");
        Check(parsed.Metrics[0].ResetAt == new DateTimeOffset(2026, 11, 29, 15, 0, 0, TimeSpan.Zero), "Gemini reset time must be kept");
        var afterReset = AntigravityUsageSource.ParseUsage(agyUsage, new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));
        Check(afterReset.Metrics.All(m => m.Percent == 0), "Expired reset windows must clamp used percent to 0");
        Check(AntigravityUsageSource.ParseUsage("""{"status":"SUCCESS","response":"hi","num_turns":1}""", DateTimeOffset.UtcNow).Error is not null,
            "A model reply instead of the /usage payload must be reported as an error");

        var agyDir = Path.Combine(Path.GetTempPath(), $"usage-tray-agy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(agyDir);
        try
        {
            var agyOutput = Path.Combine(agyDir, "usage.json");
            File.WriteAllText(agyOutput, agyUsage.ReplaceLineEndings(""));
            var fromProcess = await AntigravityUsageSource.ReadFromProcessAsync(
                new System.Diagnostics.ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "type", agyOutput } });
            Check(fromProcess.Error is null && fromProcess.Metrics.Count == 4, "Gemini must read the /usage payload from agy's stdout");
            var apiKeyMode = await AntigravityUsageSource.ReadFromProcessAsync(
                new System.Diagnostics.ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "exit", "2" } });
            Check(apiKeyMode.Error == "agy usa una API key, que no informa de cuotas",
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
            var oauthWait = await AntigravityUsageSource.ReadFromProcessAsync(
                FakeAgy("interactive-log", interactiveLog), TimeSpan.FromSeconds(10), interactiveLog);
            Check(oauthWait.Error is { } oauthError
                && oauthError == "Sesión de Antigravity no iniciada"
                && !oauthError.Contains("Google", StringComparison.OrdinalIgnoreCase)
                && oauthTimer.Elapsed < TimeSpan.FromSeconds(5),
                "The exact 'triggering interactive OAuth' log line must end promptly with a short session message");

            var ignoredLog = Path.Combine(agyDir, "ignored.log");
            Exception? ignoredFailure = null;
            try
            {
                await AntigravityUsageSource.ReadFromProcessAsync(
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
                await AntigravityUsageSource.ReadFromProcessAsync(
                    FakeAgy("hang"), TimeSpan.FromMilliseconds(700), previousLog);
            }
            catch (Exception error) { previousFailure = error; }
            Check(previousFailure is OperationCanceledException,
                "A marker left in an old log must not be treated as a pending session");

            Exception? unreadableFailure = null;
            try
            {
                await AntigravityUsageSource.ReadFromProcessAsync(FakeAgy("hang"), TimeSpan.FromMilliseconds(700), agyDir);
            }
            catch (Exception error) { unreadableFailure = error; }
            Check(unreadableFailure is OperationCanceledException,
                "A log read failure must not be treated as a pending session");

            var timeoutTimer = System.Diagnostics.Stopwatch.StartNew();
            Exception? timeoutFailure = null;
            try
            {
                await AntigravityUsageSource.ReadFromProcessAsync(FakeAgy("hang"), TimeSpan.FromMilliseconds(500));
            }
            catch (Exception error) { timeoutFailure = error; }
            Check(timeoutFailure is OperationCanceledException && timeoutTimer.Elapsed < TimeSpan.FromSeconds(5),
                "A silent agy wait must hit the total deadline");

            var network = await AntigravityUsageSource.ReadFromProcessAsync(FakeAgy("network"), TimeSpan.FromSeconds(10));
            Check(network.Error == "Sin conexión con Antigravity",
                "A network failure must stay distinguishable from a missing session");

            var processError = await AntigravityUsageSource.ReadFromProcessAsync(FakeAgy("error"), TimeSpan.FromSeconds(10));
            Check(processError.Error == "agy terminó con un error",
                "A process failure must stay distinguishable from a missing session");
        }
        finally { Directory.Delete(agyDir, true); }

        var localNow = new DateTimeOffset(2024, 12, 26, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2024, 12, 26, 12, 0, 0)));
        Check(ProviderPanel.FormatReset(new DateTimeOffset(2024, 12, 26, 21, 10, 0, localNow.Offset), localNow) == "Reinicio 21:10",
            "Same-day reset must show only the time without colon");
        Check(ProviderPanel.FormatReset(new DateTimeOffset(2024, 12, 27, 13, 30, 0, localNow.Offset), localNow) == "Reinicio mañana 13:30",
            "Next-day reset must show mañana and time");
        Check(ProviderPanel.FormatReset(new DateTimeOffset(2024, 12, 30, 23, 59, 0, localNow.Offset), localNow) == "Reinicio lun 30/12 23:59",
            "Later reset must show abbreviated weekday, date and time without colon or trailing dot");

        Console.WriteLine("OK: Go/Gemini parsing, Antigravity auth wait and deadline, reset formatting, HTTP errors, backoff, settings, ordering and DPAPI credentials.");
    }

    public static void Preview(string directory)
    {
        Exception? failure = null;
        var thread = new Thread(() => {
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                Application.EnableVisualStyles();
                Directory.CreateDirectory(directory);
                var states = Providers.All.Select(d => new ProviderState(d, new() { Id = d.Id, Enabled = true }) {
                    UpdatedAt = DateTimeOffset.Now,
                    Reading = new([new("Sesión", "30%", 30, DateTimeOffset.Now.AddHours(2)), new("Semanal", "75%", 75, DateTimeOffset.Now.AddDays(1).AddHours(1))])
                }).ToArray();
                states.Single(s => s.Definition.Id == "claude").Reading = states.Single(s => s.Definition.Id == "claude").Reading with {
                    Error = "limitado hasta 14:30", RetryAt = DateTimeOffset.Now.AddMinutes(10)
                };
                states.Single(s => s.Definition.Id == "gemini").Reading = AntigravityUsageSource.DemoReading(DateTimeOffset.Now);
                var openCode = states.Single(s => s.Definition.Id == "opencode");
                openCode.Preference.ProtectedKey = "opaque-saved-key";
                openCode.Reading = new([new("Sesión", "30%", 30, DateTimeOffset.Now.AddHours(2)), new("Semanal", "75%", 75, DateTimeOffset.Now.AddDays(3)), new("Mensual", "50%", 50, DateTimeOffset.Now.AddDays(12))]);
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
                Check(!panelTexts.Any(t => t.Contains("OpenRouter") || t.Contains("Ollama")),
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
                    Metrics = states[0].Reading.Metrics.Select(metric => metric with { Text = "91%", Percent = 91 }).ToArray()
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
                sample.Reading = new([], string.Join(' ', Enumerable.Repeat("Error de conexión", 14)));
                panel.UpdateReading([sample], false);
                Check(panel.Height > shortHeight && panel.AccessibleDescription!.Contains(sample.Reading.Error!),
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
                var single = UsageAlertText.Build([
                    new("opencode", "OpenCode Go", ["Semanal 85% · Reinicio lun 30/12 23:59", "Mensual 82%"])
                ]);
                Check(single.Title == "OpenCode Go: cerca del límite", "A single-provider notification names the provider");
                Check(single.Body == "Semanal 85% · Reinicio lun 30/12 23:59\nMensual 82%", "Each window goes on its own line");
                var several = UsageAlertText.Build([
                    new("claude", "Claude", ["Semanal 91%"]),
                    new("codex", "Codex", ["Sesión 95%"])
                ]);
                Check(several.Title == "Cerca del límite de uso", "Several providers share a generic title");
                Check(several.Body == "Claude · Semanal 91%\nCodex · Sesión 95%", "Each line names its provider");

                TrayPreferences? savedSettings = null;
                bool? savedStartup = null;
#if DEBUG
                string? previewProvider = null;
                IReadOnlyList<AlertRule> previewRules = [];
#endif
                states.Single(s => s.Definition.Id == "gemini").Reading = new([new("Gemini · Semanal", "4%", 4)]);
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
                Check(!controls.OfType<TextBox>().Any(input => input.UseSystemPasswordChar)
                    && !controls.OfType<Label>().Any(label => label.Text.Contains("API key") || label.Text.Contains("Las claves se guardan")),
                    "Configuration must omit the API key field and its instructions");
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
                Check(!listedIds.Contains("openrouter") && !listedIds.Contains("ollama")
                    && listedIds.Length == Providers.All.Length,
                    "Configuration must only list active providers");
                Check(list.Items[^1].Bounds.Bottom <= list.ClientSize.Height, "Configuration must show every provider initially");
                var geminiItem = list.Items.Cast<ListViewItem>().Single(item => item.Text == "Antigravity");
                Check(geminiItem.SubItems[2].Text == "S 90% · W 90%", "Gemini must start with every window active at 90 %");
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
                    && receive.Checked && openCodeItem.SubItems[2].Text == "S 90% · W 90% · M 90%",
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
                Check(!sessionPercent.Enabled && sessionPercent.Value == 90 && openCodeItem.SubItems[2].Text == "W 90% · M 90%",
                    "Inactive limits must keep their threshold and disable their inputs");
                session.Checked = true;
                Check(openCodeItem.SubItems[2].Text == "S 90% · W 90% · M 90%", "The summary must follow window order");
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
                Check(previewProvider == "opencode" && previewRules.SequenceEqual([new AlertRule("opencode", "Sesión", true, 92)]),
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
                controls.OfType<Button>().Single(b => b.Text == "Guardar").PerformClick();
                var saved = savedSettings?.Providers;
                Check(savedSettings?.DarkMode == true && savedStartup == false, "Configuration UI failed to save theme or startup");
                Check(savedSettings?.Layout == WidgetLayout.SingleRow, "Configuration UI failed to save the selected layout");
                Check(saved?.Single(p => p.Id == "opencode").AlertsEnabled == false
                    && saved.Where(p => p.Id != "opencode").All(p => p.AlertsEnabled),
                    "Configuration UI failed to save per-provider alert preferences");
                Check(savedSettings?.EffectiveAlertRules.Contains(new AlertRule("opencode", "Sesión", true, 92)) == true
                    && savedSettings.EffectiveAlertRules.Contains(new AlertRule("opencode", "Mensual", false, 90)),
                    "Configuration UI failed to save edited limit rules");
                Check(saved is not null && saved.All(p => !p.Enabled) && saved[openCodeIndex - 1].Id == "opencode"
                    && saved[openCodeIndex - 1].ProtectedKey == "opaque-saved-key",
                    "Configuration UI must preserve the saved key, provider order and hidden state");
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
        using var client = new HttpClient(new MockHandler(_ => throw new Exception("Demo must not send HTTP requests")));
        try
        {
            foreach (var id in new[] { "opencode" })
            {
                var definition = Providers.All.Single(p => p.Id == id);
                var preference = new ProviderPreference { Id = id };
                Environment.SetEnvironmentVariable(variable, null);
                var normal = await Providers.ReadAsync(definition, preference, client);
                Check(!normal.IsDemo, $"{id}: demo must be off by default");

                Environment.SetEnvironmentVariable(variable, "1");
                var now = DateTimeOffset.UtcNow;
                var demo = await Providers.ReadAsync(definition, preference, client);
                Check(demo.IsDemo && demo.Error is null && demo.Metrics.Count > 1, $"{id}: missing demo metrics");
                Check(demo.Metrics[0].Percent is >= 0 and <= 100 && demo.Metrics[0].ResetAt > now,
                    $"{id}: widget must show a demo percentage with a future reset");
                Check(!new ProviderState(definition, preference).ShouldRead(now, true), $"{id}: demo must respect visibility settings");
            }
        }
        finally { Environment.SetEnvironmentVariable(variable, original); }
        Console.WriteLine("OK: demo opt-in, metrics, future resets and visibility without keys or HTTP requests.");
    }

    private sealed class MockHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(handler(request));
    }
}
