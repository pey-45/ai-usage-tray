using System.Drawing;
using System.Net;
using System.Net.Http.Headers;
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
        {"usage":{"rolling":{"percent":30,"resetsAt":"2026-11-28T17:00:00Z"},
        "weekly":{"percent":100,"resetsAt":"2026-12-01T00:00:00Z"},"monthly":{"percent":50,"resetsAt":null}}}
        """);
        var reading = Providers.ParseOpenCode(go.RootElement);
        Check(reading.Metrics.Count == 3 && reading.Metrics[0].Percent == 30 && reading.Metrics[2].ResetAt is null, "Go windows or null resets");
        using var router = JsonDocument.Parse("""
        {"data":{"usage_monthly":12.34,"limit":100,"limit_remaining":40,"limit_reset":"monthly"}}
        """);
        var money = Providers.ParseOpenRouter(router.RootElement);
        Check(money.Metrics[0].Text == "$12.34" && money.Metrics[1].Text == "$40.00", "OpenRouter currency or monthly usage");
        Check(money.Metrics[2].Percent == 60, "Budget consumption must use the key budget, not monthly spend");
        using var unlimited = JsonDocument.Parse("""{"data":{"usage_monthly":0,"limit":null,"limit_remaining":null}}""");
        Check(Providers.ParseOpenRouter(unlimited.RootElement).Metrics[1].Text == "Sin límite", "Unlimited is not zero remaining");
        using var absent = JsonDocument.Parse("""{"usage":{}}""");
        Check(Providers.ParseOpenCode(absent.RootElement).Error is not null, "Absent Go windows shown as zero");

        var preferences = ProviderSettings.Normalize([
            new() { Id = "openrouter", Enabled = true }, new() { Id = "unknown", Enabled = true },
            new() { Id = "openrouter", Enabled = false }
        ]);
        Check(preferences.Count == Providers.All.Length && preferences[0].Id == "openrouter", "Order, unknown IDs or duplicates");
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
            Check(legacySettings.DarkMode is null && legacySettings.Providers[0].Id == "openrouter"
                && legacySettings.Providers[0].ReadKey() == "test-secret-for-provider-tests", "Legacy settings migration");
            ProviderSettings.Save(new TrayPreferences(preferences, true), temporary);
            var disk = File.ReadAllText(temporary);
            Check(!disk.Contains("test-secret-for-provider-tests"), "Secret written in plaintext");
            var savedSettings = ProviderSettings.Load(temporary);
            Check(savedSettings.DarkMode == true, "Theme preference is not persisted");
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

        var definition = Providers.All.Single(p => p.Id == "openrouter");
        var preference = preferences[0];
        using var success = new HttpClient(new MockHandler(request => {
            Check(request.RequestUri!.AbsoluteUri == "https://openrouter.ai/api/v1/key", "Wrong API endpoint");
            Check(request.Headers.Authorization?.Parameter == "test-secret-for-provider-tests", "Bearer token missing");
            return new(HttpStatusCode.OK) { Content = new StringContent(router.RootElement.GetRawText()) };
        }));
        Check((await Providers.ReadAsync(definition, preference, success)).Metrics[0].Text == "$12.34", "HTTP integration");
        foreach (var code in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.InternalServerError })
        {
            using var client = new HttpClient(new MockHandler(_ => new(code)));
            Check((await Providers.ReadAsync(definition, preference, client)).Error is not null, "HTTP error swallowed");
        }
        int throttleRequests = 0;
        using var throttled = new HttpClient(new MockHandler(_ => {
            throttleRequests++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(7));
            return response;
        }));
        var queries = new ProviderQueries();
        var throttledReading = await queries.ReadAsync(definition, preference, throttled);
        Check(throttledReading.RetryAt > DateTimeOffset.Now.AddMinutes(6), "Retry-After ignored");
        var blockedState = new ProviderState(definition, new() { Enabled = true }, queries);
        Check(!blockedState.ShouldRead(DateTimeOffset.Now, true), "Manual refresh must respect a block received by connection testing");
        var blockedTest = await queries.ReadAsync(definition, preference, throttled);
        Check(throttleRequests == 1 && blockedTest.RetryAt == throttledReading.RetryAt,
            "Connection testing must reuse the shared block without sending another request");
        Check(queries.CanRead(queries.BlockedUntil), "Provider should become eligible once Retry-After expires");
        using var malformed = new HttpClient(new MockHandler(_ => new(HttpStatusCode.OK) { Content = new StringContent("{}") }));
        Check((await Providers.ReadAsync(definition, preference, malformed)).Error is not null, "Malformed response was not contained");
        var noKey = new ProviderPreference { Id = "openrouter" };
        using var unreachable = new HttpClient(new MockHandler(_ => throw new Exception("A missing credential must not make a network request")));
        Check((await Providers.ReadAsync(definition, noKey, unreachable)).Error is not null, "Missing API key");
        using var ollama = JsonDocument.Parse("""
        {"included":{"balance_usd":72.5,"allowance_usd":100,"period":{"from":"2026-11-01T00:00:00Z","until":"2026-12-01T00:00:00Z"}},"purchased":{"balance_usd":25}}
        """);
        var cloud = Providers.ParseOllama(ollama.RootElement);
        Check(cloud.Metrics[0].Text == "$72.50" && cloud.Metrics[1].Text == "$25.00"
            && cloud.Metrics[2].Percent == 27.5, "Ollama balances and included usage");
        using var legacy = JsonDocument.Parse("""
        {"included":{"session":{"remaining_percent":75,"resets_at":"2026-12-01T00:00:00Z"},"weekly":{"remaining_percent":40,"resets_at":"2026-12-02T00:00:00Z"}},"purchased":{"balance_usd":0}}
        """);
        var oldPlan = Providers.ParseOllama(legacy.RootElement);
        Check(oldPlan.Metrics[0].Percent == 25 && oldPlan.Metrics[1].Percent == 60, "Ollama remaining percentages must be converted to used");
        var ollamaPreference = new ProviderPreference { Id = "ollama" };
        ollamaPreference.SetKey("fake-ollama-key");
        using var ollamaClient = new HttpClient(new MockHandler(request => {
            Check(request.RequestUri!.AbsoluteUri == "https://ollama.com/api/balance"
                && request.Headers.Authorization?.Parameter == "fake-ollama-key", "Ollama endpoint or authentication");
            return new(HttpStatusCode.OK) { Content = new StringContent(ollama.RootElement.GetRawText()) };
        }));
        Check((await Providers.ReadAsync(Providers.All.Single(p => p.Id == "ollama"), ollamaPreference, ollamaClient)).Metrics[0].Text == "$72.50", "Ollama HTTP integration");

        // Gemini (Antigravity) default position, `agy -p "/usage"` parsing and widget/panel split
        Check(Providers.All[0].Id == "claude" && Providers.All[1].Id == "codex" && Providers.All[2].Id == "gemini",
            "Gemini must appear right after Claude and Codex by default");
        Check(AntigravityUsageSource.UsageArguments.SequenceEqual(["-p", "/usage", "--output-format", "json", "--print-timeout", "30s"]),
            "Gemini must query agy's non-interactive /usage command");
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
        Check(parsed.Metrics[0] is { Label: "Gemini · 5 horas", Text: "8%", ShowInWidget: true }, "Gemini 5h metric mismatch");
        Check(parsed.Metrics[1] is { Label: "Gemini · Semanal", Text: "4%", ShowInWidget: true }, "Gemini weekly metric mismatch");
        Check(parsed.Metrics[2] is { Label: "Claude y GPT · 5 horas", Text: "5%", ShowInWidget: false }, "Claude/GPT 5h must be popup-only");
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

        Console.WriteLine("OK: Go/OpenRouter/Gemini parsing, HTTP errors, backoff, settings, ordering and DPAPI credentials.");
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
                    Reading = new([new("5 horas", "30%", 30, DateTimeOffset.Now.AddHours(2)), new("Semanal", "75%", 75)])
                }).ToArray();
                states.Single(s => s.Definition.Id == "gemini").Reading = AntigravityUsageSource.DemoReading(DateTimeOffset.Now);
                states.Single(s => s.Definition.Id == "opencode").Reading = new([new("5 horas", "30%", 30), new("Semanal", "75%", 75), new("Mensual", "50%", 50)]);
                states.Single(s => s.Definition.Id == "openrouter").Reading = new([new("Gasto mensual", "$12.34"), new("Presupuesto restante de la clave", "$40.00"), new("Presupuesto consumido", "60%", 60)]);
                states.Single(s => s.Definition.Id == "ollama").Reading = new([new("Créditos del plan restantes", "$72.50"), new("Créditos comprados restantes", "$25.00"), new("Consumo del periodo", "28%", 27.5)]);
                using var form = new ConfigurationForm(states, null, true, (_, _) => { }) { Opacity = 0, ShowInTaskbar = false };
                form.Show();
                Application.DoEvents();
                form.PerformLayout();
                using var image = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(Path.Combine(directory, "providers.png"));
                using var panel = new ProviderPanel(states, new Rectangle(900, 1000, 300, 48), () => Task.CompletedTask, () => { });
                panel.Opacity = 0;
                panel.Show();
                Application.DoEvents();
                panel.PerformLayout();
                panel.UpdateReading(states, false);
                using var details = new Bitmap(panel.Width, panel.Height);
                panel.DrawToBitmap(details, new Rectangle(Point.Empty, details.Size));
                details.Save(Path.Combine(directory, "details.png"));
                var scrolling = panel.Controls.OfType<ProviderScrollPanel>().Single();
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
                using var editor = new ConfigurationForm(states, null, true, (preferences, startup) => {
                    savedSettings = preferences;
                    savedStartup = startup;
                }) { Opacity = 0, ShowInTaskbar = false };
                editor.Show();
                Application.DoEvents();
                IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));
                var controls = Descendants(editor).ToArray();
                var list = controls.OfType<ListView>().Single();
                Check(list.Items[^1].Bounds.Bottom <= list.ClientSize.Height, "Configuration must show every provider initially");
                var tabs = controls.OfType<TabControl>().Single();
                tabs.SelectedIndex = 1;
                var theme = controls.OfType<ComboBox>().Single();
                theme.Focus();
                theme.DroppedDown = true;
                Check(theme.DroppedDown, "Theme selector must open its native dropdown");
                theme.DroppedDown = false;
                theme.SelectedIndex = 2;
                tabs.SelectedIndex = 0;
                foreach (ListViewItem item in list.Items) item.Selected = false;
                int openRouterIndex = list.Items.Cast<ListViewItem>().ToList().FindIndex(i => ((ProviderPreference)i.Tag!).Id == "openrouter");
                list.Items[openRouterIndex].Selected = true;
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
                Check(saved is not null && saved.All(p => !p.Enabled) && saved[openRouterIndex - 1].Id == "openrouter"
                    && saved[openRouterIndex - 1].ReadKey() == "ui-test-key", "Configuration UI failed to save key, order or hidden state");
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
            foreach (var id in new[] { "opencode", "openrouter", "ollama" })
            {
                var definition = Providers.All.Single(p => p.Id == id);
                var preference = new ProviderPreference { Id = id };
                Environment.SetEnvironmentVariable(variable, null);
                var normal = await Providers.ReadAsync(definition, preference, client);
                Check(!normal.IsDemo && normal.Error?.StartsWith("Falta la API key") == true, $"{id}: demo must be off by default");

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
