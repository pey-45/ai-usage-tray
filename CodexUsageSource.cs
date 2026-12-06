using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace UsageTray;

internal static class CodexUsageSource
{
    internal static readonly string[] ServerArguments = ["-c", "check_for_update_on_startup=false", "app-server"];

    public static async Task<UsageReading> ReadAsync()
    {
        try
        {
            var executable = FindExecutable();
            if (executable is null)
                return new(Error: "Codex no está instalado");

            return await ReadFromProcessAsync(CreateStartInfo(executable));
        }
        catch (OperationCanceledException)
        {
            return new(Error: "Codex no respondió a tiempo");
        }
        catch (Win32Exception)
        {
            return new(Error: "No se pudo ejecutar Codex");
        }
        catch (UnauthorizedAccessException)
        {
            return new(Error: "Sin permiso para ejecutar Codex");
        }
        catch (IOException)
        {
            return new(Error: "Codex cerró la conexión");
        }
        catch (CodexRpcException)
        {
            return new(Error: "Codex rechazó la consulta de límites");
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException
                                      or KeyNotFoundException or ArgumentException or OverflowException)
        {
            return new(Error: "Respuesta de Codex no reconocida");
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string executable)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetTempPath()
        };
        SilentProcessJob.ConfigureHidden(startInfo);
        foreach (var argument in ServerArguments) startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    internal static async Task<UsageReading> ReadFromProcessAsync(ProcessStartInfo startInfo,
        TimeSpan? timeout = null)
    {
        SilentProcessJob.ConfigureHidden(startInfo);
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.StandardInputEncoding = new UTF8Encoding(false);
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        using var cancellation = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(20));
        var token = cancellation.Token;
        using var process = Process.Start(startInfo) ?? throw new Win32Exception();
        using var job = SilentProcessJob.Attach(process);
        // Drain diagnostics without retaining credentials or allowing a full stderr pipe to block RPC.
        var diagnostics = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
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
            process.StandardInput.Close();
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await process.WaitForExitAsync(shutdown.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
            await cancellation.CancelAsync();
            try { await diagnostics; }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        }

        async Task SendAsync<T>(T message)
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
        }

        async Task<JsonElement> ReadResponseAsync(int id)
        {
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                using var document = JsonDocument.Parse(line);
                var message = document.RootElement;
                if (!message.TryGetProperty("id", out var responseId)
                    || responseId.ValueKind != JsonValueKind.Number || responseId.GetInt32() != id)
                    continue;
                if (message.TryGetProperty("error", out _))
                    throw new CodexRpcException();
                return message.GetProperty("result").Clone();
            }
            throw new IOException("Codex cerró la conexión.");
        }
    }

    internal static UsageReading ParseLimits(JsonElement result, DateTimeOffset now)
    {
        JsonElement limits;
        if (result.TryGetProperty("rateLimitsByLimitId", out var buckets)
            && buckets.ValueKind == JsonValueKind.Object && buckets.TryGetProperty("codex", out var codex))
            limits = codex;
        else
            limits = result.GetProperty("rateLimits");

        UsageWindow? session = null, week = null;
        foreach (var name in new[] { "primary", "secondary" })
        {
            if (!limits.TryGetProperty(name, out var window) || window.ValueKind == JsonValueKind.Null)
                continue;
            var duration = window.GetProperty("windowDurationMins").GetInt32();
            if (duration is not (300 or 10080))
                continue;
            DateTimeOffset? resetAt = window.TryGetProperty("resetsAt", out var reset)
                && reset.ValueKind != JsonValueKind.Null ? DateTimeOffset.FromUnixTimeSeconds(reset.GetInt64()) : null;
            var reading = new UsageWindow(resetAt <= now ? 0 : window.GetProperty("usedPercent").GetDouble(), resetAt);
            if (duration == 300) session = reading;
            else week = reading;
        }
        return session is null && week is null
            ? new(Error: "Codex no informa de límites de 5 h ni semanales")
            : new(session, week, now);
    }

    private static string? FindExecutable()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.Combine(path.Trim('"'), "codex.exe"))
            .Concat([
                Path.Combine(profile, ".local", "bin", "codex.exe"),
                Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe"),
                Path.Combine(roaming, "npm", "node_modules", "@openai", "codex", "vendor", "x86_64-pc-windows-msvc", "codex", "codex.exe"),
                Path.Combine(roaming, "npm", "node_modules", "@openai", "codex", "node_modules", "@openai", "codex-win32-x64", "vendor", "x86_64-pc-windows-msvc", "codex", "codex.exe")
            ]);
        var executable = paths.FirstOrDefault(File.Exists);
        if (executable is not null)
            return executable;

        // Desktop installations need not add their bundled CLI to PATH.
        using var packages = Registry.CurrentUser.OpenSubKey(
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        foreach (var name in (packages?.GetSubKeyNames() ?? [])
                     .Where(name => name.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(name => name, StringComparer.OrdinalIgnoreCase))
        {
            using var key = packages!.OpenSubKey(name);
            if (key?.GetValue("PackageRootFolder") is string root)
            {
                var path = Path.Combine(root, "app", "resources", "codex.exe");
                if (File.Exists(path)) return path;
            }
        }
        return null;
    }

    private sealed class CodexRpcException : Exception;
}
