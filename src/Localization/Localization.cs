using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsageTray;

[JsonConverter(typeof(AppLanguageJsonConverter))]
internal enum AppLanguage { English, Spanish }

internal sealed class AppLanguageJsonConverter : JsonConverter<AppLanguage>
{
    public override AppLanguage Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value))
            return value switch { 1 => AppLanguage.Spanish, 2 => AppLanguage.English, _ => Localization.Detect() };
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return Localization.Detect();
        }
        return Parse(reader.GetString());
    }

    public override void Write(Utf8JsonWriter writer, AppLanguage value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value == AppLanguage.Spanish ? "Spanish" : "English");

    private static AppLanguage Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "spanish" or "es" or "español" => AppLanguage.Spanish,
        "english" or "en" or "inglés" => AppLanguage.English,
        _ => Localization.Detect()
    };
}

internal static class Localization
{
    public static AppLanguage Language { get; private set; }
    public static bool IsSpanish => Language == AppLanguage.Spanish;
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");

    static Localization() => SetLanguage(Detect());

    // Idioma inicial: español para cualquier cultura de interfaz es-*, inglés en el resto.
    public static AppLanguage Detect(CultureInfo? uiCulture = null) =>
        (uiCulture ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName.Equals("es", StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.Spanish : AppLanguage.English;

    public static void SetLanguage(AppLanguage language)
    {
        Language = language;
        Culture = CultureInfo.GetCultureInfo(IsSpanish ? "es-ES" : "en-US");
    }
}
