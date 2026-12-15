using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using UsageTray;

if (args.FirstOrDefault() == "--fake-spawn-child")
{
    var desktopName = new StringBuilder(128);
    if (NativeProbe.GetConsoleWindow() != 0
        || !NativeProbe.GetUserObjectInformationW(NativeProbe.GetThreadDesktop(NativeProbe.GetCurrentThreadId()),
            2, desktopName, (uint)desktopName.Capacity * sizeof(char), out _)
        || !desktopName.ToString().StartsWith("UsageTray-", StringComparison.Ordinal))
    {
        Console.WriteLine("WRONG_DESKTOP_OR_CONSOLE");
        Environment.ExitCode = 1;
        return;
    }

    try
    {
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0")
        {
            UseShellExecute = false
        });
        child?.WaitForExit(5000);
        Console.WriteLine("SPAWNED");
    }
    catch (System.ComponentModel.Win32Exception)
    {
        Console.WriteLine("BLOCKED");
    }
    return;
}

if (args.FirstOrDefault() == "--fake")
{
    var mode = args[1];
    if (mode == "eof") return;
    using var initialize = JsonDocument.Parse((await Console.In.ReadLineAsync())!);
    if (initialize.RootElement.GetProperty("method").GetString() != "initialize")
        throw new Exception("Missing initialize");
    Console.WriteLine("{\"id\":1,\"result\":{}}");
    using var initialized = JsonDocument.Parse((await Console.In.ReadLineAsync())!);
    if (initialized.RootElement.GetProperty("method").GetString() != "initialized")
        throw new Exception("Missing initialized");
    using var query = JsonDocument.Parse((await Console.In.ReadLineAsync())!);
    if (query.RootElement.GetProperty("method").GetString() != "account/rateLimits/read")
        throw new Exception("Unexpected RPC");
    if (mode == "hang") { await Task.Delay(Timeout.Infinite); return; }
    if (mode == "error")
        Console.WriteLine("{\"id\":2,\"error\":{\"code\":-32600,\"message\":\"Sign in\"}}");
    else
    {
        // A full stderr pipe must not deadlock the reader; notifications are not responses.
        Console.Error.Write(new string('x', 100_000));
        Console.Error.Flush();
        Console.WriteLine("{\"method\":\"account/updated\",\"params\":{}}");
        Console.WriteLine("{\"id\":99,\"result\":{}}");
        Console.WriteLine("{\"id\":2,\"result\":{\"rateLimits\":{\"primary\":{\"windowDurationMins\":300,\"usedPercent\":42,\"resetsAt\":4102444800},\"secondary\":null}}}");
    }
    await Console.In.ReadToEndAsync();
    return;
}

if (args.FirstOrDefault() == "--fake-claude-write")
{
    // Renovación simulada: escribe unas credenciales válidas y termina.
    string token = args.Length > 3 ? args[3] : "refreshed-token";
    File.WriteAllText(args[1], $"{{\"claudeAiOauth\":{{\"accessToken\":\"{token}\",\"expiresAt\":{long.Parse(args[2])}}}}}");
    Console.WriteLine("refreshed");
    return;
}

var fakeOpenCodeMode = (args.FirstOrDefault() == "--standalone" || args.FirstOrDefault() == "-d")
    ? Environment.GetEnvironmentVariable("USAGETRAY_FAKE_OPENCODE") : null;
if (fakeOpenCodeMode is not null)
{
    switch (fakeOpenCodeMode)
    {
        case "ok":
            Console.WriteLine("{\"data\":{\"go\":{\"rolling\":{\"percent\":30,\"resetsAt\":1764349200000}," +
                "\"weekly\":{\"percent\":100,\"resetsAt\":\"2026-12-01T10:00:00Z\"},\"monthly\":{\"percent\":50,\"resetsAt\":null}}}}");
            return;
        case "bad":
            Console.WriteLine("{not json");
            return;
        case "null-data":
            Console.WriteLine("{\"data\":null}");
            return;
        case "empty":
            return;
        case "string":
            Console.WriteLine("\"text\"");
            return;
        case "invalid-op":
            Console.WriteLine("{\"data\":{\"go\":{\"rolling\":{\"percent\":\"x\"}}}}");
            return;
        case "exit127":
            Environment.ExitCode = 127;
            return;
        case "exit1":
            Environment.ExitCode = 1;
            return;
        default:
            await Task.Delay(Timeout.Infinite);
            return;
    }
}

