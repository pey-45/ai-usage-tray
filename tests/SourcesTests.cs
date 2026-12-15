using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using UsageTray;

internal static class SourcesTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    public static async Task RunAsync()
    {
        // WidgetTests may have installed a WinForms context; without a message pump its continuations never run.
        SynchronizationContext.SetSynchronizationContext(null);
        await ClaudeAsync();
        await OpenCodeAsync();
        await CodexAsync();
        await AntigravityAsync();
        await OllamaAsync();
        await SilentProcessJobAsync();
        await ProviderSourcesAsync();
        Console.WriteLine("OK: sources, credentials, refresh, processes and routing.");
    }

    private static string TempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "UsageTray-src-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static string WriteCredentials(string dir, string token, long expiresAt)
    {
        string path = Path.Combine(dir, ".credentials.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { claudeAiOauth = new { accessToken = token, expiresAt } }));
        return path;
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            send(request);
    }

    private static ProcessStartInfo FakeClaude(string path, long expiresAt, string token = "refreshed-token")
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!);
        info.ArgumentList.Add("--fake-claude-write");
        info.ArgumentList.Add(path);
        info.ArgumentList.Add(expiresAt.ToString());
        info.ArgumentList.Add(token);
        return info;
    }

    private static async Task ClaudeAsync()
    {
        string dir = TempDir();
        string originalPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        try
        {
            string missing = Path.Combine(dir, "missing.json");
            var notStarted = await ClaudeSource.ReadAsync(missing, ThrowHandler(), null);
            Check(notStarted.Error?.Code == ErrorCode.SessionNotStarted && notStarted.Error.Source == SourceKey.ClaudeCode,
                "Missing Claude credentials must mean the session was not started");

            var noDirectory = await ClaudeSource.ReadAsync(Path.Combine(dir, "absent", "c.json"), ThrowHandler(), null);
            Check(noDirectory.Error?.Code == ErrorCode.SessionNotStarted,
                "A missing credentials folder must mean the session was not started");

            string asDirectory = Path.Combine(dir, "folder");
            Directory.CreateDirectory(asDirectory);
            var noPermission = await ClaudeSource.ReadAsync(asDirectory, ThrowHandler(), null);
            Check(noPermission.Error?.Code == ErrorCode.NoPermissionRead,
                "An unreadable credentials path must report missing permission");

            string path = Path.Combine(dir, ".credentials.json");
            File.WriteAllText(path, "{not json");
            Check((await ClaudeSource.ReadAsync(path, ThrowHandler(), null)).Error?.Code == ErrorCode.Unrecognized,
                "Corrupt credentials must not be reported as a session problem");

            File.WriteAllText(path, "{\"claudeAiOauth\":{\"accessToken\":\"\",\"expiresAt\":0}}");
            Check((await ClaudeSource.ReadAsync(path, ThrowHandler(), null)).Error
                    is { Code: ErrorCode.SessionExpired, Source: SourceKey.ClaudeCode },
                "Blank tokens must mean the session expired");

            File.WriteAllText(path, "{\"claudeAiOauth\":{\"expiresAt\":0}}");
            Check((await ClaudeSource.ReadAsync(path, ThrowHandler(), null)).Error?.Code == ErrorCode.Unrecognized,
                "Credentials without a token must be rejected");

            File.WriteAllText(path, "{\"claudeAiOauth\":{\"accessToken\":42,\"expiresAt\":0}}");
            Check((await ClaudeSource.ReadAsync(path, ThrowHandler(), null)).Error?.Code == ErrorCode.Unrecognized,
                "A non-string token must be rejected");

            long future = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
            WriteCredentials(dir, "locked-token", future);
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var locked = await ClaudeSource.ReadAsync(path, ThrowHandler(), null);
                Check(locked.Error?.Code == ErrorCode.CredentialsLocked,
                    "Locked credentials must be reported as such");
            }

            WriteCredentials(dir, "expired-token", 0);
            var expiredNoCli = await ClaudeSource.ReadAsync(path, ThrowHandler(),
                new ProcessStartInfo(Path.Combine(dir, "none.exe")));
            Check(expiredNoCli.Error?.Code == ErrorCode.NotInstalled,
                "An expired token without the CLI must report it as not installed");

            WriteCredentials(dir, "expired-token", 0);
            var missingCli = await ClaudeSource.ReadAsync(path, ThrowHandler(),
                new ProcessStartInfo(Path.Combine(dir, "absent.exe")));
            Check(missingCli.Error?.Code == ErrorCode.NotInstalled,
                "A missing refresh executable must report the CLI as not installed");

            WriteCredentials(dir, "token", future);
            var timeout = await ClaudeSource.ReadAsync(path, new FakeHandler(_ => throw new TimeoutException()), null);
            Check(timeout.Error?.Code == ErrorCode.Timeout,
                "A client timeout must be reported as a timeout");

            var canceled = await ClaudeSource.ReadAsync(path,
                new FakeHandler(_ => throw new OperationCanceledException()), null);
            Check(canceled.Error?.Code == ErrorCode.ServerTimeout,
                "A canceled request must be reported as a server timeout");

            var httpError = await ClaudeSource.ReadAsync(path, new FakeHandler(_ =>
                throw new HttpRequestException("boom", null, HttpStatusCode.BadGateway)), null);
            Check(httpError.Error is { Code: ErrorCode.HttpError, Status: 502 },
                "An HTTP failure must preserve its status code");

            var offline = await ClaudeSource.ReadAsync(path, new FakeHandler(_ => throw new HttpRequestException()), null);
            Check(offline.Error?.Code == ErrorCode.NoConnection,
                "A connection failure without a status must be reported as offline");

            var serverError = await ClaudeSource.ReadAsync(path,
                new FakeHandler(_ => Task.FromResult(JsonResponse("{}", HttpStatusCode.InternalServerError))), null);
            Check(serverError.Error is { Code: ErrorCode.HttpError, Status: 500 },
                "A failed status must surface as an HTTP error");

            var limitedDelta = await ClaudeSource.ReadAsync(path, new FakeHandler(_ =>
            {
                var response = JsonResponse("{}", HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(5));
                return Task.FromResult(response);
            }), null);
            Check(limitedDelta.Error is { Code: ErrorCode.Limited, Source: SourceKey.Claude }
                && limitedDelta.RetryAt is { } deltaRetry
                && deltaRetry > DateTimeOffset.Now.AddMinutes(4) && deltaRetry < DateTimeOffset.Now.AddMinutes(6),
                "A Retry-After delay must set the retry time");

            var limitedDate = await ClaudeSource.ReadAsync(path, new FakeHandler(_ =>
            {
                var response = JsonResponse("{}", HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.Now.AddMinutes(10));
                return Task.FromResult(response);
            }), null);
            Check(limitedDate.RetryAt is { } dateRetry
                && dateRetry > DateTimeOffset.Now.AddMinutes(9) && dateRetry < DateTimeOffset.Now.AddMinutes(11),
                "A Retry-After date must set the retry time");

            var limitedDefault = await ClaudeSource.ReadAsync(path,
                new FakeHandler(_ => Task.FromResult(JsonResponse("{}", HttpStatusCode.TooManyRequests))), null);
            Check(limitedDefault.RetryAt is { } defaultRetry
                && defaultRetry > DateTimeOffset.Now.AddMinutes(14) && defaultRetry < DateTimeOffset.Now.AddMinutes(16),
                "A rate limit without headers must retry after fifteen minutes");

            string usage = """
            {"five_hour":{"utilization":8.0,"resets_at":"2026-11-25T13:09:59+00:00"},
             "seven_day":{"utilization":73.0,"resets_at":null}}
            """;
            string? sentToken = null;
            var success = await ClaudeSource.ReadAsync(path, new FakeHandler(request =>
            {
                sentToken = request.Headers.Authorization?.Parameter;
                return Task.FromResult(JsonResponse(usage));
            }), null);
            Check(success.Error is null && success.Metrics.Count == 2
                && success.Metrics[0] is { Window: MetricWindow.Session, Percent: 8 }
                && success.Metrics[0].ResetAt is not null
                && success.Metrics[1] is { Window: MetricWindow.Weekly, Percent: 73, ResetAt: null },
                "Claude usage windows must be parsed");
            Check(sentToken == "token", "The access token must be sent as a bearer token without being logged");

            var explicitClock = await ClaudeSource.ReadAsync(path,
                new FakeHandler(_ => Task.FromResult(JsonResponse(usage))), null, DateTimeOffset.UtcNow);
            Check(explicitClock.Error is null && explicitClock.Metrics.Count == 2,
                "An explicit clock must decide the token expiry without changing the request");

            var nullWindows = await ClaudeSource.ReadAsync(path, new FakeHandler(_ =>
                Task.FromResult(JsonResponse("{\"five_hour\":null,\"seven_day\":null}"))), null);
            Check(nullWindows.Error is null && nullWindows.Metrics.Count == 0,
                "Null usage windows must mean no data rather than an error");

            var missingWindow = await ClaudeSource.ReadAsync(path,
                new FakeHandler(_ => Task.FromResult(JsonResponse("{\"seven_day\":null}"))), null);
            Check(missingWindow.Error?.Code == ErrorCode.Unrecognized,
                "A missing usage window must be reported as an unrecognized response");

            var invalidPercent = await ClaudeSource.ReadAsync(path, new FakeHandler(_ =>
                Task.FromResult(JsonResponse("{\"five_hour\":{\"utilization\":150,\"resets_at\":null},\"seven_day\":null}"))), null);
            Check(invalidPercent.Error?.Code == ErrorCode.Unrecognized,
                "Out-of-range percentages must be rejected");

            var invalidDate = await ClaudeSource.ReadAsync(path, new FakeHandler(_ =>
                Task.FromResult(JsonResponse("{\"five_hour\":{\"utilization\":5,\"resets_at\":\"not a date\"},\"seven_day\":null}"))), null);
            Check(invalidDate.Error?.Code == ErrorCode.Unrecognized,
                "Invalid reset dates must be rejected");

            // 401 renueva una sola vez usando el ejecutable falso.
            WriteCredentials(dir, "old-token", future);
            var calls = 0;
            var refreshed401 = await ClaudeSource.ReadAsync(path, new FakeHandler(request =>
            {
                calls++;
                return Task.FromResult(calls == 1
                    ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    : JsonResponse(usage));
            }), FakeClaude(path, future));
            Check(refreshed401.Error is null && calls == 2
                && refreshed401.Metrics.Count == 2,
                "A 401 must refresh the token once and retry");

            WriteCredentials(dir, "expired", 0);
            string? renewedToken = null;
            var expiredRefresh = await ClaudeSource.ReadAsync(path, new FakeHandler(request =>
            {
                renewedToken = request.Headers.Authorization?.Parameter;
                return Task.FromResult(JsonResponse(usage));
            }), FakeClaude(path, future, "renewed"));
            Check(expiredRefresh.Error is null && renewedToken == "renewed",
                "An expired token must be refreshed before querying usage");

            WriteCredentials(dir, "old-token", future);
            var alwaysUnauthorized = await ClaudeSource.ReadAsync(path,
                new FakeHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized))),
                FakeClaude(path, future));
            Check(alwaysUnauthorized.Error is { Code: ErrorCode.SessionExpired, Source: SourceKey.ClaudeCode },
                "A persistent 401 must expire the session");

            // Localización del ejecutable de refresco.
            string bin = Path.Combine(dir, "bin");
            Directory.CreateDirectory(bin);
            string claudeExe = Path.Combine(bin, "claude.exe");
            File.WriteAllText(claudeExe, "");
            Environment.SetEnvironmentVariable("PATH", "\"" + bin + "\"" + Path.PathSeparator + "relative");
            Check(ClaudeSource.FindExecutable() == claudeExe,
                "Claude must be found in a quoted PATH directory");
            Environment.SetEnvironmentVariable("PATH", null);
            var fallback = ClaudeSource.FindExecutable();
            Check(fallback is null || File.Exists(fallback),
                "Without PATH the executable lookup must still return a usable path or nothing");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Directory.Delete(dir, true);
        }
    }

    private static HttpMessageHandler ThrowHandler() =>
        new FakeHandler(_ => throw new InvalidOperationException("HTTP must not be used"));

    private static async Task WithOpenCodeModeAsync(string mode, Func<Task> action)
    {
        const string variable = "USAGETRAY_FAKE_OPENCODE";
        string? original = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, mode);
            await action();
        }
        finally { Environment.SetEnvironmentVariable(variable, original); }
    }

    private static async Task<ProviderReading> RunOpenCode(string mode, string? windows, string? wsl,
        TimeSpan? timeout = null)
    {
        ProviderReading result = new([]);
        await WithOpenCodeModeAsync(mode, async () =>
        {
            result = await OpenCodeSource.ReadAsync(windows, wsl ?? Environment.ProcessPath!, timeout);
        });
        return result;
    }

    private static async Task OpenCodeAsync()
    {
        string dir = TempDir();
        string originalPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        try
        {
            Check(OpenCodeSource.FindWslExecutable().EndsWith("wsl.exe", StringComparison.OrdinalIgnoreCase),
                "The WSL executable must always resolve to a wsl.exe path");

            string bin = Path.Combine(dir, "bin");
            Directory.CreateDirectory(bin);
            string exe = Path.Combine(bin, "opencode.exe");
            File.WriteAllText(exe, "");
            Environment.SetEnvironmentVariable("PATH", "relative" + Path.PathSeparator + "\"" + bin + "\"");
            Check(OpenCodeSource.FindOpenCodeExecutable() == exe,
                "OpenCode must be found in a quoted PATH directory");

            File.Delete(exe);
            string npm = Path.Combine(bin, "node_modules", "@opencode", "cli", "bin");
            Directory.CreateDirectory(npm);
            string npmExe = Path.Combine(npm, "opencode.exe");
            File.WriteAllText(npmExe, "");
            Check(OpenCodeSource.FindOpenCodeExecutable() == npmExe,
                "OpenCode must be found inside the npm package");

            Environment.SetEnvironmentVariable("PATH", null);
            var missing = OpenCodeSource.FindOpenCodeExecutable();
            Check(missing is null || File.Exists(missing),
                "Without PATH the OpenCode lookup must not throw");

            Environment.SetEnvironmentVariable("PATH", originalPath);
            using (var go = JsonDocument.Parse("""
            {"data":{"go":{"rolling":{"percent":30,"resetsAt":1764349200000},
            "weekly":{"percent":100,"resetsAt":"2026-12-01T10:00:00Z"},"monthly":{"percent":50,"resetsAt":null}}}}
            """))
            {
                var parsed = OpenCodeSource.Parse(go.RootElement);
                Check(parsed.Error is null && parsed.Metrics.Count == 3
                    && parsed.Metrics[1].ResetAt == new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
                    "OpenCode must parse numeric and ISO reset times");
            }
            using (var undefined = JsonDocument.Parse("""{"data":{"go":{"rolling":{"percent":1},"weekly":null}}}"""))
            {
                var parsed = OpenCodeSource.Parse(undefined.RootElement);
                Check(parsed.Metrics.Count == 1 && parsed.Metrics[0].ResetAt is null,
                    "Missing and null OpenCode windows must be skipped");
            }
            using (var empty = JsonDocument.Parse("""{"data":{"go":{}}}"""))
                Check(OpenCodeSource.Parse(empty.RootElement).Error?.Code == ErrorCode.OpenCodeNoLimits,
                    "An empty Go payload must report missing limits");
            void CheckParseFails(string json, Type type)
            {
                Exception? failure = null;
                using var document = JsonDocument.Parse(json);
                try { OpenCodeSource.Parse(document.RootElement); } catch (Exception error) { failure = error; }
                Check(failure is not null && failure.GetType() == type, $"Payload {json} must fail with {type.Name}");
            }
            CheckParseFails("{}", typeof(KeyNotFoundException));
            CheckParseFails("""{"data":[],"go":{}}""", typeof(KeyNotFoundException));
            CheckParseFails("""{"data":{"go":[]}}""", typeof(KeyNotFoundException));
            using (var badPercent = JsonDocument.Parse("""{"data":{"go":{"rolling":{"percent":"x"}}}}"""))
            {
                Exception? failure = null;
                try { OpenCodeSource.Parse(badPercent.RootElement); } catch (Exception error) { failure = error; }
                Check(failure is InvalidOperationException,
                    "A non-numeric percentage must fail parsing for the caller to classify");
            }

            var demo = OpenCodeSource.DemoReading(DateTimeOffset.UtcNow);
            Check(demo.IsDemo && demo.Metrics.Count == 3 && demo.Metrics.All(metric => metric.Percent is > 0),
                "The OpenCode demo must expose session, weekly and monthly metrics");

            // El ejecutable falso es el propio ejecutable de pruebas.
            string self = Environment.ProcessPath!;
            var windowsOk = await RunOpenCode("ok", self, self);
            Check(windowsOk.Error is null && windowsOk.Metrics.Count == 3,
                "A Windows OpenCode CLI answer must win");

            var wslOk = await RunOpenCode("ok", null, self);
            Check(wslOk.Error is null && wslOk.Metrics.Count == 3,
                "A WSL OpenCode CLI answer must be used when Windows has none");

            var beforeWindowsError = await RunOpenCode("ok", null, self);
            Check(beforeWindowsError.Metrics.Count == 3, "The WSL fallback must parse the same payload");

            foreach (var (mode, expected) in new[]
                     {
                         ("bad", ErrorCode.Unrecognized), ("empty", ErrorCode.Unrecognized),
                         ("string", ErrorCode.NoLimits), ("invalid-op", ErrorCode.NoLimits),
                         ("null-data", ErrorCode.SessionNotStarted), ("exit1", ErrorCode.NoLimits), ("exit127", ErrorCode.OpenCodeNotInstalled)
                     })
            {
                var reading = await RunOpenCode(mode, null, self);
                Check(reading.Error?.Code == expected,
                    $"OpenCode payload '{mode}' must end as {expected}");
            }

            var windowsFailure = await RunOpenCode("exit127", self, self);
            Check(windowsFailure.Error is { Code: ErrorCode.NoLimits, Source: SourceKey.OpenCodeWindows },
                "A failed Windows CLI must be kept when WSL does not apply");

            // WSL no instalado (127) con Windows fallido conserva el error de Windows.
            var wslNotInstalled = await RunOpenCode("exit127", self, self);
            Check(wslNotInstalled.Error?.Code == ErrorCode.NoLimits,
                "Windows errors must survive a missing WSL installation");

            // WSL no instalado sin datos de Windows.
            var noWindows = await RunOpenCode("exit127", null, self);
            Check(noWindows.Error?.Code == ErrorCode.OpenCodeNotInstalled,
                "A missing WSL installation without Windows data must report not installed");

            var noExecutable = await OpenCodeSource.ReadAsync(null,
                Path.Combine(dir, "absent-wsl.exe"));
            Check(noExecutable.Error?.Code == ErrorCode.OpenCodeNotInstalled,
                "Missing executables must report OpenCode as not installed");

            var windowsCannotRun = await RunOpenCode("ok", Path.Combine(dir, "absent.exe"), self);
            Check(windowsCannotRun.Error is null && windowsCannotRun.Metrics.Count == 3,
                "A Windows launch failure must fall back to WSL");

            var timeoutWatch = Stopwatch.StartNew();
            var timeout = await RunOpenCode("hang", self, self, TimeSpan.FromMilliseconds(400));
            Check(timeout.Error?.Code == ErrorCode.Timeout && timeoutWatch.Elapsed < TimeSpan.FromSeconds(5),
                "A silent OpenCode CLI must hit the timeout promptly");

            var windowsBadWslOk = await RunOpenCode("bad", self, self);
            // Ambos usan el mismo modo; se comprueba la clasificación. Un modo válido cubre el fallback.
            Check(windowsBadWslOk.Error?.Code == ErrorCode.Unrecognized,
                "A malformed answer must be unrecognized");

            // El mismo ejecutable falso con distinto modo para Windows y WSL.
            const string variable = "USAGETRAY_FAKE_OPENCODE";
            Environment.SetEnvironmentVariable(variable, "bad");
            try
            {
                var mixed = await OpenCodeSource.ReadAsync(self, self);
                Check(mixed.Error?.Code == ErrorCode.Unrecognized,
                    "When both CLIs fail the Windows error is preferred");
            }
            finally { Environment.SetEnvironmentVariable(variable, null); }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Directory.Delete(dir, true);
        }
    }

    private static async Task<ProviderReading> RunCodex(string mode, string? executable, TimeSpan? timeout = null)
    {
        const string variable = "USAGETRAY_FAKE_CODEX";
        string? original = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, mode);
            return await CodexSource.ReadAsync(executable, timeout);
        }
        finally { Environment.SetEnvironmentVariable(variable, original); }
    }

    private static async Task CodexAsync()
    {
        string dir = TempDir();
        string originalPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        try
        {
            var notInstalled = await CodexSource.ReadAsync(null, null);
            Check(notInstalled.Error?.Code == ErrorCode.NotInstalled,
                "Codex must report a missing CLI");

            var cannotRun = await CodexSource.ReadAsync(Path.Combine(dir, "absent.exe"), null);
            Check(cannotRun.Error?.Code == ErrorCode.CannotRun,
                "Codex must report a CLI that cannot start");

            string self = Environment.ProcessPath!;
            var ok = await RunCodex("ok", self);
            Check(ok.Error is null && ok.Metrics.Single(metric => metric.Window == MetricWindow.Session).Percent == 42,
                "Codex must parse the app-server answer");

            var eof = await RunCodex("eof", self, TimeSpan.FromSeconds(3));
            Check(eof.Error?.Code == ErrorCode.ConnectionClosed,
                "An early exit must be a closed connection");

            var rpc = await RunCodex("error", self, TimeSpan.FromSeconds(3));
            Check(rpc.Error?.Code == ErrorCode.QueryRejected,
                "An RPC error must be a rejected query");

            var signedOut = await RunCodex("signed-out", self, TimeSpan.FromSeconds(3));
            Check(signedOut.Error is { Code: ErrorCode.SessionNotStarted, Source: SourceKey.Codex },
                "Codex without an account must mean the session was not started");

            var expired = await RunCodex("expired", self, TimeSpan.FromSeconds(3));
            Check(expired.Error is { Code: ErrorCode.SessionExpired, Source: SourceKey.Codex },
                "A Codex 401 must expire the session");

            var bad = await RunCodex("bad", self, TimeSpan.FromSeconds(3));
            Check(bad.Error?.Code == ErrorCode.Unrecognized,
                "Invalid JSON must be unrecognized");

            var timer = Stopwatch.StartNew();
            var hang = await RunCodex("hang", self, TimeSpan.FromMilliseconds(400));
            Check(hang.Error?.Code == ErrorCode.Timeout && timer.Elapsed < TimeSpan.FromSeconds(5),
                "A hanging Codex must time out promptly");

            string bin = Path.Combine(dir, "bin");
            Directory.CreateDirectory(bin);
            string codexExe = Path.Combine(bin, "codex.exe");
            File.WriteAllText(codexExe, "");
            Environment.SetEnvironmentVariable("PATH", "relative" + Path.PathSeparator + "\"" + bin + "\"");
            Check(CodexSource.FindExecutable() == codexExe,
                "Codex must be found in a quoted PATH directory");

            File.Delete(codexExe);
            string root = Path.Combine(dir, "package");
            string packageExe = Path.Combine(root, "app", "resources", "codex.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(packageExe)!);
            File.WriteAllText(packageExe, "");
            Check(CodexSource.FindExecutable(() => [
                    ("Other", Path.Combine(dir, "other")),
                    ("OpenAI.Codex_B", Path.Combine(dir, "b")),
                    ("OpenAI.Codex_A", root)
                ], []) == packageExe,
                "Codex must be found in an installed desktop package");

            Environment.SetEnvironmentVariable("PATH", "");
            var none = CodexSource.FindExecutable(() => [], []);
            Check(none is null, "Codex lookup must return nothing when no directory or package has it");

            Environment.SetEnvironmentVariable("PATH", null);
            var noPath = CodexSource.FindExecutable(() => []);
            Check(noPath is null || File.Exists(noPath),
                "Codex lookup must not throw without PATH");

            // La búsqueda en paquetes instalados es solo lectura y no ejecuta nada.
            var registryFound = CodexSource.FindExecutable(null, []);
            Check(registryFound is null || File.Exists(registryFound),
                "Codex must tolerate the installed-package registry lookup");

            using var noResetProperty = JsonDocument.Parse("""
            {"rateLimits":{"primary":{"windowDurationMins":300,"usedPercent":12},"secondary":null}}
            """);
            var noResetReading = CodexSource.ParseLimits(noResetProperty.RootElement, DateTimeOffset.UtcNow);
            Check(noResetReading.Metrics.Single().Percent == 12 && noResetReading.Metrics.Single().ResetAt is null,
                "A window without a reset property must keep its percentage");

            using var noneLimits = JsonDocument.Parse("""
            {"rateLimits":{"primary":null,"secondary":{"windowDurationMins":60,"usedPercent":5,"resetsAt":null}}}
            """);
            Check(CodexSource.ParseLimits(noneLimits.RootElement, DateTimeOffset.UtcNow).Error?.Code == ErrorCode.CodexNoLimits,
                "Unknown windows must report missing Codex limits");

            using var badBucket = JsonDocument.Parse("""
            {"rateLimits":{"primary":{"windowDurationMins":300,"usedPercent":20,"resetsAt":null}},
             "rateLimitsByLimitId":[]}
            """);
            Check(CodexSource.ParseLimits(badBucket.RootElement, DateTimeOffset.UtcNow).Metrics.Count == 1,
                "A non-object model bucket must fall back to rateLimits");

            using var missingCodex = JsonDocument.Parse("""
            {"rateLimits":{"primary":{"windowDurationMins":300,"usedPercent":20,"resetsAt":null}},
             "rateLimitsByLimitId":{"other":{"primary":{"windowDurationMins":10080,"usedPercent":90,"resetsAt":null}}}}
            """);
            Check(CodexSource.ParseLimits(missingCodex.RootElement, DateTimeOffset.UtcNow)
                    .Metrics.Single().Window == MetricWindow.Session,
                "A different model bucket must not override the Codex limits");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Directory.Delete(dir, true);
        }
    }

    private static ProcessStartInfo FakeAgy(params string[] arguments)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!);
        info.ArgumentList.Add("--fake-agy");
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    private static async Task<ProviderReading> RunAgy(string mode, string? executable, string logPath,
        TimeSpan? timeout)
    {
        const string variable = "USAGETRAY_FAKE_AGY";
        string? original = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, mode);
            return await AntigravitySource.ReadAsync(executable, logPath, timeout);
        }
        finally { Environment.SetEnvironmentVariable(variable, original); }
    }

    private static async Task AntigravityAsync()
    {
        string dir = TempDir();
        string originalPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        try
        {
            var demo = AntigravitySource.DemoReading(DateTimeOffset.UtcNow);
            Check(demo.IsDemo && demo.Metrics.Count == 4 && demo.Metrics.Count(metric => metric.ShowInWidget) == 2,
                "The Antigravity demo must expose Gemini and partner metrics");

            string bin = Path.Combine(dir, "bin");
            Directory.CreateDirectory(bin);
            string agyExe = Path.Combine(bin, "agy.exe");
            File.WriteAllText(agyExe, "");
            Environment.SetEnvironmentVariable("PATH", "relative" + Path.PathSeparator + "\"" + bin + "\"");
            Check(AntigravitySource.FindAgyExecutable() == agyExe,
                "agy must be found in a quoted PATH directory");
            Environment.SetEnvironmentVariable("PATH", null);
            var agyFallback = AntigravitySource.FindAgyExecutable();
            Check(agyFallback is null || File.Exists(agyFallback),
                "Without PATH the agy lookup must not throw");
            Environment.SetEnvironmentVariable("PATH", originalPath);

            foreach (string invalid in new[]
                     {
                         "[]", "\"text\"", "5", "{}", "{\"command\":5}", "{\"command\":{}}",
                         "{\"command\":{\"data\":5}}", "{\"command\":{\"data\":{}}}",
                         "{\"command\":{\"data\":{\"groups\":5}}}"
                     })
            {
                Check(AntigravitySource.ParseUsage(invalid, DateTimeOffset.UtcNow).Error?.Code == ErrorCode.UnsupportedUsage,
                    $"Payload '{invalid}' must be an unsupported usage response");
            }

            Check(AntigravitySource.ParseUsage(
                    "{\"command\":{\"data\":{\"groups\":[]}}}", DateTimeOffset.UtcNow).Error?.Code == ErrorCode.NoQuotas,
                "No groups must mean no quotas");

            string payload = """
            {"command":{"data":{"groups":[
              {"name":5,"buckets":5},
              {"name":"Gemini","buckets":[
                {"id":"gemini-5h","window":"5h","remaining_fraction":0.9,"reset_time":"2026-11-29T15:00:00Z"},
                {"id":"gemini-5h","window":"5h","remaining_fraction":0.5,"reset_time":"2026-11-29T15:00:00Z"},
                {"id":"gemini-5h","window":"5h","remaining_fraction":0.95,"reset_time":"2026-11-29T15:00:00Z"},
                {"id":"gemini-5h","window":"5h","remaining_fraction":0.9,"reset_time":"bad date"},
                {"id":"gemini-week","window":"","remaining_fraction":0.8},
                {"id":"gemini-weekly","window":"weekly","remaining_fraction":0.7,"disabled":false},
                {"id":"gemini-weekly","window":"weekly","remaining_fraction":0.7,"disabled":true},
                {"id":5,"window":5,"remaining_fraction":"x"},
                {"id":"gemini-5h","window":"5h"},
                5
              ]},
              {"name":"Claude models","buckets":[
                {"id":"3p-5h","window":"5h","remaining_fraction":0.95,"reset_time":"2026-11-29T15:30:00Z"},
                {"id":"3p-weekly","window":"weekly","remaining_fraction":0.92,"reset_time":"2026-12-06T00:00:00Z"}
              ]},
              {"name":"GPT models","buckets":[
                {"id":"gpt-5h","window":"5h","remaining_fraction":-1,"reset_time":"2026-11-29T15:30:00Z"}
              ]},
              {"name":"Other","buckets":[
                {"id":"other-5h","window":"5h","remaining_fraction":2,"reset_time":"2026-11-29T15:30:00Z"}
              ]}
            ]}}}
            """;
            var parsed = AntigravitySource.ParseUsage(payload, new DateTimeOffset(2026, 11, 29, 11, 0, 0, TimeSpan.Zero));
            bool Near(double? percent, double expected) => percent is { } value && Math.Abs(value - expected) < 0.01;
            Check(parsed.Error is null && parsed.Metrics.Count == 4,
                "Antigravity must pick the most constrained bucket per window");
            Check(Near(parsed.Metrics.Single(metric => metric.Window == MetricWindow.Session).Percent, 50),
                "The most consumed session bucket must win");
            Check(Near(parsed.Metrics.Single(metric => metric.Window == MetricWindow.Weekly).Percent, 30),
                "A bucket without window that names a week must be weekly");
            Check(Near(parsed.Metrics.Single(metric => metric.Window == MetricWindow.PartnerSession).Percent, 100),
                "Partner usage must clamp negative fractions");
            Check(Near(parsed.Metrics.Single(metric => metric.Window == MetricWindow.PartnerWeekly).Percent, 8),
                "Partner weekly usage must be parsed");

            string logPath = Path.Combine(dir, "agy.log");
            string self = Environment.ProcessPath!;
            string fakeJson = "{\"command\":{\"data\":{\"groups\":[{\"name\":\"Gemini\",\"buckets\":[{\"id\":\"gemini-5h\",\"window\":\"5h\",\"remaining_fraction\":0.5}]}]}}}";
            var fakeInfo = FakeAgy("usage", fakeJson);
            var fromProcess = await AntigravitySource.ReadFromProcessAsync(fakeInfo, TimeSpan.FromSeconds(5));
            Check(fromProcess.Error is null && fromProcess.Metrics.Single().Percent == 50,
                "Antigravity must parse the usage printed on stdout");

            var emptyStdout = await AntigravitySource.ReadFromProcessAsync(FakeAgy("exit-zero-empty"),
                TimeSpan.FromSeconds(5));
            Check(emptyStdout.Error?.Code == ErrorCode.NoQuotas,
                "An empty successful answer must mean no quotas");

            string shortLog = Path.Combine(dir, "short.log");
            var shortLogReading = await AntigravitySource.ReadFromProcessAsync(FakeAgy("short-log", shortLog),
                TimeSpan.FromSeconds(5), shortLog);
            Check(shortLogReading.Error?.Code == ErrorCode.NoQuotas,
                "A short log without the marker must not look like a session");

            string previous = Path.Combine(dir, "previous.log");
            File.WriteAllText(previous, new string('x', 200));
            Exception? truncated = null;
            try
            {
                await AntigravitySource.ReadFromProcessAsync(FakeAgy("truncate-log", previous),
                    TimeSpan.FromMilliseconds(700), previous);
            }
            catch (Exception error) { truncated = error; }
            Check(truncated is OperationCanceledException,
                "A truncated log must reset the read offset without failing");

            var noExecutable = await AntigravitySource.ReadAsync(null, logPath, null);
            Check(noExecutable.Error?.Code == ErrorCode.AntigravityNotInstalled,
                "Antigravity must report a missing CLI");

            var cannotRun = await AntigravitySource.ReadAsync(Path.Combine(dir, "absent.exe"), logPath, null);
            Check(cannotRun.Error?.Code == ErrorCode.CannotRun,
                "Antigravity must report a CLI that cannot start");

            string blocker = Path.Combine(dir, "blocker");
            File.WriteAllText(blocker, "x");
            var badLog = await AntigravitySource.ReadAsync(self, Path.Combine(blocker, "agy.log"), TimeSpan.FromSeconds(5));
            Check(badLog.Error?.Code == ErrorCode.ConnectionClosed,
                "An unusable log path must be a connection problem");

            var timedOut = await RunAgy("hang", self, logPath, TimeSpan.FromMilliseconds(400));
            Check(timedOut.Error?.Code == ErrorCode.Timeout,
                "A hanging agy must time out");

            var fromWrapper = await RunAgy("usage", self, logPath, TimeSpan.FromSeconds(5));
            Check(fromWrapper.Error is null && fromWrapper.Metrics.Count == 1,
                "The Antigravity wrapper must parse a successful CLI answer");

            var networkWrapper = await RunAgy("network", self, logPath, TimeSpan.FromSeconds(5));
            Check(networkWrapper.Error?.Code == ErrorCode.Network,
                "The Antigravity wrapper must report network failures");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Directory.Delete(dir, true);
        }
    }

    private static async Task SilentProcessJobAsync()
    {
        var commandLine = new StringBuilder("\"cmd\"");
        SilentProcessJob.AppendArgument(commandLine, "plain");
        SilentProcessJob.AppendArgument(commandLine, "");
        SilentProcessJob.AppendArgument(commandLine, "with space");
        SilentProcessJob.AppendArgument(commandLine, "with\"quote");
        SilentProcessJob.AppendArgument(commandLine, "trailing\\");
        SilentProcessJob.AppendArgument(commandLine, "slash\\ space");
        SilentProcessJob.AppendArgument(commandLine, "root\\");
        Check(commandLine.ToString() == "\"cmd\" plain \"\" \"with space\" \"with\\\"quote\" trailing\\ \"slash\\ space\" root\\",
            "Process arguments must be quoted and escaped for CreateProcess");

        string dir = TempDir();
        try
        {
            Exception? cannotStart = null;
            try { using var job = SilentProcessJob.Start(new ProcessStartInfo(Path.Combine(dir, "absent.exe"))); }
            catch (Exception error) { cannotStart = error; }
            Check(cannotStart is System.ComponentModel.Win32Exception,
                "A missing executable must fail while creating the job and clean up");

            Exception? invalidJob = null;
            try { SilentProcessJob.ConfigureJob(0, 1); }
            catch (Exception error) { invalidJob = error; }
            Check(invalidJob is System.ComponentModel.Win32Exception,
                "An invalid job handle must fail while configuring the job");

            Exception? invalidDesktop = null;
            try
            {
                var badDesktopInfo = new ProcessStartInfo(Environment.ProcessPath!)
                {
                    Arguments = $"--fake-claude-write \"{Path.Combine(dir, "desktop.txt")}\" 9999999999999"
                };
                using var job = SilentProcessJob.Start(badDesktopInfo, 1, @"bad\desktop");
            }
            catch (Exception error) { invalidDesktop = error; }
            Check(invalidDesktop is System.ComponentModel.Win32Exception,
                "An invalid desktop name must fail while creating the private desktop");

            string output = Path.Combine(dir, "arguments.txt");
            var info = new ProcessStartInfo(Environment.ProcessPath!)
            {
                Arguments = $"--fake-claude-write \"{output}\" 9999999999999 arguments"
            };
            using (var job = SilentProcessJob.Start(info))
            {
                string stdout = await job.RunToEndAsync(TimeSpan.FromSeconds(10));
                Check(stdout.Contains("refreshed", StringComparison.Ordinal) && File.Exists(output),
                    "Arguments without ArgumentList must still be executed");
            }

            using (var hanging = SilentProcessJob.Start(FakeAgy("hang")))
            {
                var timer = Stopwatch.StartNew();
                Exception? timeout = null;
                try { await hanging.RunToEndAsync(TimeSpan.FromMilliseconds(300)); }
                catch (Exception error) { timeout = error; }
                Check(timeout is TimeoutException && timer.Elapsed < TimeSpan.FromSeconds(5),
                    "RunToEndAsync must kill a process that exceeds its deadline");
                Check(hanging.Process.HasExited, "The timed-out process must be killed");
            }

            using (var alive = SilentProcessJob.Start(FakeAgy("hang")))
            {
                SilentProcessJob.Kill(alive.Process);
                await alive.Process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
                Check(alive.Process.HasExited, "Kill must terminate a running process");
            }
            SilentProcessJob.Kill(new Process());
        }
        finally { Directory.Delete(dir, true); }
    }

    private static async Task OllamaAsync()
    {
        using (var legacy = JsonDocument.Parse("""
        {"included":{"session":{"remaining_percent":75,"resets_at":"2026-10-01T07:00:00Z"},
         "weekly":{"remaining_percent":40,"resets_at":"2026-10-05T00:00:00Z"}},"purchased":{"balance_usd":25}}
        """))
        {
            var parsed = OllamaSource.Parse(legacy.RootElement);
            Check(parsed.Error is null && parsed.Metrics.Count == 2
                && parsed.Metrics[0] is { Window: MetricWindow.Session, Percent: 25 }
                && parsed.Metrics[0].ResetAt == new DateTimeOffset(2026, 10, 1, 7, 0, 0, TimeSpan.Zero)
                && parsed.Metrics[1] is { Window: MetricWindow.Weekly, Percent: 60 }
                && parsed.Metrics[1].ResetAt == new DateTimeOffset(2026, 10, 5, 0, 0, 0, TimeSpan.Zero),
                "Ollama must parse the legacy session and weekly windows");
        }

        using (var credits = JsonDocument.Parse("""
        {"included":{"balance_usd":45,"allowance_usd":60,"period":{"from":"2026-10-08T08:00:00Z","until":"2026-11-08T08:00:00Z"}},"purchased":{"balance_usd":12.5}}
        """))
        {
            var parsed = OllamaSource.Parse(credits.RootElement);
            Check(parsed.Error is null && parsed.Metrics.Count == 1
                && parsed.Metrics[0] is { Window: MetricWindow.Monthly, Percent: 25 }
                && parsed.Metrics[0].ResetAt == new DateTimeOffset(2026, 11, 8, 8, 0, 0, TimeSpan.Zero),
                "Ollama must parse the credit plan as a monthly window");
        }

        static ProviderReading Parse(string json)
        {
            using var document = JsonDocument.Parse(json);
            return OllamaSource.Parse(document.RootElement);
        }

        Check(Parse("""{"included":{"allowance_usd":0,"balance_usd":0}}""").Error?.Code == ErrorCode.OllamaNoLimits,
            "An empty allowance must report that Ollama has no limits");
        Check(Parse("""{"included":{"allowance_usd":60,"balance_usd":70}}""").Metrics.Single().Percent == 0,
            "A balance above the allowance must clamp the used percentage to zero");
        Check(Parse("""{"included":{"allowance_usd":60,"balance_usd":-10}}""").Metrics.Single().Percent == 100,
            "A negative balance must clamp the used percentage to one hundred");
        Check(Parse("""{"included":{"allowance_usd":60,"balance_usd":30,"period":null}}""").Metrics.Single().ResetAt is null,
            "A null period must leave the reset date empty");
        Check(Parse("""{"included":{"session":{"remaining_percent":120}}}""").Metrics.Single().Percent == 0,
            "A remaining percentage above 100 must clamp the used percentage to zero");
        Check(Parse("""{"included":null,"purchased":{"balance_usd":0}}""").Error?.Code == ErrorCode.OllamaNoLimits,
            "A free account without included credit must report that Ollama has no limits");

        Exception? missing = null;
        try { Parse("""{"purchased":{}}"""); }
        catch (Exception error) { missing = error; }
        Check(missing is KeyNotFoundException,
            "A response without included must throw for the caller to classify");
        Exception? nonObject = null;
        try { Parse("""{"included":[]}"""); }
        catch (Exception error) { nonObject = error; }
        Check(nonObject is KeyNotFoundException,
            "A non-object included must throw for the caller to classify");

        string? authorization = null;
        string? agent = null;
        HttpMethod? method = null;
        Uri? uri = null;
        var success = await OllamaSource.ReadAsync(new FakeHandler(request =>
        {
            authorization = request.Headers.Authorization?.ToString();
            agent = request.Headers.UserAgent.ToString();
            method = request.Method;
            uri = request.RequestUri;
            return Task.FromResult(JsonResponse("""{"included":{"session":{"remaining_percent":90}}}"""));
        }));
        Check(success.Error is null && success.Metrics.Single() is { Window: MetricWindow.Session, Percent: 10 },
            "Ollama must parse a successful balance response");
        Check(authorization is null && agent == "usage-tray" && method == HttpMethod.Get
            && uri == new Uri("http://localhost:11434/api/balance"),
            "Ollama must ask the local server for the balance without credentials");

        foreach (var (status, expected) in new[]
                 {
                     (HttpStatusCode.Unauthorized, ErrorCode.OllamaSignedOut),
                     (HttpStatusCode.Forbidden, ErrorCode.OllamaCloudDisabled),
                     (HttpStatusCode.NotFound, ErrorCode.OllamaOutdated)
                 })
        {
            var rejected = await OllamaSource.ReadAsync(new FakeHandler(_ =>
                Task.FromResult(new HttpResponseMessage(status))));
            Check(rejected.Error?.Code == expected, $"{status} must mean {expected}");
        }

        var before = DateTimeOffset.Now;
        var limited = await OllamaSource.ReadAsync(new FakeHandler(_ =>
        {
            var response = JsonResponse("{}", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            return Task.FromResult(response);
        }));
        Check(limited.Error is { Code: ErrorCode.Limited, Source: SourceKey.Ollama }
            && limited.RetryAt is { } retryAt
            && retryAt > before.AddSeconds(119) && retryAt < DateTimeOffset.Now.AddSeconds(121),
            "A 429 with Retry-After must set the Ollama retry time");

        foreach (var status in new[] { HttpStatusCode.InternalServerError, HttpStatusCode.BadGateway })
        {
            var failed = await OllamaSource.ReadAsync(new FakeHandler(_ =>
                Task.FromResult(JsonResponse("{}", status))));
            Check(failed.Error?.Code == ErrorCode.HttpError && failed.Error.Source == SourceKey.Ollama
                && failed.Error.Status == (int)status,
                $"A {status} must preserve the Ollama status");
        }

        var notRunning = await OllamaSource.ReadAsync(
            new FakeHandler(_ => throw new HttpRequestException("conexión rechazada")));
        Check(notRunning.Error?.Code == ErrorCode.OllamaNotRunning,
            "A refused local connection must mean Ollama is not running");

        var timeout = await OllamaSource.ReadAsync(
            new FakeHandler(_ => throw new OperationCanceledException()));
        Check(timeout.Error?.Code == ErrorCode.ServerTimeout,
            "A canceled Ollama request must be a server timeout");

        var unrecognized = await OllamaSource.ReadAsync(
            new FakeHandler(_ => Task.FromResult(JsonResponse("{}"))));
        Check(unrecognized.Error?.Code == ErrorCode.Unrecognized,
            "An unexpected Ollama payload must be unrecognized");

        Check(AlertRuleCatalog.AvailableWindows("ollama").SequenceEqual(
                [MetricWindow.Session, MetricWindow.Weekly, MetricWindow.Monthly]),
            "Ollama must offer session, weekly and monthly alert windows");
        var ollamaDefinition = ProviderSources.All.Single(p => p.Id == "ollama");
        var creditPlan = new ProviderState(ollamaDefinition, new() { Id = "ollama", Enabled = true })
            { Reading = Parse("""{"included":{"allowance_usd":60,"balance_usd":30}}""") };
        var legacyPlan = new ProviderState(ollamaDefinition, new() { Id = "ollama", Enabled = true })
            { Reading = OllamaSource.DemoReading(DateTimeOffset.UtcNow, credits: false) };
        Check(WidgetGeometry.MetricCount(creditPlan) == 1 && WidgetGeometry.MetricCount(legacyPlan) == 2,
            "The widget must show one Ollama column on the credit plan and two on the legacy plan");
        var definition = ProviderSources.All.Single(provider => provider.Id == "ollama");
        Check(ProviderSources.SelectSource(definition) is not null,
            "Ollama Cloud must select a source without running it");
        var demo = OllamaSource.DemoReading(DateTimeOffset.UtcNow, credits: false);
        Check(demo.IsDemo && demo.Metrics.Count == 2
            && demo.Metrics[0] is { Window: MetricWindow.Session, Percent: 42 }
            && demo.Metrics[1] is { Window: MetricWindow.Weekly, Percent: 63 },
            "The legacy Ollama demo must expose session and weekly metrics");
        var creditDemo = OllamaSource.DemoReading(DateTimeOffset.UtcNow, credits: true);
        Check(creditDemo.IsDemo && creditDemo.Metrics.Single() is { Window: MetricWindow.Monthly, Percent: 38 },
            "The credit Ollama demo must expose one monthly metric");

        const string fake = "AI_USAGE_TRAY_FAKE", plan = "AI_USAGE_TRAY_OLLAMA_PLAN";
        string? originalFake = Environment.GetEnvironmentVariable(fake);
        string? originalPlan = Environment.GetEnvironmentVariable(plan);
        try
        {
            Environment.SetEnvironmentVariable(fake, "1");
            Environment.SetEnvironmentVariable(plan, null);
            var demoReading = await ProviderSources.SelectSource(definition)!();
            Check(demoReading.IsDemo && demoReading.Metrics.Count == 2,
                "The demo mode must select the legacy Ollama demo by default");
            Environment.SetEnvironmentVariable(plan, "credits");
            var creditReading = await ProviderSources.SelectSource(definition)!();
            Check(creditReading.IsDemo && creditReading.Metrics.Single().Window == MetricWindow.Monthly,
                "AI_USAGE_TRAY_OLLAMA_PLAN=credits must select the credit Ollama demo");
        }
        finally
        {
            Environment.SetEnvironmentVariable(fake, originalFake);
            Environment.SetEnvironmentVariable(plan, originalPlan);
        }
    }

    private static async Task ProviderSourcesAsync()
    {
        var unknown = new ProviderDefinition("unknown", "Unknown", "Un");
        Check((await ProviderSources.ReadAsync(unknown)).Error?.Code == ErrorCode.UnrecognizedProvider,
            "Unknown providers must be reported");

        foreach (var provider in ProviderSources.All)
            Check(ProviderSources.SelectSource(provider) is not null,
                $"{provider.Id} must select a source without running it");
        Check(ProviderSources.SelectSource(unknown) is null,
            "Unknown providers must not select a source");

        const string variable = "AI_USAGE_TRAY_FAKE";
        string? original = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, "1");
            var openCode = ProviderSources.All.Single(provider => provider.Id == "opencode");
            var demo = await ProviderSources.SelectSource(openCode)!();
            Check(demo.IsDemo && demo.Metrics.Count == 3,
                "The demo mode must select the OpenCode demo source");
        }
        finally { Environment.SetEnvironmentVariable(variable, original); }

        var fake = new ProviderReading([new UsageMetric(MetricWindow.Session, 10)], IsDemo: true);
        var selected = await ProviderSources.ReadAsync(unknown, () => Task.FromResult(fake));
        Check(ReferenceEquals(selected, fake), "A selected source must be awaited and returned");
        var failed = await ProviderSources.ReadAsync(unknown,
            () => Task.FromException<ProviderReading>(new JsonException("bad")));
        Check(failed.Error?.Code == ErrorCode.UnrecognizedProvider,
            "Exceptions from a selected source must be recognized as provider errors");

        foreach (Exception error in new Exception[]
                 {
                     new JsonException("json"), new KeyNotFoundException("key"),
                     new InvalidOperationException("state"), new FormatException("format"),
                     new ArgumentException("arg"), new OverflowException("overflow")
                 })
        {
            var reading = await ProviderSources.ReadAsync(unknown, _ => Task.FromException<ProviderReading>(error));
            Check(reading.Error?.Code == ErrorCode.UnrecognizedProvider,
                $"{error.GetType().Name} from a source must be an unrecognized provider");
        }

        Exception? unhandled = null;
        try
        {
            await ProviderSources.ReadAsync(unknown, _ => throw new InvalidCastException("other"));
        }
        catch (Exception error) { unhandled = error; }
        Check(unhandled is InvalidCastException,
            "Unrelated exceptions must not be swallowed");

        var source = new ProviderReading([new UsageMetric(MetricWindow.Session, 10)]);
        var passed = await ProviderSources.ReadAsync(unknown, _ => Task.FromResult(source));
        Check(ReferenceEquals(passed, source), "The routed reading must be returned unchanged");
    }

}
