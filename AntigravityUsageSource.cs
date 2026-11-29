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

    public static async Task<ProviderReading> ReadAsync()
    {
        // Like Claude and Codex, Gemini uses the local session, so it reads real data even in AI_USAGE_TRAY_FAKE mode.
        try
        {
            var executable = FindAgyExecutable();
            if (executable is null)
                return new([], "Instala Antigravity CLI (agy) e inicia sesión");

            // Keep agy from leaving a new log file in ~/.gemini/antigravity-cli/log on every poll.
            Directory.CreateDirectory(Path.GetDirectoryName(LogFilePath)!);
            try { File.Delete(LogFilePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }

            return await ReadFromProcessAsync(CreateStartInfo(executable, LogFilePath));
        }
        catch (OperationCanceledException) { return new([], "Antigravity tardó demasiado"); }
        catch (Win32Exception) { return new([], "No se pudo ejecutar agy"); }
        catch (UnauthorizedAccessException) { return new([], "agy inaccesible"); }
        catch (IOException) { return new([], "Se perdió la conexión con agy"); }
        catch (JsonException) { return new([], "Respuesta de Antigravity inesperada"); }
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

    internal static async Task<ProviderReading> ReadFromProcessAsync(ProcessStartInfo startInfo, TimeSpan? timeout = null)
    {
        SilentProcessJob.ConfigureHidden(startInfo);
        startInfo.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        using var cancellation = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(45));
        using var process = Process.Start(startInfo) ?? throw new IOException("agy no arrancó.");
        using var job = SilentProcessJob.Attach(process);
        process.StandardInput.Close();
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(cancellation.Token);
            var diagnostics = process.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellation.Token);
            await process.WaitForExitAsync(cancellation.Token);
            string stdout = await output;
            try { await diagnostics; } catch (IOException) { }

            if (process.ExitCode == 2)
                return new([], "agy usa una API key sin cuota de cuenta; inicia sesión con Google");
            if (string.IsNullOrWhiteSpace(stdout))
                return new([], process.ExitCode == 0 ? "Antigravity no devolvió cuotas" : "agy falló; comprueba tu sesión");
            return ParseUsage(stdout, DateTimeOffset.UtcNow);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
        }
    }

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
            return new([], "agy no reconoció /usage; actualiza con agy update");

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
            ? new([], "Antigravity no devolvió cuotas de modelos")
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