var fakeCodexMode = args.Contains("app-server")
    ? Environment.GetEnvironmentVariable("USAGETRAY_FAKE_CODEX") : null;
if (fakeCodexMode is not null)
{
    if (fakeCodexMode == "eof") return;
    using var initialize = JsonDocument.Parse((await Console.In.ReadLineAsync())!);
    if (initialize.RootElement.GetProperty("method").GetString() != "initialize")
        throw new Exception("Missing initialize");
    Console.WriteLine("{\"id\":1,\"result\":{}}");
    using var initialized = JsonDocument.Parse((await Console.In.ReadLineAsync())!);
    if (initialized.RootElement.GetProperty("method").GetString() != "initialized")
        throw new Exception("Missing initialized");
    using var query = JsonDocument.Parse((await Console.In.ReadLineAsync())!);
    if (query.RootElement.GetProperty("method").GetString() != "account/rateLimits/read")
        throw new Exception("Unexpected RPC");
    if (fakeCodexMode == "hang") { await Task.Delay(Timeout.Infinite); return; }
    switch (fakeCodexMode)
    {
        case "error":
            Console.WriteLine("{\"id\":2,\"error\":{\"code\":-32600,\"message\":\"Sign in\"}}");
            break;
        case "signed-out":
            Console.WriteLine("{\"id\":2,\"error\":{\"code\":-32600,\"message\":\"codex account authentication required to read rate limits\"}}");
            break;
        case "expired":
            Console.WriteLine("{\"id\":2,\"error\":{\"code\":-32603,\"message\":\"failed to fetch codex rate limits: 401 Unauthorized\"}}");
            break;
        case "bad":
            Console.WriteLine("{not json");
            break;
        default:
            Console.WriteLine("{\"id\":2,\"result\":{\"rateLimits\":{\"primary\":{\"windowDurationMins\":300,\"usedPercent\":42,\"resetsAt\":4102444800},\"secondary\":null}}}");
            break;
    }
    await Console.In.ReadToEndAsync();
    return;
}

var fakeAgyMode = args.FirstOrDefault() == "-p" && args.Contains("/usage")
    ? Environment.GetEnvironmentVariable("USAGETRAY_FAKE_AGY") : null;
if (fakeAgyMode is not null)
{
    switch (fakeAgyMode)
    {
        case "usage":
            Console.WriteLine("{\"command\":{\"data\":{\"groups\":[{\"name\":\"Gemini\",\"buckets\":[{\"id\":\"gemini-5h\",\"window\":\"5h\",\"remaining_fraction\":0.5}]}]}}}");
            return;
        case "network":
            Console.Error.WriteLine("dial tcp 203.0.113.1:443: connect: connection refused");
            Environment.ExitCode = 1;
            return;
        default:
            await Task.Delay(Timeout.Infinite);
            return;
    }
}

if (args.FirstOrDefault() == "--fake-agy")
{
    var mode = args[1];
    switch (mode)
    {
        case "interactive-log":
            File.WriteAllText(args[2],
                "triggering interactive OAuth\n" +
                "Failed to open browser: fork/exec rundll32.exe: operation not permitted\n");
            break;
        case "ignored-oauth-log":
            File.WriteAllText(args[2],
                "non-interactive OAuth\nOAuth authentication refreshed\nOAuth authentication failed\n");
            break;
        case "network":
            Console.Error.WriteLine("dial tcp 203.0.113.1:443: connect: connection refused");
            Environment.ExitCode = 1;
            return;
        case "error":
            Console.Error.WriteLine("unexpected agy failure");
            Environment.ExitCode = 1;
            return;
        case "exit-zero-empty":
            return;
        case "usage":
            Console.WriteLine(args[2]);
            return;
        case "short-log":
            File.WriteAllText(args[2], "abc\n");
            return;
        case "truncate-log":
            File.WriteAllText(args[2], "short\n");
            break;
    }
    await Task.Delay(Timeout.Infinite);
    return;
}

if (args.FirstOrDefault() == "--live")
{
    var live = await CodexSource.ReadAsync();
    if (live.Error is not null) throw new Exception(live.Error.Message);
    Console.WriteLine($"Live OK: 5h={live.Metrics.FirstOrDefault(m => m.Window == MetricWindow.Session)?.Percent}, " +
        $"week={live.Metrics.FirstOrDefault(m => m.Window == MetricWindow.Weekly)?.Percent}");
    return;
}

