using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace UsageTray;

internal static class AntigravityUsageSource
{
    // `agy -p "/usage" --output-format json` answers from the CLI itself: no agent turn, no quota spent,
    // no conversation left behind. It forces a fresh quota reload, so it reflects desktop-app usage too.
    internal static readonly string[] UsageArguments = ["-p", "/usage", "--output-format", "json", "--print-timeout", "30s"];

    private static readonly string LogFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI Usage Tray", "agy-usage.log");
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(45);
    private const string SessionRequiredError = "Sesión de Antigravity no iniciada";
    private const string NetworkError = "Sin conexión con Antigravity";
    private const string ProcessError = "agy terminó con un error";

    public static async Task<ProviderReading> ReadAsync()
    {
        // Like Claude and Codex, Gemini uses the local session, so it reads real data even in AI_USAGE_TRAY_FAKE mode.
        try
        {
            var executable = FindAgyExecutable();
            if (executable is null)
                return new([], "Antigravity CLI (agy) no está instalado");

            // Keep agy from leaving a new log file in ~/.gemini/antigravity-cli/log on every poll.
            Directory.CreateDirectory(Path.GetDirectoryName(LogFilePath)!);
            try { File.Delete(LogFilePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }

            return await ReadFromProcessAsync(CreateStartInfo(executable, LogFilePath), logFilePath: LogFilePath);
        }
        catch (OperationCanceledException)
        {
            return new([], "agy no respondió a tiempo");
        }
        catch (Win32Exception)
        {
            return new([], "No se pudo ejecutar agy");
        }
        catch (UnauthorizedAccessException)
        {
            return new([], "Sin permiso para ejecutar agy");
        }
        catch (IOException)
        {
            return new([], "agy cerró la conexión");
        }
        catch (JsonException)
        {
            return new([], "Respuesta de agy no reconocida");
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string executable, string logFilePath)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetTempPath()
        };
        SilentProcessJob.ConfigureHidden(startInfo);
        // Prevent agy from spawning detached background auto-updater child processes,
        // which flash visible Windows Terminal / console windows on the desktop every 15 minutes.
        startInfo.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        foreach (var argument in UsageArguments) startInfo.ArgumentList.Add(argument);
        startInfo.ArgumentList.Add("--log-file");
        startInfo.ArgumentList.Add(logFilePath);
        return startInfo;
    }

    internal static async Task<ProviderReading> ReadFromProcessAsync(ProcessStartInfo startInfo, TimeSpan? timeout = null,
        string? logFilePath = null)
    {
        SilentProcessJob.ConfigureHidden(startInfo);
        startInfo.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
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
        using var process = Process.Start(startInfo) ?? throw new Win32Exception();
        using var job = SilentProcessJob.Attach(process);
        process.StandardInput.Close();

        var outputTask = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var errorTask = process.StandardError.ReadToEndAsync(deadline.Token);
        var logTask = logOffset is null ? Task.FromResult(false)
            : WatchInteractiveAsync(logFilePath!, logOffset.Value, process, deadline.Token);

        try
        {
            await Task.WhenAll(outputTask, errorTask, logTask, process.WaitForExitAsync(deadline.Token))
                .WaitAsync(deadline.Token);
            if (await logTask) return new([], SessionRequiredError);

            string stdout = await outputTask;
            string stderr = await errorTask;
            if (process.ExitCode == 2)
                return new([], "agy usa una API key, que no informa de cuotas");
            if (string.IsNullOrWhiteSpace(stdout))
                return new([], process.ExitCode == 0
                    ? "Antigravity no devolvió cuotas"
                    : IsNetworkFailure(stderr) ? NetworkError : ProcessError);
            return ParseUsage(stdout, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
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
                        KillTree(process);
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

    private static void KillTree(Process process)
    {
        if (process.HasExited) return;
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    private static bool IsNetworkFailure(string text) =>
        text.Contains("dial tcp", StringComparison.OrdinalIgnoreCase)
        || text.Contains("no such host", StringComparison.OrdinalIgnoreCase)
        || text.Contains("connection refused", StringComparison.OrdinalIgnoreCase)
        || text.Contains("network is unreachable", StringComparison.OrdinalIgnoreCase)
        || text.Contains("i/o timeout", StringComparison.OrdinalIgnoreCase)
        || text.Contains("tls handshake", StringComparison.OrdinalIgnoreCase)
        || text.Contains("connection reset", StringComparison.OrdinalIgnoreCase);

    public static string? FindAgyExecutable()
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
        Metric("Gemini · Sesión", 8, now.AddHours(3).AddMinutes(59), showInWidget: true),
        Metric("Gemini · Semanal", 4, now.AddDays(6).AddHours(13), showInWidget: true),
        Metric("Claude y GPT · Sesión", 5, now.AddHours(4).AddMinutes(23), showInWidget: false),
        Metric("Claude y GPT · Semanal", 8, now.AddDays(6).AddHours(13), showInWidget: false)
    ], IsDemo: true);

    /// <summary>Parses the JSON printed by <c>agy -p "/usage" --output-format json</c>.</summary>
    internal static ProviderReading ParseUsage(string json, DateTimeOffset now)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("command", out var command) || command.ValueKind != JsonValueKind.Object
            || !command.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return new([], "Esta versión de agy no admite /usage");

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

        var metrics = new List<UsageMetric>();
        if (gemini5h is { } g5) metrics.Add(Metric("Gemini · Sesión", g5.UsedPercent, g5.ResetAt, showInWidget: true));
        if (geminiWeekly is { } gw) metrics.Add(Metric("Gemini · Semanal", gw.UsedPercent, gw.ResetAt, showInWidget: true));
        if (partner5h is { } p5) metrics.Add(Metric("Claude y GPT · Sesión", p5.UsedPercent, p5.ResetAt, showInWidget: false));
        if (partnerWeekly is { } pw) metrics.Add(Metric("Claude y GPT · Semanal", pw.UsedPercent, pw.ResetAt, showInWidget: false));

        return metrics.Count == 0
            ? new([], "Antigravity no devolvió cuotas")
            : new(metrics);

        static string Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    }

    private static BucketReading MostConstrained(BucketReading? current, BucketReading next) =>
        current is null || next.UsedPercent > current.UsedPercent ? next : current;

    private static UsageMetric Metric(string label, double usedPercent, DateTimeOffset? resetAt, bool showInWidget) =>
        new(label, $"{Math.Clamp(usedPercent, 0, 100):0}%", Math.Clamp(usedPercent, 0, 100), resetAt, showInWidget);

    private sealed record BucketReading(double UsedPercent, DateTimeOffset? ResetAt);
}
