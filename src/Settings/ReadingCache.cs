using System.Text.Json;

namespace UsageTray;

internal sealed record SavedReading(string Id, IReadOnlyList<UsageMetric> Metrics, DateTimeOffset UpdatedAt);

// Último dato válido de cada proveedor, para mostrarlo al arrancar mientras llega la primera consulta.
// Solo porcentajes y reinicios: nunca tokens.
internal static class ReadingCache
{
    internal static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI Usage Tray", "last-readings.json");

    public static void Restore(IEnumerable<ProviderState> providers, DateTimeOffset now, string? path = null)
    {
        List<SavedReading> saved;
        try
        {
            path ??= FilePath;
            if (!File.Exists(path)) return;
            saved = JsonSerializer.Deserialize<List<SavedReading>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                                          or NotSupportedException)
        {
            return;
        }

        foreach (var provider in providers)
        {
            if (saved.FirstOrDefault(item => item?.Id == provider.Definition.Id) is not { Metrics: not null } item)
                continue;
            // Un límite que ya se reinició dejaría un porcentaje falso.
            var metrics = item.Metrics.Where(metric => metric is not null && (metric.ResetAt is null || metric.ResetAt > now))
                .ToList();
            if (metrics.Count == 0) continue;
            provider.Reading = new(metrics);
            provider.UpdatedAt = item.UpdatedAt;
        }
    }

    public static void Save(IEnumerable<ProviderState> providers, string? path = null)
    {
        path ??= FilePath;
        var items = providers
            .Where(p => p.UpdatedAt is not null && !p.Reading.IsDemo && p.Reading.Metrics.Count > 0)
            .Select(p => new SavedReading(p.Definition.Id, p.Reading.Metrics, p.UpdatedAt!.Value))
            .ToList();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(items));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
