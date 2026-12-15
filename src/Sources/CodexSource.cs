using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace UsageTray;

internal static class CodexSource
{
    private static readonly string[] ServerArguments = ["-c", "check_for_update_on_startup=false", "app-server"];

    public static Task<ProviderReading> ReadAsync() => ReadAsyncCore(FindExecutable, null);

    internal static Task<ProviderReading> ReadAsync(string? executable, TimeSpan? timeout) =>
        ReadAsyncCore(() => executable, timeout);

    private static async Task<ProviderReading> ReadAsyncCore(Func<string?> findExecutable, TimeSpan? timeout)
    {
        try
        {
            var executable = findExecutable();
            if (executable is null)
                return new([], new(ErrorCode.NotInstalled, SourceKey.Codex));

            return await ReadFromProcessAsync(CreateStartInfo(executable), timeout);
        }
        catch (OperationCanceledException)
        {
            return new([], new(ErrorCode.Timeout, SourceKey.Codex));
        }
        catch (Win32Exception)
        {
            return new([], new(ErrorCode.CannotRun, SourceKey.Codex));
        }
        catch (UnauthorizedAccessException)
        {
            return new([], new(ErrorCode.NoPermission, SourceKey.Codex));
        }
        catch (IOException)
        {
            return new([], new(ErrorCode.ConnectionClosed, SourceKey.Codex));
        }
        catch (CodexRpcException error)
        {
            return new([], new(RpcErrorCode(error.Message), SourceKey.Codex));
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException
                                      or KeyNotFoundException or ArgumentException or OverflowException)
        {
            return new([], new(ErrorCode.Unrecognized, SourceKey.Codex));
        }
    }

    // Codex no da un código propio para los problemas de sesión: solo se distinguen por el texto.
    private static string RpcErrorCode(string message) =>
        message.Contains("authentication required", StringComparison.OrdinalIgnoreCase) ? ErrorCode.SessionNotStarted
        : message.Contains("401 Unauthorized", StringComparison.OrdinalIgnoreCase) ? ErrorCode.SessionExpired
        : ErrorCode.QueryRejected;

    internal static ProcessStartInfo CreateStartInfo(string executable)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = SilentProcessJob.WorkingDirectory()
        };
        foreach (var argument in ServerArguments) startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    internal static async Task<ProviderReading> ReadFromProcessAsync(ProcessStartInfo startInfo,
        TimeSpan? timeout = null)
    {
        startInfo.StandardInputEncoding = new UTF8Encoding(false);
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        using var cancellation = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(20));
        var token = cancellation.Token;
        using var job = SilentProcessJob.Start(startInfo);
        var process = job.Process;
        // Drain diagnostics without retaining credentials or allowing a full stderr pipe to block RPC.
        var diagnostics = job.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        try
        {
            await SendAsync(new { id = 1, method = "initialize", @params = new {
                clientInfo = new { name = "ai_usage_tray", title = "AI Usage Tray", version = "1.0.0" }
            } });
            await ReadResponseAsync(1);
            await SendAsync(new { method = "initialized", @params = new { } });
            await SendAsync(new { id = 2, method = "account/rateLimits/read", @params = new { } });
            var result = await ReadResponseAsync(2);
            return ParseLimits(result, DateTimeOffset.UtcNow);
        }
        finally
        {
            job.StandardInput.Close();
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await process.WaitForExitAsync(shutdown.Token); }
            catch (OperationCanceledException)
            {
                SilentProcessJob.Kill(process);
            }
            await cancellation.CancelAsync();
            try { await diagnostics; }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        }

        async Task SendAsync<T>(T message)
        {
            await job.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), token);
            await job.StandardInput.FlushAsync(token);
        }

        async Task<JsonElement> ReadResponseAsync(int id)
        {
            while (await job.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(token) is { } line)
            {
                using var document = JsonDocument.Parse(line);
                var message = document.RootElement;
                if (!message.TryGetProperty("id", out var responseId)
                    || responseId.ValueKind != JsonValueKind.Number || responseId.GetInt32() != id)
                    continue;
                if (message.TryGetProperty("error", out var error))
                    throw new CodexRpcException(error.GetRawText());
                return message.GetProperty("result").Clone();
            }
            throw new IOException("Codex cerró la conexión.");
        }
    }

    internal static ProviderReading ParseLimits(JsonElement result, DateTimeOffset now)
    {
        JsonElement limits;
        if (result.TryGetProperty("rateLimitsByLimitId", out var buckets)
            && buckets.ValueKind == JsonValueKind.Object && buckets.TryGetProperty("codex", out var codex))
            limits = codex;
        else
            limits = result.GetProperty("rateLimits");

        UsageMetric? session = null, week = null;
        foreach (var name in new[] { "primary", "secondary" })
        {
            if (!limits.TryGetProperty(name, out var window) || window.ValueKind == JsonValueKind.Null)
                continue;
            switch (window.GetProperty("windowDurationMins").GetInt32())
            {
                case 300: session = ReadWindow(window, MetricWindow.Session); break;
                case 10080: week = ReadWindow(window, MetricWindow.Weekly); break;
            }
        }

        var metrics = new List<UsageMetric>();
        if (session is { } sessionReading) metrics.Add(sessionReading);
        if (week is { } weekReading) metrics.Add(weekReading);
        return metrics.Count == 0
            ? new([], new(ErrorCode.CodexNoLimits))
            : new(metrics);

        UsageMetric ReadWindow(JsonElement window, string windowKey)
        {
            DateTimeOffset? resetAt = window.TryGetProperty("resetsAt", out var reset)
                && reset.ValueKind != JsonValueKind.Null ? DateTimeOffset.FromUnixTimeSeconds(reset.GetInt64()) : null;
            return UsageMetric.Percentage(windowKey,
                resetAt <= now ? 0 : window.GetProperty("usedPercent").GetDouble(), resetAt);
        }
    }

    internal static string? FindExecutable() => FindExecutable(null, null);

    internal static string? FindExecutable(Func<IEnumerable<(string Name, string Root)>>? packages,
        IEnumerable<string>? directories = null)
    {
        var executable = (directories ?? DefaultDirectories())
            .Select(directory => Path.Combine(directory, "codex.exe"))
            .FirstOrDefault(File.Exists);
        if (executable is not null)
            return executable;

        // Desktop installations need not add their bundled CLI to PATH.
        foreach (var (_, root) in (packages?.Invoke() ?? ReadPackages())
                     .Where(item => item.Name.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            var path = Path.Combine(root, "app", "resources", "codex.exe");
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private static IEnumerable<string> DefaultDirectories()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim('"'))
            .Concat([
                Path.Combine(profile, ".local", "bin"),
                Path.Combine(local, "Programs", "OpenAI", "Codex", "bin"),
                Path.Combine(roaming, "npm", "node_modules", "@openai", "codex", "vendor", "x86_64-pc-windows-msvc", "codex"),
                Path.Combine(roaming, "npm", "node_modules", "@openai", "codex", "node_modules", "@openai", "codex-win32-x64", "vendor", "x86_64-pc-windows-msvc", "codex")
            ]);
    }

    private static IEnumerable<(string Name, string Root)> ReadPackages()
    {
        using var packages = Registry.CurrentUser.OpenSubKey(
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        foreach (var name in (packages?.GetSubKeyNames() ?? [])
                     .Where(name => name.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)))
        {
            using var key = packages!.OpenSubKey(name);
            if (key?.GetValue("PackageRootFolder") is string root)
                yield return (name, root);
        }
    }

    private sealed class CodexRpcException(string message) : Exception(message);
}
