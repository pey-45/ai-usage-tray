using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace UsageTray;

internal static class ClaudeSource
{
    private static readonly string Profile = Environment.GetEnvironmentVariable("USERPROFILE")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly HttpClient ClaudeClient = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static Task<ProviderReading> ReadAsync() => ReadAsync(null, null, null);

    internal static async Task<ProviderReading> ReadAsync(string? credentialsPath, HttpMessageHandler? handler,
        ProcessStartInfo? refreshStartInfo, DateTimeOffset? now = null)
    {
        string path = credentialsPath ?? Path.Combine(Profile, ".claude", ".credentials.json");

        try
        {
            // Renueva si el token ya caducó y, si no, una sola vez tras un 401.
            var credentials = await ReadClaudeCredentialsAsync(path);
            bool refreshed = credentials.ExpiresAt <= (now ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
            if (refreshed)
                credentials = await RefreshAndReadAsync();

            var usage = await RequestClaudeUsageAsync(credentials.Token, handler);
            if (usage is null && !refreshed)
                usage = await RequestClaudeUsageAsync((await RefreshAndReadAsync()).Token, handler);

            return usage ?? new([], new(ErrorCode.SessionExpired, SourceKey.ClaudeCode));

            async Task<(string Token, long ExpiresAt)> RefreshAndReadAsync()
            {
                await RefreshClaudeCredentialsAsync(refreshStartInfo);
                return await ReadClaudeCredentialsAsync(path);
            }
        }
        catch (SessionExpiredException)
        {
            return new([], new(ErrorCode.SessionExpired, SourceKey.ClaudeCode));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new([], new(ErrorCode.SessionNotStarted, SourceKey.ClaudeCode));
        }
        catch (UnauthorizedAccessException)
        {
            return new([], new(ErrorCode.NoPermissionRead));
        }
        catch (IOException)
        {
            return new([], new(ErrorCode.CredentialsLocked));
        }
        catch (Win32Exception)
        {
            return new([], new(ErrorCode.NotInstalled, SourceKey.ClaudeCode));
        }
        catch (TimeoutException)
        {
            return new([], new(ErrorCode.Timeout, SourceKey.ClaudeCode));
        }
        catch (OperationCanceledException)
        {
            return new([], new(ErrorCode.ServerTimeout));
        }
        catch (HttpRequestException error)
        {
            return new([], error.StatusCode is { } status
                ? new(ErrorCode.HttpError, Status: (int)status)
                : new(ErrorCode.NoConnection));
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException
                                      or KeyNotFoundException or ArgumentException)
        {
            return new([], new(ErrorCode.Unrecognized, SourceKey.Claude));
        }
    }

    private static async Task<(string Token, long ExpiresAt)> ReadClaudeCredentialsAsync(string path)
    {
        using var stream = File.OpenRead(path);
        using var json = await JsonDocument.ParseAsync(stream);
        var oauth = json.RootElement.GetProperty("claudeAiOauth");
        var token = oauth.GetProperty("accessToken").GetString();
        // Claude Code vacía los tokens, sin borrar el fichero, cuando la sesión llega a su límite de tiempo.
        if (string.IsNullOrWhiteSpace(token))
            throw new SessionExpiredException();

        return (token, oauth.GetProperty("expiresAt").GetInt64());
    }

    internal static ProcessStartInfo CreateRefreshStartInfo() => CreateRefreshStartInfo(FindExecutable());

    internal static ProcessStartInfo CreateRefreshStartInfo(string? executable)
    {
        // La ruta absoluta evita depender de cómo resuelva el shell "claude"; si no aparece, se usa la
        // ubicación habitual para que el arranque dé el mismo error de «no instalado».
        executable ??= Path.Combine(Profile, ".local", "bin", "claude.exe");
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = SilentProcessJob.WorkingDirectory(),
        };
        // «claude auth status» no renueva un token caducado (comprobado con Claude Code 2.1.337); «claude mcp list»
        // sí, y no gasta cuota. El job impide que arranque los servidores MCP locales. No se desactiva el tráfico
        // no esencial porque podría saltarse la renovación.
        startInfo.ArgumentList.Add("mcp");
        startInfo.ArgumentList.Add("list");
        startInfo.Environment["DISABLE_AUTOUPDATER"] = "1";
        return startInfo;
    }

    internal static string? FindExecutable()
    {
        var candidates = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory.Trim('"'), "claude.exe"))
            .Concat([Path.Combine(Profile, ".local", "bin", "claude.exe")]);
        return candidates.FirstOrDefault(File.Exists);
    }

    private static async Task RefreshClaudeCredentialsAsync(ProcessStartInfo? startInfo)
    {
        using var job = SilentProcessJob.Start(startInfo ?? CreateRefreshStartInfo());
        await job.RunToEndAsync(TimeSpan.FromSeconds(30));
    }

    private static async Task<ProviderReading?> RequestClaudeUsageAsync(string token, HttpMessageHandler? handler)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("anthropic-beta", "oauth-2025-04-20");
        request.Headers.UserAgent.ParseAdd("usage-tray");

        using var ownedClient = handler is null ? null : new HttpClient(handler, disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        using var response = await (ownedClient ?? ClaudeClient).SendAsync(request);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            return null;

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var now = DateTimeOffset.Now;
            var retryAfter = response.Headers.RetryAfter;
            var retryAt = retryAfter?.Delta is { } delay
                ? now + delay
                : retryAfter?.Date ?? now.AddMinutes(15);
            return new([], new(ErrorCode.Limited, SourceKey.Claude, RetryAt: retryAt), retryAt);
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var json = await JsonDocument.ParseAsync(stream);
        var metrics = new List<UsageMetric>();
        if (ReadClaudeWindow(json.RootElement, "five_hour", MetricWindow.Session) is { } session)
            metrics.Add(session);
        if (ReadClaudeWindow(json.RootElement, "seven_day", MetricWindow.Weekly) is { } week)
            metrics.Add(week);
        return new(metrics);
    }

    private static UsageMetric? ReadClaudeWindow(JsonElement root, string name, string windowKey)
    {
        var window = root.GetProperty(name);
        if (window.ValueKind == JsonValueKind.Null)
            return null;

        var reset = window.GetProperty("resets_at");
        return UsageMetric.Percentage(windowKey, window.GetProperty("utilization").GetDouble(),
            reset.ValueKind == JsonValueKind.Null ? null : reset.GetDateTimeOffset());
    }

    private sealed class SessionExpiredException : Exception;
}