if (args.FirstOrDefault() == "--preview")
{
    ProviderTests.Preview(args[1]);
    return;
}

var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
ProviderReading Parse(string json) => CodexSource.ParseLimits(JsonDocument.Parse(json).RootElement, now);
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

var weeklyOnly = Parse("""
{"rateLimits":{"primary":{"windowDurationMins":10080,"usedPercent":72,"resetsAt":1800001000},"secondary":null}}
""");
Check(weeklyOnly.Metrics.Count == 1 && weeklyOnly.Metrics[0].Window == MetricWindow.Weekly
    && weeklyOnly.Metrics[0].Percent == 72, "Weekly-only bucket mislabeled as session");
var multiple = Parse("""
{"rateLimits":{"primary":{"windowDurationMins":300,"usedPercent":99,"resetsAt":1800001000}},
 "rateLimitsByLimitId":{"codex":{"primary":{"windowDurationMins":10080,"usedPercent":55,"resetsAt":1800001000},
 "secondary":{"windowDurationMins":300,"usedPercent":25,"resetsAt":1800001000}},
 "other":{"primary":{"windowDurationMins":300,"usedPercent":100,"resetsAt":1800001000}}}}
""");
Check(multiple.Metrics.Single(m => m.Window == MetricWindow.Session).Percent == 25
    && multiple.Metrics.Single(m => m.Window == MetricWindow.Weekly).Percent == 55,
    "Wrong model bucket or reversed windows");
var expired = Parse("""
{"rateLimits":{"primary":{"windowDurationMins":300,"usedPercent":90,"resetsAt":1799999999},"secondary":null}}
""");
Check(expired.Metrics[0].Percent == 0, "Expired window not reset");
var noReset = Parse("""
{"rateLimits":{"primary":{"windowDurationMins":300,"usedPercent":12,"resetsAt":null}}}
""");
Check(noReset.Metrics[0].Percent == 12 && noReset.Metrics[0].ResetAt is null, "Null reset date");
Check(Parse("{\"rateLimits\":{\"primary\":null,\"secondary\":null}}").Error is not null, "Missing limits shown as zero");

ProcessStartInfo Fake(string mode) => new(Environment.ProcessPath!, $"--fake {mode}");
var result = await CodexSource.ReadFromProcessAsync(Fake("ok"), TimeSpan.FromSeconds(5));
Check(result.Metrics.Single(m => m.Window == MetricWindow.Session).Percent == 42,
    "Protocol handshake or interleaved notifications failed");
foreach (var mode in new[] { "eof", "error", "hang" })
{
    var timer = Stopwatch.StartNew();
    Exception? failure = null;
    try { await CodexSource.ReadFromProcessAsync(Fake(mode), TimeSpan.FromMilliseconds(500)); }
    catch (Exception error) { failure = error; }
    Check(failure is not null, $"{mode} did not fail");
    if (mode == "eof") Check(failure is IOException, "EOF was not a connection error");
    if (mode == "error") Check(failure!.GetType().Name == "CodexRpcException", "RPC error was not propagated");
    if (mode == "hang") Check(failure is OperationCanceledException, "Timeout was not cancellation");
    Check(timer.Elapsed < TimeSpan.FromSeconds(5), $"{mode} did not terminate promptly");
}
Console.WriteLine("OK: windows, model selection, handshake, notifications, stderr, EOF, RPC errors and timeout.");
await ProviderTests.RunAsync();
WidgetTests.Run();
// WinForms instala un contexto de sincronización sin bomba de mensajes: las esperas siguientes no deben usarlo.
SynchronizationContext.SetSynchronizationContext(null);
LocalizationTests.Run();
SettingsTests.Run();
TextsTests.Run();
AlertsTests.Run();
ModelTests.Run();
await SourcesTests.RunAsync();
PanelTests.Run();
ConfigurationTests.Run();
AppTests.Run();

internal static class NativeProbe
{
    [DllImport("kernel32.dll")]
    internal static extern nint GetConsoleWindow();

    [DllImport("kernel32.dll")]
    internal static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    internal static extern nint GetThreadDesktop(uint threadId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetUserObjectInformationW(nint handle, int index, StringBuilder value,
        uint size, out uint required);
}
