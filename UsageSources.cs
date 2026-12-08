using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace UsageTray;

internal sealed record UsageWindow(double Percent, DateTimeOffset? ResetAt);

internal sealed record UsageReading(
    UsageWindow? Session = null,
    UsageWindow? Week = null,
    DateTimeOffset? Timestamp = null,
    ProviderError? Error = null,
    DateTimeOffset? RetryAt = null);

internal static class UsageSources
{
    private static readonly string Profile = Environment.GetEnvironmentVariable("USERPROFILE")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly HttpClient ClaudeClient = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<UsageReading> ReadClaudeAsync()
    {
        string path = Path.Combine(Profile, ".claude", ".credentials.json");

        try
        {
            var credentials = await ReadClaudeCredentialsAsync(path);
            bool refreshed = credentials.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (refreshed)
            {
                await RefreshClaudeCredentialsAsync();
                credentials = await ReadClaudeCredentialsAsync(path);
            }

            var usage = await RequestClaudeUsageAsync(credentials.Token);
            if (usage is not null)
                return usage;

            if (!refreshed)
            {
                await RefreshClaudeCredentialsAsync();
                credentials = await ReadClaudeCredentialsAsync(path);
                usage = await RequestClaudeUsageAsync(credentials.Token);
            }

            return usage ?? new(Error: new(ErrorCode.SessionExpired));
        }
        catch (FileNotFoundException)
        {
            return new(Error: new(ErrorCode.SessionNotStarted, SourceKey.ClaudeCode));
        }
        catch (DirectoryNotFoundException)
        {
            return new(Error: new(ErrorCode.SessionNotStarted, SourceKey.ClaudeCode));
        }
        catch (UnauthorizedAccessException)
        {
            return new(Error: new(ErrorCode.NoPermissionRead));
        }
        catch (IOException)
        {
            return new(Error: new(ErrorCode.CredentialsLocked));
        }
        catch (Win32Exception)
        {
            return new(Error: new(ErrorCode.NotInstalled, SourceKey.ClaudeCode));
        }
        catch (TimeoutException)
        {
            return new(Error: new(ErrorCode.Timeout, SourceKey.ClaudeCode));
        }
        catch (OperationCanceledException)
        {
            return new(Error: new(ErrorCode.ServerTimeout));
        }
        catch (HttpRequestException error)
        {
            return new(Error: error.StatusCode is { } status
                ? new(ErrorCode.HttpError, Status: (int)status)
                : new(ErrorCode.NoConnection));
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException
                                      or KeyNotFoundException or ArgumentException)
        {
            return new(Error: new(ErrorCode.Unrecognized, SourceKey.Claude));
        }
    }

    private static async Task<(string Token, long ExpiresAt)> ReadClaudeCredentialsAsync(string path)
    {
        using var stream = File.OpenRead(path);
        using var json = await JsonDocument.ParseAsync(stream);
        var oauth = json.RootElement.GetProperty("claudeAiOauth");
        var token = oauth.GetProperty("accessToken").GetString();
        if (string.IsNullOrWhiteSpace(token))
            throw new FormatException();

        return (token, oauth.GetProperty("expiresAt").GetInt64());
    }

    internal static ProcessStartInfo CreateClaudeRefreshStartInfo(string fileName = "claude.exe")
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = Path.GetTempPath(),
        };
        // «claude auth status» no renueva un token caducado (comprobado con Claude Code 2.1.337); «claude mcp list»
        // sí, y no gasta cuota. El job impide que arranque los servidores MCP locales. No se desactiva el tráfico
        // no esencial porque podría saltarse la renovación.
        startInfo.ArgumentList.Add("mcp");
        startInfo.ArgumentList.Add("list");
        startInfo.Environment["DISABLE_AUTOUPDATER"] = "1";
        return startInfo;
    }

    private static async Task RefreshClaudeCredentialsAsync()
    {
        var startInfo = CreateClaudeRefreshStartInfo();

        SilentProcessJob job;
        try
        {
            job = SilentProcessJob.Start(startInfo);
        }
        catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3)
        {
            startInfo.FileName = Path.Combine(Profile, ".local", "bin", "claude.exe");
            job = SilentProcessJob.Start(startInfo);
        }

        using (job)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            var process = job.Process;
            job.StandardInput.Close();
            try
            {
                await Task.WhenAll(
                    job.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
                    job.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
                    process.WaitForExitAsync(timeout.Token)).WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { } // Puede haber terminado al vencer el plazo.
                catch (Win32Exception) { }
                throw new TimeoutException();
            }
        }
    }

    private static async Task<UsageReading?> RequestClaudeUsageAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("anthropic-beta", "oauth-2025-04-20");
        request.Headers.UserAgent.ParseAdd("usage-tray");

        using var response = await ClaudeClient.SendAsync(request);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            return null;

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var now = DateTimeOffset.Now;
            var retryAfter = response.Headers.RetryAfter;
            var retryAt = retryAfter?.Delta is { } delay
                ? now + delay
                : retryAfter?.Date ?? now.AddMinutes(15);
            return new(Error: new(ErrorCode.Limited, SourceKey.Claude, RetryAt: retryAt), RetryAt: retryAt);
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var json = await JsonDocument.ParseAsync(stream);
        return new(ReadClaudeWindow(json.RootElement, "five_hour"),
            ReadClaudeWindow(json.RootElement, "seven_day"));
    }

    private static UsageWindow? ReadClaudeWindow(JsonElement root, string name)
    {
        var window = root.GetProperty(name);
        if (window.ValueKind == JsonValueKind.Null)
            return null;

        var reset = window.GetProperty("resets_at");
        return new(window.GetProperty("utilization").GetDouble(),
            reset.ValueKind == JsonValueKind.Null ? null : reset.GetDateTimeOffset());
    }

}
