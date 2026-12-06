using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace UsageTray;

internal sealed record UsageWindow(double Percent, DateTimeOffset? ResetAt);

internal sealed record UsageReading(
    UsageWindow? Session = null,
    UsageWindow? Week = null,
    DateTimeOffset? Timestamp = null,
    string? Error = null,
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

            return usage ?? new(Error: "Sesión de Claude Code caducada");
        }
        catch (FileNotFoundException)
        {
            return new(Error: "Sesión de Claude Code no iniciada");
        }
        catch (DirectoryNotFoundException)
        {
            return new(Error: "Sesión de Claude Code no iniciada");
        }
        catch (UnauthorizedAccessException)
        {
            return new(Error: "Sin permiso para leer las credenciales de Claude Code");
        }
        catch (IOException)
        {
            return new(Error: "Las credenciales de Claude Code están bloqueadas por otro programa");
        }
        catch (Win32Exception)
        {
            return new(Error: "Claude Code no está instalado");
        }
        catch (TimeoutException)
        {
            return new(Error: "Claude Code no respondió a tiempo");
        }
        catch (OperationCanceledException)
        {
            return new(Error: "El servidor de Claude no respondió a tiempo");
        }
        catch (HttpRequestException error)
        {
            return new(Error: error.StatusCode is { } status
                ? $"Error del servidor de Claude (HTTP {(int)status})"
                : "Sin conexión con el servidor de Claude");
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException
                                      or KeyNotFoundException or ArgumentException)
        {
            return new(Error: "Respuesta de Claude no reconocida");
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
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        SilentProcessJob.ConfigureHidden(startInfo);
        startInfo.ArgumentList.Add("auth");
        startInfo.ArgumentList.Add("status");
        startInfo.Environment["DISABLE_AUTOUPDATER"] = "1";
        startInfo.Environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
        return startInfo;
    }

    private static async Task RefreshClaudeCredentialsAsync()
    {
        var startInfo = CreateClaudeRefreshStartInfo();

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new Win32Exception();
        }
        catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3)
        {
            startInfo.FileName = Path.Combine(Profile, ".local", "bin", "claude.exe");
            process = Process.Start(startInfo) ?? throw new Win32Exception();
        }

        using (process)
        using (var job = SilentProcessJob.Attach(process))
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            process.StandardInput.Close();
            try
            {
                await Task.WhenAll(
                    process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
                    process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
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
            return new(Error: UsageError.Limited("Claude limitó las consultas", retryAt, now), RetryAt: retryAt);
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
