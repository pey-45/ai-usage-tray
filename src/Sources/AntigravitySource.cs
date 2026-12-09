using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace UsageTray;

internal static class AntigravitySource
{
    // `agy -p "/usage" --output-format json` answers from the CLI itself: no agent turn, no quota spent,
    // no conversation left behind. It forces a fresh quota reload, so it reflects desktop-app usage too.
    internal static readonly string[] UsageArguments = ["-p", "/usage", "--output-format", "json", "--print-timeout", "30s"];

    private static readonly string LogFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI Usage Tray", "agy-usage.log");
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(45);

    public static Task<ProviderReading> ReadAsync() => ReadAsync(FindAgyExecutable(), LogFilePath, null);

    internal static async Task<ProviderReading> ReadAsync(string? executable, string logFilePath, TimeSpan? timeout)
    {
        // Like Claude and Codex, Gemini uses the local session, so it reads real data even in AI_USAGE_TRAY_FAKE mode.
        try
        {
            if (executable is null)
                return new([], new(ErrorCode.AntigravityNotInstalled));

            // Keep agy from leaving a new log file in ~/.gemini/antigravity-cli/log on every poll.
            Directory.CreateDirectory(Path.GetDirectoryName(logFilePath)!);
            try { File.Delete(logFilePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }

            return await ReadFromProcessAsync(CreateStartInfo(executable, logFilePath), timeout, logFilePath);
        }
        catch (OperationCanceledException)
        {
            return new([], new(ErrorCode.Timeout, SourceKey.Agy));
        }
        catch (Win32Exception)
        {
            return new([], new(ErrorCode.CannotRun, SourceKey.Agy));
        }
        catch (UnauthorizedAccessException)
        {
            return new([], new(ErrorCode.NoPermission, SourceKey.Agy));
        }
        catch (IOException)
        {
            return new([], new(ErrorCode.ConnectionClosed, SourceKey.Agy));
        }
        catch (JsonException)
        {
            return new([], new(ErrorCode.Unrecognized, SourceKey.Agy));
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string executable, string logFilePath)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = SilentProcessJob.WorkingDirectory()
        };
        foreach (var argument in UsageArguments) startInfo.ArgumentList.Add(argument);
        startInfo.ArgumentList.Add("--log-file");
        startInfo.ArgumentList.Add(logFilePath);
        return startInfo;
    }

