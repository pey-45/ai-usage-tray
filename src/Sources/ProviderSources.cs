using System.Text.Json;

namespace UsageTray;

internal static class ProviderSources
{
    public static readonly ProviderDefinition[] All = [
        new("claude", "Claude", "Cl", "claude"),
        new("codex", "Codex", "Cx", "codex"),
        new("gemini", "Antigravity", "Ag", "antigravity"),
        new("opencode", "OpenCode Go", "Go", "opencode")
    ];

    public static async Task<ProviderReading> ReadAsync(ProviderDefinition definition)
    {
        try
        {
            if (definition.Id == "claude") return await ClaudeSource.ReadAsync();
            if (definition.Id == "codex") return await CodexSource.ReadAsync();
            if (definition.Id == "gemini") return await AntigravitySource.ReadAsync();
            if (definition.Id == "opencode")
            {
                if (Environment.GetEnvironmentVariable("AI_USAGE_TRAY_FAKE") == "1")
                    return OpenCodeSource.DemoReading(DateTimeOffset.UtcNow);
                return await OpenCodeSource.ReadAsync();
            }

            return new([], new(ErrorCode.UnrecognizedProvider));
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException
                                      or FormatException or ArgumentException or OverflowException)
        { return new([], new(ErrorCode.UnrecognizedProvider)); }
    }
}
