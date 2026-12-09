using System.Text.Json;

namespace UsageTray;

internal static class SettingsStore
{
    private static readonly JsonSerializerOptions SaveOptions = new() { WriteIndented = true };

    internal static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI Usage Tray", "settings.json");

    public static AppLanguage LoadLanguageOrDefault(string? path = null)
    {
        try { return Load(path).Language; }
        catch { return Localization.Detect(); }
    }

    public static TrayPreferences Load(string? path = null)
    {
        path ??= FilePath;
        if (!File.Exists(path)) return new(Normalize([]), Language: Localization.Detect());
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
            return new(Normalize(root.Deserialize<List<ProviderPreference>>()!), Language: Localization.Detect());
        var settings = root.Deserialize<TrayPreferences>() ?? throw new JsonException("Configuración vacía.");
        var providers = Normalize(settings.Providers ?? []);
        if (root.TryGetProperty("AlertsEnabled", out var enabled) && enabled.ValueKind == JsonValueKind.False)
            foreach (var provider in providers)
                provider.AlertsEnabled = false;
        List<AlertRule>? rules = null;
        // Las versiones anteriores guardaban "Label" con textos en español.
        if (root.TryGetProperty("AlertRules", out var rulesElement) && rulesElement.ValueKind == JsonValueKind.Array)
            rules = ReadRules(rulesElement);
        if (rules is null && root.TryGetProperty("AlertPercent", out var percent)
            && percent.ValueKind == JsonValueKind.Number && percent.TryGetInt32(out int threshold))
            rules = AlertRuleCatalog.Defaults(providers, threshold);
        if (rules is not null)
            rules = AlertRuleCatalog.Normalize(rules);
        // Sin idioma guardado se usa el detectado; los valores no válidos ya los resuelve el conversor.
        var language = root.TryGetProperty("Language", out _) ? settings.Language : Localization.Detect();
        return settings with { Providers = providers, AlertRules = rules, Language = language };
    }

    private static List<AlertRule> ReadRules(JsonElement element)
    {
        var rules = new List<AlertRule>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string? providerId = Text(item, "ProviderId");
            string? window = Text(item, "Window") ?? Text(item, "Label");
            if (providerId is null || window is null) continue;
            bool enabled = !item.TryGetProperty("Enabled", out var enabledElement)
                || enabledElement.ValueKind != JsonValueKind.False;
            int percent = AlertRuleCatalog.DefaultPercent;
            if (item.TryGetProperty("Percent", out var percentElement)
                && percentElement.ValueKind == JsonValueKind.Number && percentElement.TryGetInt32(out int value))
                percent = value;
            rules.Add(new(providerId, window, enabled, percent));
        }
        return rules;

        static string? Text(JsonElement item, string name) =>
            item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
    }

    internal static List<ProviderPreference> Normalize(IEnumerable<ProviderPreference> saved)
    {
        var result = new List<ProviderPreference>();
        foreach (var preference in saved)
            if (preference is not null && ProviderSources.All.Any(p => p.Id == preference.Id) && result.All(p => p.Id != preference.Id))
                result.Add(preference);
        foreach (var provider in ProviderSources.All)
            if (result.All(p => p.Id != provider.Id))
                result.Add(new() { Id = provider.Id, Enabled = provider.Id is "claude" or "codex" });
        return result;
    }

    public static void Save(TrayPreferences preferences, string? path = null)
    {
        path ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(preferences, SaveOptions));
        File.Move(temporary, path, overwrite: true);
    }
}
