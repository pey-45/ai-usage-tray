using System.Text.Json;
using UsageTray;

internal static class ModelTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    public static void Run()
    {
        Localization.SetLanguage(AppLanguage.Spanish);
        TestUsageModels();
        TestProviderState();
        TestReadingCache();
        Console.WriteLine("OK: metric validation, provider state, query guard and saved readings.");
    }

    private static void TestUsageModels()
    {
        Check(new UsageMetric(MetricWindow.Session, 42.5).Text == "43%", "Rounding must use away-from-zero");
        Check(new UsageMetric(MetricWindow.Session, null).Text == "--", "Missing percentages must show --");
        Check(UsageMetric.Percentage(MetricWindow.Session, 0, null).Percent == 0
            && UsageMetric.Percentage(MetricWindow.Monthly, 100, null).Percent == 100,
            "Boundary percentages must be accepted");
        foreach (double invalid in new[] { -1.0, 100.1, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Exception? failure = null;
            try { UsageMetric.Percentage(MetricWindow.Session, invalid, null); }
            catch (Exception error) { failure = error; }
            Check(failure is FormatException, $"Percentage {invalid} must be rejected");
        }

        Check(new UsageMetric(MetricWindow.Weekly).Label == "Semanal"
            && new UsageMetric("custom").Label == "custom"
            && new UsageMetric(MetricWindow.Session, LabelKey: "gemini-session").Label == "Gemini · Sesión",
            "Metric labels must use stable window identifiers and known label keys");
        Check(new ProviderError(ErrorCode.Timeout, SourceKey.Codex).Message == "Codex no respondió a tiempo",
            "Provider errors must render localized messages");
    }

    private static void TestProviderState()
    {
        var definition = ProviderSources.All[0];
        var preference = new ProviderPreference { Id = definition.Id, Enabled = true };
        var state = new ProviderState(definition, preference);
        Check(state.DisplayName == "Claude" && state.Status == "No conectado",
            "A provider without a reading must be disconnected");
        state.UpdatedAt = DateTimeOffset.UtcNow;
        Check(state.Status == "Conectado", "A read provider without errors must be connected");
        state.Reading = new([], IsDemo: true);
        Check(state.DisplayName == "Claude (demo)" && state.Status == "Conectado",
            "Demo readings must be connected and labelled");

        Check(ProviderState.ConnectionStatus(new([]), read: true) == "Conectado"
            && ProviderState.ConnectionStatus(new([]), read: false) == "No conectado"
            && ProviderState.ConnectionStatus(new([], IsDemo: true), read: false) == "Conectado"
            && ProviderState.ConnectionStatus(new([], new(ErrorCode.NoConnection)), read: true) == "No conectado",
            "Connection status must depend on errors, readings and demo state");

        var now = DateTimeOffset.UtcNow;
        var manual = new ProviderState(definition, preference);
        manual.DueAt = now.AddHours(1);
        Check(!manual.ShouldRead(now, false) && manual.ShouldRead(now, true),
            "Manual reads must skip the schedule but respect the query guard");

        var queries = new ProviderQueries();
        var withQueries = new ProviderState(definition, preference, queries);
        Check(ReferenceEquals(withQueries.Queries, queries), "Injected queries must be preserved");
        Check(!queries.InProgress && queries.CanRead(now) && !queries.IsBlocked(now),
            "New queries must be available");

        var retryAt = DateTimeOffset.Now.AddMinutes(5);
        var blockedReading = queries.ReadAsync(definition, _ =>
            Task.FromResult(new ProviderReading([], new(ErrorCode.Limited), retryAt))).GetAwaiter().GetResult();
        Check(blockedReading.RetryAt == retryAt && queries.IsBlocked(DateTimeOffset.Now)
            && !queries.CanRead(DateTimeOffset.Now),
            "A retry time must block further queries");
        var limited = queries.ReadAsync(definition, _ => throw new Exception("must not run"))
            .GetAwaiter().GetResult();
        Check(limited.Error is { Code: ErrorCode.Limited, Source: "Claude" } && limited.RetryAt == retryAt,
            "A blocked query must report the limit without calling the source");

        var running = new ProviderQueries();
        var pending = new TaskCompletionSource<ProviderReading>();
        var first = running.ReadAsync(definition, _ => pending.Task);
        Check(running.InProgress, "A running query must be marked as in progress");
        var second = running.ReadAsync(definition, _ => Task.FromResult(new ProviderReading([])))
            .GetAwaiter().GetResult();
        Check(second.Error?.Code == ErrorCode.InProgress,
            "Concurrent queries must be rejected");
        pending.SetResult(new ProviderReading([]));
        Check(first.GetAwaiter().GetResult().Error is null && !running.InProgress && running.CanRead(DateTimeOffset.Now),
            "The query guard must be released after the request");

        var success = new ProviderQueries().ReadAsync(definition, _ =>
            Task.FromResult(new ProviderReading([]))).GetAwaiter().GetResult();
        Check(success.Error is null && success.RetryAt is null, "Successful queries must not block");
    }

    private static void TestReadingCache()
    {
        string dir = Path.Combine(Path.GetTempPath(), "UsageTray-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var definition = ProviderSources.All[0];
            var state = new ProviderState(definition, new() { Id = definition.Id, Enabled = true });
            string missing = Path.Combine(dir, "missing.json");
            ReadingCache.Restore([state], now, missing);
            Check(state.UpdatedAt is null, "A missing cache must change nothing");

            string cache = Path.Combine(dir, "nested", "cache.json");
            state.Reading = new([
                new UsageMetric(MetricWindow.Session, 12, now.AddHours(1)),
                new UsageMetric(MetricWindow.Weekly, 34, null),
                new UsageMetric(MetricWindow.Monthly, 56, now.AddHours(-1))
            ]);
            state.UpdatedAt = now;
            ReadingCache.Save([state], cache);
            Check(File.Exists(cache), "Saving must create the cache folder");

            var restored = new ProviderState(definition, new() { Id = definition.Id, Enabled = true });
            ReadingCache.Restore([restored], now, cache);
            Check(restored.UpdatedAt == now && restored.Reading.Metrics.Count == 2
                && restored.Reading.Metrics.All(metric => metric.ResetAt is null || metric.ResetAt > now),
                "Restoring must drop limits that already reset");

            var demoState = new ProviderState(definition, new() { Id = definition.Id, Enabled = true })
            {
                Reading = new([new UsageMetric(MetricWindow.Session, 5)], IsDemo: true),
                UpdatedAt = now
            };
            var noUpdate = new ProviderState(definition, new() { Id = definition.Id, Enabled = true });
            var noMetrics = new ProviderState(definition, new() { Id = definition.Id, Enabled = true })
            {
                Reading = new([]), UpdatedAt = now
            };
            string onlyValid = Path.Combine(dir, "valid.json");
            ReadingCache.Save([demoState, noUpdate, noMetrics, state], onlyValid);
            string json = File.ReadAllText(onlyValid);
            Check(json.Contains("\"claude\"", StringComparison.Ordinal)
                && !json.Contains("demo", StringComparison.OrdinalIgnoreCase),
                "Only real readings with an update time must be saved");

            var nothing = new ProviderState(definition, new() { Id = definition.Id, Enabled = true });
            string nullList = Path.Combine(dir, "null.json");
            File.WriteAllText(nullList, "null");
            ReadingCache.Restore([nothing], now, nullList);
            Check(nothing.UpdatedAt is null, "A null cache must be ignored");

            string emptyList = Path.Combine(dir, "empty.json");
            File.WriteAllText(emptyList, "[]");
            ReadingCache.Restore([nothing], now, emptyList);
            Check(nothing.UpdatedAt is null, "An empty cache must restore nothing");

            string nullItem = Path.Combine(dir, "null-item.json");
            File.WriteAllText(nullItem, """
            [null,{"Id":"claude","Metrics":null,"UpdatedAt":"2024-01-01T00:00:00+00:00"}]
            """);
            ReadingCache.Restore([nothing], now, nullItem);
            Check(nothing.UpdatedAt is null, "Null cache entries must be ignored");

            string nullMetrics = Path.Combine(dir, "null-metrics.json");
            File.WriteAllText(nullMetrics, """
            [{"Id":"claude","Metrics":[null,{"Window":"session","Percent":10,"ResetAt":null}],"UpdatedAt":"2024-01-01T00:00:00+00:00"}]
            """);
            var filtered = new ProviderState(definition, new() { Id = definition.Id, Enabled = true });
            ReadingCache.Restore([filtered], now, nullMetrics);
            Check(filtered.UpdatedAt is not null && filtered.Reading.Metrics.Count == 1,
                "Null metrics must be removed from a saved reading");

            string allExpired = Path.Combine(dir, "expired.json");
            File.WriteAllText(allExpired, """
            [{"Id":"claude","Metrics":[{"Window":"session","Percent":10,"ResetAt":"2020-01-01T00:00:00+00:00"}],"UpdatedAt":"2024-01-01T00:00:00+00:00"}]
            """);
            var expired = new ProviderState(definition, new() { Id = definition.Id, Enabled = true });
            ReadingCache.Restore([expired], now, allExpired);
            Check(expired.UpdatedAt is null, "A cache with only expired limits must be ignored");

            string corrupt = Path.Combine(dir, "corrupt.json");
            File.WriteAllText(corrupt, "{not json");
            var broken = new ProviderState(definition, new() { Id = definition.Id, Enabled = true });
            ReadingCache.Restore([broken], now, corrupt);
            Check(broken.UpdatedAt is null, "A corrupt cache must be ignored");

            ReadingCache.Save([state], dir);
            Check(Directory.Exists(dir), "A failed save must not throw");
        }
        finally { Directory.Delete(dir, true); }
    }
}
