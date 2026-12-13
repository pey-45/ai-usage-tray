using System.Net;
using System.Text.Json;

namespace UsageTray;

internal static class OllamaSource
{
    // Ollama 0.40.1+ reenvía esta ruta a ollama.com firmada con la cuenta de `ollama signin`.
    private const string BalanceUrl = "http://localhost:11434/api/balance";
    private static readonly HttpClient OllamaClient = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static Task<ProviderReading> ReadAsync() => ReadAsync(null);

    internal static async Task<ProviderReading> ReadAsync(HttpMessageHandler? handler)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BalanceUrl);
            request.Headers.UserAgent.ParseAdd("usage-tray");

            using var ownedClient = handler is null ? null : new HttpClient(handler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(15)
            };
            using var response = await (ownedClient ?? OllamaClient).SendAsync(request);
            // El servidor local distingue sesión ausente (401), nube desactivada (403) y versión antigua (404).
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                or HttpStatusCode.NotFound)
                return new([], new(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => ErrorCode.OllamaSignedOut,
                    HttpStatusCode.Forbidden => ErrorCode.OllamaCloudDisabled,
                    _ => ErrorCode.OllamaOutdated
                }));

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var now = DateTimeOffset.Now;
                var retryAfter = response.Headers.RetryAfter;
                var retryAt = retryAfter?.Delta is { } delay
                    ? now + delay
                    : retryAfter?.Date ?? now.AddMinutes(15);
                return new([], new(ErrorCode.Limited, SourceKey.Ollama, RetryAt: retryAt), retryAt);
            }

            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync();
            using var json = await JsonDocument.ParseAsync(stream);
            return Parse(json.RootElement);
        }
        catch (OperationCanceledException)
        {
            return new([], new(ErrorCode.ServerTimeout, SourceKey.Ollama));
        }
        catch (HttpRequestException error)
        {
            return new([], error.StatusCode is { } status
                ? new(ErrorCode.HttpError, SourceKey.Ollama, Status: (int)status)
                : new(ErrorCode.OllamaNotRunning));
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException
                                      or KeyNotFoundException or ArgumentException)
        {
            return new([], new(ErrorCode.Unrecognized, SourceKey.Ollama));
        }
    }

    internal static ProviderReading Parse(JsonElement root)
    {
        if (!root.TryGetProperty("included", out var included))
            throw new KeyNotFoundException("included");
        // Una cuenta gratuita sin crédito incluido responde "included": null: no tiene límites que mostrar.
        if (included.ValueKind == JsonValueKind.Null)
            return new([], new(ErrorCode.OllamaNoLimits));
        if (included.ValueKind != JsonValueKind.Object)
            throw new KeyNotFoundException("included");

        var metrics = new List<UsageMetric>();
        AddRemainingWindow(included, "session", MetricWindow.Session, metrics);
        AddRemainingWindow(included, "weekly", MetricWindow.Weekly, metrics);
        if (metrics.Count == 0)
            AddCreditsWindow(included, metrics);

        return metrics.Count == 0 ? new([], new(ErrorCode.OllamaNoLimits)) : new(metrics);
    }

    // Plan antiguo: remaining_percent es lo que queda; el porcentaje usado es 100 menos ese valor.
    private static void AddRemainingWindow(JsonElement included, string name, string window,
        List<UsageMetric> metrics)
    {
        if (!included.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object)
            return;
        double remaining = value.GetProperty("remaining_percent").GetDouble();
        metrics.Add(UsageMetric.Percentage(window, Math.Clamp(100 - remaining, 0, 100), ReadReset(value, "resets_at")));
    }

    // Plan nuevo: el porcentaje usado sale del saldo incluido frente a la asignación del periodo.
    private static void AddCreditsWindow(JsonElement included, List<UsageMetric> metrics)
    {
        if (!included.TryGetProperty("allowance_usd", out var allowance) || allowance.ValueKind != JsonValueKind.Number
            || !included.TryGetProperty("balance_usd", out var balance) || balance.ValueKind != JsonValueKind.Number)
            return;

        double allowanceValue = allowance.GetDouble();
        if (allowanceValue <= 0)
            return;

        double used = (allowanceValue - balance.GetDouble()) / allowanceValue * 100;
        DateTimeOffset? reset = included.TryGetProperty("period", out var period)
            && period.ValueKind == JsonValueKind.Object ? ReadReset(period, "until") : null;
        metrics.Add(UsageMetric.Percentage(MetricWindow.Monthly, Math.Clamp(used, 0, 100), reset));
    }

    private static DateTimeOffset? ReadReset(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.GetDateTimeOffset()
            : null;

    // AI_USAGE_TRAY_OLLAMA_PLAN=credits imita el plan nuevo; cualquier otro valor, el antiguo.
    internal static ProviderReading DemoReading(DateTimeOffset now) =>
        DemoReading(now, Environment.GetEnvironmentVariable("AI_USAGE_TRAY_OLLAMA_PLAN") == "credits");

    internal static ProviderReading DemoReading(DateTimeOffset now, bool credits) => credits
        ? new([UsageMetric.Percentage(MetricWindow.Monthly, 38, now.AddDays(26))], IsDemo: true)
        : new([
            UsageMetric.Percentage(MetricWindow.Session, 42, now.AddHours(2)),
            UsageMetric.Percentage(MetricWindow.Weekly, 63, now.AddDays(3))
        ], IsDemo: true);
}