    internal static async Task<ProviderReading> ReadFromProcessAsync(ProcessStartInfo startInfo, TimeSpan? timeout = null,
        string? logFilePath = null)
    {
        // Avoid starting the updater even though the job would block its child process.
        startInfo.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        startInfo.StandardErrorEncoding = Encoding.UTF8;

        // Only inspect bytes appended after this call; an old log must never look like a pending login.
        long? logOffset = null;
        if (logFilePath is not null)
        {
            try { logOffset = File.Exists(logFilePath) ? new FileInfo(logFilePath).Length : 0; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        using var deadline = new CancellationTokenSource(timeout ?? DefaultTimeout);
        using var job = SilentProcessJob.Start(startInfo);
        var process = job.Process;
        job.StandardInput.Close();

        var outputTask = job.StandardOutput.ReadToEndAsync(deadline.Token);
        var errorTask = job.StandardError.ReadToEndAsync(deadline.Token);
        var logTask = logOffset is null ? Task.FromResult(false)
            : WatchInteractiveAsync(logFilePath!, logOffset.Value, process, deadline.Token);

        try
        {
            await Task.WhenAll(outputTask, errorTask, logTask, process.WaitForExitAsync(deadline.Token))
                .WaitAsync(deadline.Token);
            if (await logTask) return new([], new(ErrorCode.SessionNotStarted, SourceKey.Antigravity));

            string stdout = await outputTask;
            string stderr = await errorTask;
            if (process.ExitCode == 2)
                return new([], new(ErrorCode.ApiKeyMode));
            if (string.IsNullOrWhiteSpace(stdout))
                return new([], process.ExitCode == 0
                    ? new(ErrorCode.NoQuotas, SourceKey.Antigravity)
                    : IsNetworkFailure(stderr) ? new(ErrorCode.Network) : new(ErrorCode.ProcessError));
            return ParseUsage(stdout, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException)
        {
            SilentProcessJob.Kill(process);
            throw;
        }
    }

    // Only the current invocation's log is a confirmed source for the interactive login phase. The exact
    // marker keeps "non-interactive OAuth" and refreshed/failed authentication from looking like a session.
    private static async Task<bool> WatchInteractiveAsync(string path, long offset, Process process, CancellationToken token)
    {
        const string marker = "triggering interactive OAuth";
        var buffer = new byte[4096];
        string tail = "";
        while (true)
        {
            bool exited = process.HasExited;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length < offset)
                {
                    offset = 0;
                    tail = "";
                }
                long length = stream.Length;
                if (length > offset) stream.Seek(offset, SeekOrigin.Begin);
                while (offset < length)
                {
                    int read = await stream.ReadAsync(buffer, token);
                    if (read <= 0) break;
                    string text = tail + Encoding.UTF8.GetString(buffer, 0, read);
                    if (text.Contains(marker, StringComparison.OrdinalIgnoreCase))
                    {
                        SilentProcessJob.Kill(process);
                        return true;
                    }
                    // Keep a small overlap so the marker can be split between two reads of this same file.
                    tail = text.Length > 64 ? text[^64..] : text;
                    offset += read;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            if (exited) return false;
            await Task.Delay(150, token);
        }
    }

    private static bool IsNetworkFailure(string text) =>
        text.Contains("dial tcp", StringComparison.OrdinalIgnoreCase)
        || text.Contains("no such host", StringComparison.OrdinalIgnoreCase)
        || text.Contains("connection refused", StringComparison.OrdinalIgnoreCase)
        || text.Contains("network is unreachable", StringComparison.OrdinalIgnoreCase)
        || text.Contains("i/o timeout", StringComparison.OrdinalIgnoreCase)
        || text.Contains("tls handshake", StringComparison.OrdinalIgnoreCase)
        || text.Contains("connection reset", StringComparison.OrdinalIgnoreCase);

    internal static string? FindAgyExecutable()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir.Trim('"'), "agy.exe"))
            .Concat([
                Path.Combine(local, "agy", "bin", "agy.exe"),
                Path.Combine(profile, ".local", "bin", "agy.exe")
            ]);
        return candidates.FirstOrDefault(File.Exists);
    }

    internal static ProviderReading DemoReading(DateTimeOffset now) => new([
        new UsageMetric(MetricWindow.Session, 8, now.AddHours(3).AddMinutes(59), true, "gemini-session"),
        new UsageMetric(MetricWindow.Weekly, 4, now.AddDays(6).AddHours(13), true, "gemini-weekly"),
        new UsageMetric(MetricWindow.PartnerSession, 5, now.AddHours(4).AddMinutes(23), false, MetricWindow.PartnerSession),
        new UsageMetric(MetricWindow.PartnerWeekly, 8, now.AddDays(6).AddHours(13), false, MetricWindow.PartnerWeekly)
    ], IsDemo: true);

    /// <summary>Parses the JSON printed by <c>agy -p "/usage" --output-format json</c>.</summary>
    internal static ProviderReading ParseUsage(string json, DateTimeOffset now)
    {
        using var document = JsonDocument.Parse(json);
        if (!TryReadGroups(document.RootElement, out var groups))
            return new([], new(ErrorCode.UnsupportedUsage));

        var metrics = ToMetrics(ReadBuckets(groups, now));
        return metrics.Count == 0
            ? new([], new(ErrorCode.NoQuotas, SourceKey.Antigravity))
            : new(metrics);
    }

