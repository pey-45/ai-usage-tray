using System.Text.Json;

namespace UsageTray;

internal static class ProviderSources
{
    public static readonly ProviderDefinition[] All = [
        new("claude", "Claude", "Cl", "claude"),
        new("codex", "Codex", "Cx", "codex"),
        new("gemini", "Antigravity", "Ag", "antigravity"),
        new("opencode", "OpenCode Go", "Go", "opencode"),
        new("ollama", "Ollama Cloud", "Ol", "ollama")
    ];

    public static Task<ProviderReading> ReadAsync(ProviderDefinition definition) =>
        ReadAsync(definition, SelectSource(definition));

    // Devuelve el lector del proveedor sin ejecutarlo: así la elección se prueba sin lanzar los CLI reales.
    internal static Func<Task<ProviderReading>>? SelectSource(ProviderDefinition definition)
    {
        if (definition.Id == "claude") return ClaudeSource.ReadAsync;
        if (definition.Id == "codex") return CodexSource.ReadAsync;
        if (definition.Id == "gemini") return AntigravitySource.ReadAsync;
        if (definition.Id == "opencode")
            return Environment.GetEnvironmentVariable("AI_USAGE_TRAY_FAKE") == "1"
                ? () => Task.FromResult(OpenCodeSource.DemoReading(DateTimeOffset.UtcNow))
                : OpenCodeSource.ReadAsync;
        if (definition.Id == "ollama")
            return Environment.GetEnvironmentVariable("AI_USAGE_TRAY_FAKE") == "1"
                ? () => Task.FromResult(OllamaSource.DemoReading(DateTimeOffset.UtcNow))
                : OllamaSource.ReadAsync;

        return null;
    }

    internal static async Task<ProviderReading> ReadAsync(ProviderDefinition definition,
        Func<Task<ProviderReading>>? source)
    {
        try
        {
            return source is null
                ? new([], new(ErrorCode.UnrecognizedProvider))
                : await source();
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException
                                      or FormatException or ArgumentException or OverflowException)
        { return new([], new(ErrorCode.UnrecognizedProvider)); }
    }

    internal static async Task<ProviderReading> ReadAsync(ProviderDefinition definition,
        Func<ProviderDefinition, Task<ProviderReading>> source)
    {
        try { return await source(definition); }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException
                                      or FormatException or ArgumentException or OverflowException)
        { return new([], new(ErrorCode.UnrecognizedProvider)); }
    }
}
