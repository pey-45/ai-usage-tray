using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace UsageTray;

internal static class OpenCodeSource
{
    // El CLI de OpenCode consulta los límites con su propia sesión.
    private const string OpenCodeDistribution = "Ubuntu";
    private const string OpenCodeUsageRoute = "/api/experimental/usage/limits";
    private static readonly TimeSpan OpenCodeTimeout = TimeSpan.FromSeconds(30);
    // La CLI con su servidor privado usa 3 procesos; se deja uno de margen.
    private const uint OpenCodeWindowsProcesses = 4;

    internal static async Task<ProviderReading> ReadAsync()
    {
        ProviderReading? windows = null;
        if (FindOpenCodeExecutable() is { } executable)
        {
            // Sin el servicio de fondo de OpenCode, la CLI lo arranca como hijo; --standalone usa uno privado
            // que vive dentro del job y muere con él.
            windows = await ReadOpenCodeCliAsync(executable, ["--standalone", "api", "GET", OpenCodeUsageRoute],
                SourceKey.OpenCodeWindows);
            if (windows.Error is null) return windows;
        }

        var wsl = await ReadOpenCodeCliAsync(FindWslExecutable(),
            ["-d", OpenCodeDistribution, "--", "bash", "-c",
                $"OPENCODE_DISABLE_AUTOUPDATE=1 exec \"$HOME/.opencode/bin/opencode\" api GET {OpenCodeUsageRoute}"],
            SourceKey.OpenCodeWsl);
        if (wsl.Error is null) return wsl;
        if (wsl.Error.Code == ErrorCode.OpenCodeNotInstalledWsl)
            return windows ?? new([], new(ErrorCode.OpenCodeNotInstalled));
        return windows ?? wsl;
    }

    private static string? FindOpenCodeExecutable()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(path => path.Trim().Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Concat([Path.Combine(profile, ".local", "bin"), Path.Combine(roaming, "npm")]);
        foreach (var path in paths)
        {
            var executable = Path.Combine(path, "opencode.exe");
            if (File.Exists(executable)) return executable;

            // npm añade un .cmd al PATH, pero el paquete incluye el ejecutable nativo.
            executable = Path.Combine(path, "node_modules", "@opencode", "cli", "bin", "opencode.exe");
            if (File.Exists(executable)) return executable;
        }
        return null;
    }

    private static string FindWslExecutable()
    {
        // The System32 launcher can spawn a second wsl.exe, which the single-process job blocks.
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WSL", "wsl.exe");
        if (File.Exists(installed)) return installed;

        var packaged = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "MicrosoftCorporationII.WindowsSubsystemForLinux_8wekyb3d8bbwe", "wsl.exe");
        if (File.Exists(packaged)) return packaged;

        return Path.Combine(Environment.SystemDirectory, "wsl.exe");
    }

    private static async Task<ProviderReading> ReadOpenCodeCliAsync(string executable, string[] arguments,
        string source)
    {
        try
        {
            var output = await RunAsync(executable, arguments,
                source == SourceKey.OpenCodeWindows ? OpenCodeWindowsProcesses : 1);
            using var document = JsonDocument.Parse(output);
            return Parse(document.RootElement);
        }
        catch (Win32Exception error)
        {
            return new([], error.NativeErrorCode is 2 or 3 && source == SourceKey.OpenCodeWsl
                ? new(ErrorCode.OpenCodeNotInstalledWsl)
                : new(ErrorCode.CannotRun, source));
        }
        catch (TimeoutException)
        {
            return new([], new(ErrorCode.Timeout, source));
        }
        catch (OpenCodeExitException error)
        {
            return new([], ExitError(source, error.ExitCode));
        }
        catch (Exception error) when (error is JsonException or FormatException
                                      or KeyNotFoundException or ArgumentException or OverflowException)
        {
            return new([], new(ErrorCode.Unrecognized, source));
        }
        catch (InvalidOperationException)
        {
            return new([], new(ErrorCode.NoLimits, source));
        }
    }

    // En WSL, bash sale con 127 cuando no encuentra el CLI de OpenCode.
    internal static ProviderError ExitError(string source, int exitCode) =>
        exitCode == 127 && source == SourceKey.OpenCodeWsl
            ? new(ErrorCode.OpenCodeNotInstalledWsl)
            : new(ErrorCode.NoLimits, source);

    internal static async Task<string> RunAsync(string executable, string[] arguments,
        uint maxProcesses = 1)
    {
        var startInfo = new ProcessStartInfo(executable);
        startInfo.Environment["OPENCODE_DISABLE_AUTOUPDATE"] = "1";

        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var job = SilentProcessJob.Start(startInfo, maxProcesses);
        var process = job.Process;
        job.StandardInput.Close();
        using var timeout = new CancellationTokenSource(OpenCodeTimeout);

        // Hay que vaciar las dos tuberías a la vez: si una se llena, el proceso se queda bloqueado.
        var output = job.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = job.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
        try
        {
            await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token)).WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            SilentProcessJob.Kill(process);
            throw new TimeoutException();
        }

        if (process.ExitCode != 0)
            throw new OpenCodeExitException(process.ExitCode);

        return output.Result;
    }

    internal static ProviderReading DemoReading(DateTimeOffset now) => new([
        UsageMetric.Percentage(MetricWindow.Session, 91, now.AddHours(2)),
        UsageMetric.Percentage(MetricWindow.Weekly, 78, now.AddDays(3)),
        UsageMetric.Percentage(MetricWindow.Monthly, 36, now.AddDays(12))
    ], IsDemo: true);

    internal static ProviderReading Parse(JsonElement root)
    {
        // La API local responde data.go.*.
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("go", out var usage) || usage.ValueKind != JsonValueKind.Object)
            throw new KeyNotFoundException("usage");

        var metrics = new List<UsageMetric>();
        foreach (var (id, windowKey) in new[] {
                     ("rolling", MetricWindow.Session), ("weekly", MetricWindow.Weekly), ("monthly", MetricWindow.Monthly) })
        {
            if (!usage.TryGetProperty(id, out var window) || window.ValueKind == JsonValueKind.Null) continue;
            var percent = window.GetProperty("percent").GetDouble();
            DateTimeOffset? reset = null;
            if (window.TryGetProperty("resetsAt", out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                reset = value.ValueKind == JsonValueKind.Number
                    ? DateTimeOffset.FromUnixTimeMilliseconds(value.GetInt64())
                    : value.GetDateTimeOffset();
            metrics.Add(UsageMetric.Percentage(windowKey, percent, reset));
        }
        return metrics.Count == 0
            ? new([], new(ErrorCode.OpenCodeNoLimits))
            : new(metrics);
    }

    internal sealed class OpenCodeExitException(int exitCode) : Exception
    {
        public int ExitCode { get; } = exitCode;
    }
}