    private static bool TryReadGroups(JsonElement root, out JsonElement groups)
    {
        groups = default;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("command", out var command) || command.ValueKind != JsonValueKind.Object
            || !command.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("groups", out groups) || groups.ValueKind != JsonValueKind.Array)
            return false;
        return true;
    }

    // Lee los cubos de cada grupo y se queda, por ventana, con el más consumido.
    private static UsageBuckets ReadBuckets(JsonElement groups, DateTimeOffset now)
    {
        BucketReading? gemini5h = null, geminiWeekly = null, partner5h = null, partnerWeekly = null;
        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object
                || !group.TryGetProperty("buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array)
                continue;
            string groupName = group.TryGetProperty("name", out var gn) && gn.ValueKind == JsonValueKind.String
                ? gn.GetString()!.ToLowerInvariant() : "";

            foreach (var bucket in buckets.EnumerateArray())
            {
                if (bucket.ValueKind != JsonValueKind.Object
                    || !bucket.TryGetProperty("remaining_fraction", out var fraction) || fraction.ValueKind != JsonValueKind.Number)
                    continue;
                if (bucket.TryGetProperty("disabled", out var disabled) && disabled.ValueKind == JsonValueKind.True)
                    continue;

                string id = Text(bucket, "id").ToLowerInvariant();
                string window = Text(bucket, "window").ToLowerInvariant();
                DateTimeOffset? resetAt = DateTimeOffset.TryParse(Text(bucket, "reset_time"), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var parsedReset) ? parsedReset : null;

                double used = resetAt is { } r && r <= now ? 0 : Math.Clamp((1.0 - fraction.GetDouble()) * 100.0, 0, 100);
                var candidate = new BucketReading(used, resetAt);

                bool isPartner = id.StartsWith("3p", StringComparison.Ordinal)
                    || groupName.Contains("claude") || groupName.Contains("gpt");
                bool isWeekly = window.Contains("week") || (window.Length == 0 && id.Contains("week"));

                if (isPartner)
                {
                    if (isWeekly) partnerWeekly = MostConstrained(partnerWeekly, candidate);
                    else partner5h = MostConstrained(partner5h, candidate);
                }
                else
                {
                    if (isWeekly) geminiWeekly = MostConstrained(geminiWeekly, candidate);
                    else gemini5h = MostConstrained(gemini5h, candidate);
                }
            }
        }

        return new(gemini5h, geminiWeekly, partner5h, partnerWeekly);
    }

    // Convierte en métricas los cubos elegidos para cada ventana.
    private static List<UsageMetric> ToMetrics(UsageBuckets buckets)
    {
        var metrics = new List<UsageMetric>();
        if (buckets.Gemini5h is { } g5)
            metrics.Add(new UsageMetric(MetricWindow.Session, g5.UsedPercent, g5.ResetAt, true, "gemini-session"));
        if (buckets.GeminiWeekly is { } gw)
            metrics.Add(new UsageMetric(MetricWindow.Weekly, gw.UsedPercent, gw.ResetAt, true, "gemini-weekly"));
        if (buckets.Partner5h is { } p5)
            metrics.Add(new UsageMetric(MetricWindow.PartnerSession, p5.UsedPercent, p5.ResetAt, false, MetricWindow.PartnerSession));
        if (buckets.PartnerWeekly is { } pw)
            metrics.Add(new UsageMetric(MetricWindow.PartnerWeekly, pw.UsedPercent, pw.ResetAt, false, MetricWindow.PartnerWeekly));
        return metrics;
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static BucketReading MostConstrained(BucketReading? current, BucketReading next) =>
        current is null || next.UsedPercent > current.UsedPercent ? next : current;

    private sealed record UsageBuckets(BucketReading? Gemini5h, BucketReading? GeminiWeekly,
        BucketReading? Partner5h, BucketReading? PartnerWeekly);

    private sealed record BucketReading(double UsedPercent, DateTimeOffset? ResetAt);
}
