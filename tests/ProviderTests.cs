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
            File.WriteAllText(temporary, JsonSerializer.Serialize(preferences));
            var legacySettings = ProviderSettings.Load(temporary);
            Check(legacySettings.DarkMode is null && legacySettings.Layout == WidgetLayout.SingleRow
                && legacySettings.Providers[0].Id == "opencode"
                && legacySettings.Providers[0].ReadKey() == "test-secret-for-provider-tests", "Legacy settings migration");
            File.WriteAllText(temporary, JsonSerializer.Serialize(new { Providers = preferences, DarkMode = true }));
            Check(ProviderSettings.Load(temporary).Layout == WidgetLayout.SingleRow, "Existing settings must default to one row");
            ProviderSettings.Save(new TrayPreferences(preferences, true, WidgetLayout.TwoRows), temporary);
            var disk = File.ReadAllText(temporary);
            Check(!disk.Contains("test-secret-for-provider-tests"), "Secret written in plaintext");
            var savedSettings = ProviderSettings.Load(temporary);
            Check(savedSettings.DarkMode == true, "Theme preference is not persisted");
            Check(savedSettings.Layout == WidgetLayout.TwoRows, "Widget layout preference is not persisted");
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

        // Sin clave no debe salir a la red: se usa la sesión local de OpenCode en WSL.
        var noKey = new ProviderPreference { Id = "opencode" };
        using var unreachable = new HttpClient(new MockHandler(_ => throw new Exception("A missing key must use the local session")));
        var localReading = await Providers.ReadAsync(definition, noKey, unreachable);
        Check(localReading.Error is not null || localReading.Metrics.Count > 0, "Missing key must fall back to the local session");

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
            Check(apiKeyMode.Error?.Contains("API key") == true, "agy exit code 2 (API key mode) must explain the missing account quota");
        }
        finally { Directory.Delete(agyDir, true); }

        var localNow = new DateTimeOffset(2024, 12, 26, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2024, 12, 26, 12, 0, 0)));
        Check(ProviderPanel.FormatReset(new DateTimeOffset(2024, 12, 26, 21, 10, 0, localNow.Offset), localNow) == "Reinicio 21:10",
            "Same-day reset must show only the time without colon");
        Check(ProviderPanel.FormatReset(new DateTimeOffset(2024, 12, 27, 13, 30, 0, localNow.Offset), localNow) == "Reinicio mañana 13:30",
            "Next-day reset must show mañana and time");
        Check(ProviderPanel.FormatReset(new DateTimeOffset(2024, 12, 30, 23, 59, 0, localNow.Offset), localNow) == "Reinicio lun 30/12 23:59",
            "Later reset must show abbreviated weekday, date and time without colon or trailing dot");

        Console.WriteLine("OK: Go/Gemini parsing, reset formatting, HTTP errors, backoff, settings, ordering and DPAPI credentials.");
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
                states.Single(s => s.Definition.Id == "opencode").Reading = new([new("Sesión", "30%", 30, DateTimeOffset.Now.AddHours(2)), new("Semanal", "75%", 75, DateTimeOffset.Now.AddDays(3)), new("Mensual", "50%", 50, DateTimeOffset.Now.AddDays(12))]);
                using var form = new ConfigurationForm(states, null, WidgetLayout.SingleRow, true, (_, _) => { }) { Opacity = 0, ShowInTaskbar = false };
                form.Show();
                Application.DoEvents();
                form.PerformLayout();
                using var image = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(Path.Combine(directory, "providers.png"));
                using var panel = new ProviderPanel(states, new Rectangle(900, 1000, 300, 48), () => Task.CompletedTask, () => { });
                Check(panel.FormBorderStyle == FormBorderStyle.None && string.IsNullOrEmpty(panel.Text),
                    "Panel must not have a title bar or caption");
                panel.Opacity = 0;
                panel.Show();
                Application.DoEvents();
                panel.PerformLayout();
                panel.UpdateReading(states, false);
                using var details = new Bitmap(panel.Width, panel.Height);
                panel.DrawToBitmap(details, new Rectangle(Point.Empty, details.Size));
                details.Save(Path.Combine(directory, "details.png"));
                var scrolling = panel.Controls.OfType<ProviderScrollPanel>().Single();
                IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));
                var panelTexts = Descendants(scrolling.Items).OfType<Label>().Select(l => l.Text).ToArray();
                Check(!panelTexts.Any(t => t.Contains("OpenRouter") || t.Contains("Ollama")),
                    "Removed providers must not appear in ProviderPanel");
                Check(!panelTexts.Any(t => t.Contains("Consultado a las", StringComparison.OrdinalIgnoreCase)
                    || t.Contains("limitado hasta", StringComparison.OrdinalIgnoreCase)
                    || t.Contains("último dato válido", StringComparison.OrdinalIgnoreCase)),
                    "Query tracking and rate-limit timestamps must be hidden from ProviderPanel");
                Check(!panelTexts.Any(t => t.StartsWith("Reinicio:", StringComparison.Ordinal)),
                    "Reset labels must not include a colon");
                scrolling.ScrollWheel(-30, 3);
                scrolling.ScrollWheel(-30, 3);
                scrolling.ScrollWheel(-30, 3);
                Check(scrolling.ScrollOffset == 0, "Partial wheel steps should accumulate");
                scrolling.ScrollWheel(-30, 3);
                Check(scrolling.ScrollOffset == 3 * scrolling.Font.Height, "Partial wheel steps must sum to a full movement");
                scrolling.ScrollWheel(120, 0);
                Check(scrolling.ScrollOffset == 3 * scrolling.Font.Height, "Respect the Windows setting that disables wheel scrolling");
                scrolling.ScrollTo(int.MaxValue);
                Check(scrolling.ScrollOffset > 0, "Details must scroll when content exceeds the viewport");
                int oldOffset = scrolling.ScrollOffset;
                panel.UpdateReading(states, false);
                Check(scrolling.ScrollOffset == oldOffset, "Refresh must preserve scroll position");
                panel.DrawToBitmap(details, new Rectangle(Point.Empty, details.Size));
                details.Save(Path.Combine(directory, "details-bottom.png"));
                panel.Close();
                form.Close();

                TrayPreferences? savedSettings = null;
                bool? savedStartup = null;
                using var editor = new ConfigurationForm(states, null, WidgetLayout.TwoRows, true, (preferences, startup) => {
                    savedSettings = preferences;
                    savedStartup = startup;
                }) { Opacity = 0, ShowInTaskbar = false };
                editor.Show();
                Application.DoEvents();
                var controls = Descendants(editor).ToArray();
                var list = controls.OfType<ListView>().Single();
                var listedIds = list.Items.Cast<ListViewItem>().Select(i => ((ProviderPreference)i.Tag!).Id).ToArray();
                Check(!listedIds.Contains("openrouter") && !listedIds.Contains("ollama")
                    && listedIds.Length == Providers.All.Length,
                    "Configuration must only list active providers");
                Check(list.Items[^1].Bounds.Bottom <= list.ClientSize.Height, "Configuration must show every provider initially");
                var tabs = controls.OfType<TabControl>().Single();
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
                list.Items[openCodeIndex].Selected = true;
                Application.DoEvents();
                controls.OfType<TextBox>().Single().Text = "ui-test-key";
                controls.OfType<Button>().Single(b => b.Text == "Subir").PerformClick();
                foreach (ListViewItem item in list.Items) item.Checked = false;
                tabs.SelectedIndex = 2;
                var startup = controls.OfType<CheckBox>().Single();
                Check(startup.Checked, "Startup checkbox must reflect the current setting");
                startup.Checked = false;
                controls.OfType<Button>().Single(b => b.Text == "Guardar").PerformClick();
                var saved = savedSettings?.Providers;
                Check(savedSettings?.DarkMode == true && savedStartup == false, "Configuration UI failed to save theme or startup");
                Check(savedSettings?.Layout == WidgetLayout.SingleRow, "Configuration UI failed to save the selected layout");
                Check(saved is not null && saved.All(p => !p.Enabled) && saved[openCodeIndex - 1].Id == "opencode"
                    && saved[openCodeIndex - 1].ReadKey() == "ui-test-key", "Configuration UI failed to save key, order or hidden state");
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
        Console.WriteLine("OK: configuration and details previews rendered.");
    }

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
