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

internal static class MetricWindow
{
    public const string Session = "session";
    public const string Weekly = "weekly";
    public const string Monthly = "monthly";
    public const string PartnerSession = "partner-session";
    public const string PartnerWeekly = "partner-weekly";
}

internal static class SourceKey
{
    public const string Provider = "provider";
    public const string Claude = "claude";
    public const string ClaudeCode = "claude-code";
    public const string Codex = "codex";
    public const string Agy = "agy";
    public const string Antigravity = "antigravity";
    public const string OpenCodeWindows = "opencode-windows";
    public const string OpenCodeWsl = "opencode-wsl";
    public const string OpenCodeGo = "opencode-go";
}

internal static class ErrorCode
{
    public const string Limited = "limited";
    public const string InProgress = "in-progress";
    public const string UnrecognizedProvider = "unrecognized-provider";
    public const string NotInstalled = "not-installed";
    public const string AntigravityNotInstalled = "antigravity-not-installed";
    public const string CannotRun = "cannot-run";
    public const string Timeout = "timeout";
    public const string NoLimits = "no-limits";
    public const string Unrecognized = "unrecognized";
    public const string OpenCodeNotInstalledWsl = "opencode-not-installed-wsl";
    public const string OpenCodeNotInstalled = "opencode-not-installed";
    public const string OpenCodeNoLimits = "opencode-no-limits";
    public const string UnknownProvider = "unknown-provider";
    public const string SessionExpired = "session-expired";
    public const string SessionNotStarted = "session-not-started";
    public const string NoPermissionRead = "no-permission-read";
    public const string CredentialsLocked = "credentials-locked";
    public const string ServerTimeout = "server-timeout";
    public const string HttpError = "http-error";
    public const string NoConnection = "no-connection";
    public const string NoPermission = "no-permission";
    public const string ConnectionClosed = "connection-closed";
    public const string QueryRejected = "query-rejected";
    public const string CodexNoLimits = "codex-no-limits";
    public const string ApiKeyMode = "api-key-mode";
    public const string NoQuotas = "no-quotas";
    public const string Network = "network";
    public const string ProcessError = "process-error";
    public const string UnsupportedUsage = "unsupported-usage";
    public const string CheckFailed = "check-failed";
    public const string Unknown = "unknown";
}

// Error propio con clave e identidad estables: el texto se compone al mostrarlo, nunca al leerlo.
internal sealed record ProviderError(string Code, string? Source = null, int? Status = null,
    DateTimeOffset? RetryAt = null)
{
    [JsonIgnore]
    public string Message => Texts.Describe(this);
}

internal static class Texts
{
    private static string L(string spanish, string english) => Localization.IsSpanish ? spanish : english;

    private static string F(string spanish, string english, params object?[] arguments) =>
        string.Format(Localization.Culture, L(spanish, english), arguments);

    public const string AppName = "AI Usage Tray";

    public static string Demo => L("(demo)", "(demo)");
    public static string Connected => L("Conectado", "Connected");
    public static string NotConnected => L("No conectado", "Not connected");
    public static string QueryInProgress => L("Consulta en curso", "Query in progress");
    public static string RefreshNow => L("Actualizar ahora", "Refresh now");
    public static string SettingsMenu => L("Configuración…", "Settings…");
    public static string Exit => L("Salir", "Exit");
    public static string SettingsTitle => L("Configuración · AI Usage Tray", "Settings · AI Usage Tray");
    public static string ProvidersTab => L("Proveedores", "Providers");
    public static string AppearanceTab => L("Apariencia", "Appearance");
    public static string OtherOptionsTab => L("Otras opciones", "Other options");
    public static string SettingsSections => L("Secciones de configuración", "Settings sections");
    public static string ProvidersHelp => L(
        "Marca los servicios que quieres mostrar y ordénalos con Subir / Bajar.",
        "Select the services to show and reorder them with Move up / Move down.");
    public static string ServiceColumn => L("Servicio", "Service");
    public static string StatusColumn => L("Estado", "Status");
    public static string AlertsColumn => L("Avisos", "Alerts");
    public static string MoveUp => L("Subir", "Move up");
    public static string MoveDown => L("Bajar", "Move down");
    public static string CheckConnection => L("Comprobar conexión", "Check connection");
    public static string ReceiveAlerts => L("Recibir avisos", "Receive alerts");
    public static string TestAlert => L("Probar aviso", "Test alert");
    public static string Cancel => L("Cancelar", "Cancel");
    public static string Save => L("Guardar", "Save");
    public static string Theme => L("Tema", "Theme");
    public static string WindowsDefault => L("Predeterminado de Windows", "Windows default");
    public static string Light => L("Claro", "Light");
    public static string Dark => L("Oscuro", "Dark");
    public static string WidgetLayout => L("Distribución del widget", "Widget layout");
    public static string OneRow => L("Una fila", "One row");
    public static string TwoRows => L("Dos filas", "Two rows");
    public static string StartWithWindows => L("Arrancar con Windows", "Start with Windows");
    public static string Language => L("Idioma", "Language");
    public static string SaveFailed => L(
        "No se pudo guardar la configuración. Comprueba los permisos de tu cuenta de Windows.",
        "Could not save settings. Check the permissions of your Windows account.");
    public static string LoadFailed => L(
        "No se pudo leer la configuración. Se usarán los valores predeterminados. El archivo se conserva hasta que guardes cambios.",
        "Could not read settings. Default values will be used. The file is kept until you save changes.");
    public static string StartupSettingsFailed => L(
        "No se pudo abrir la configuración de inicio de Windows.",
        "Could not open Windows startup settings.");
    public static string CheckFailed => L("No se pudo comprobar la conexión", "Could not check the connection");
    public static string Checking => L("Comprobando…", "Checking…");
    public static string PanelAccessibleName => L("Panel de uso de IA", "AI usage panel");
    public static string Refresh => L("Actualizar", "Refresh");
    public static string Refreshing => L("Actualizando…", "Refreshing…");
    public static string PanelSettings => L("Configuración…", "Settings…");
    public static string WaitingFirstQuery => L("Esperando la primera consulta…", "Waiting for the first query…");
    public static string Reset => L("Reinicio", "Resets");
    public static string Tomorrow => L("mañana", "tomorrow");
    public static string AlertsSingleTitle(string provider) =>
        F("{0}: cerca del límite", "{0}: near the limit", provider);
    public static string AlertsSeveralTitle => L("Cerca del límite de uso", "Near the usage limit");
    public static string AlertsFor(string provider) => F("Avisos de {0}", "Alerts for {0}", provider);
    public static string ThresholdFor(string label) => F("Umbral de {0}", "Threshold for {0}", label);
    public static string NotConnectedWith(string detail) => F("No conectado: {0}", "Not connected: {0}", detail);
    public static string DisabledSummary => "—";

    public static string Window(string window) => window switch
    {
        MetricWindow.Session => L("Sesión", "Session"),
        MetricWindow.Weekly => L("Semanal", "Weekly"),
        MetricWindow.Monthly => L("Mensual", "Monthly"),
        MetricWindow.PartnerSession => L("Claude y GPT · Sesión", "Claude and GPT · Session"),
        MetricWindow.PartnerWeekly => L("Claude y GPT · Semanal", "Claude and GPT · Weekly"),
        _ => window
    };

    // Abreviatura corta compartida por el widget y el resumen de Configuración.
    public static string WindowTag(string window) => window switch
    {
        MetricWindow.Session => "S",
        MetricWindow.Weekly => L("7d", "W"),
        MetricWindow.Monthly => "M",
        _ => ""
    };

    public static string MetricLabel(string? labelKey) => labelKey switch
    {
        "gemini-session" => $"Gemini · {Window(MetricWindow.Session)}",
        "gemini-weekly" => $"Gemini · {Window(MetricWindow.Weekly)}",
        null => "",
        _ => Window(labelKey)
    };

    public static string Source(string? key) => key switch
    {
        SourceKey.Provider => L("el proveedor", "the provider"),
        SourceKey.Claude => "Claude",
        SourceKey.ClaudeCode => "Claude Code",
        SourceKey.Codex => "Codex",
        SourceKey.Agy => "agy",
        SourceKey.Antigravity => "Antigravity",
        SourceKey.OpenCodeWindows => L("OpenCode en Windows", "OpenCode on Windows"),
        SourceKey.OpenCodeWsl => L("OpenCode en WSL", "OpenCode on WSL"),
        SourceKey.OpenCodeGo => "OpenCode Go",
        null => L("el proveedor", "the provider"),
        _ => key
    };

    public static string FormatReset(DateTimeOffset resetAt, DateTimeOffset? now = null)
    {
        var target = resetAt.ToLocalTime();
        var today = (now ?? DateTimeOffset.Now).ToLocalTime().Date;
        string time = FormatTime(target.DateTime);
        if (target.Date == today)
            return $"{Reset} {time}";
        if (target.Date == today.AddDays(1))
            return $"{Reset} {Tomorrow} {time}";
        string day = Localization.Culture.DateTimeFormat.GetAbbreviatedDayName(target.DayOfWeek).TrimEnd('.');
        return $"{Reset} {day} {FormatDate(target.DateTime, today.Year)} {time}";
    }

    public static string Limited(string source, DateTimeOffset retryAt, DateTimeOffset? now = null)
    {
        var target = retryAt.ToLocalTime();
        var today = (now ?? DateTimeOffset.Now).ToLocalTime().Date;
        string time = FormatTime(target.DateTime);
        string moment = target.Date == today
            ? F("las {0}", "{0}", time)
            : target.Date == today.AddDays(1)
                ? F("mañana a las {0}", "tomorrow at {0}", time)
                : F("el {0} a las {1}", "{0} at {1}", FormatDate(target.DateTime, today.Year), time);
        return F("{0} limitó las consultas hasta {1}", "{0} limited queries until {1}", source, moment);
    }

    private static string FormatTime(DateTime target)
    {
        string pattern = Localization.IsSpanish ? "HH:mm" : "h:mm tt";
        return target.ToString(pattern, Localization.Culture);
    }

    private static string FormatDate(DateTime target, int currentYear)
    {
        string pattern = Localization.IsSpanish
            ? target.Year == currentYear ? "dd/MM" : "dd/MM/yyyy"
            : target.Year == currentYear ? "M/d" : "M/d/yyyy";
        return target.ToString(pattern, Localization.Culture);
    }

    public static string Describe(ProviderError error, DateTimeOffset? now = null) => error.Code switch
    {
        ErrorCode.Limited => Limited(Source(error.Source), error.RetryAt ?? now ?? DateTimeOffset.Now, now),
        ErrorCode.InProgress => QueryInProgress,
        ErrorCode.UnrecognizedProvider => L("Respuesta del proveedor no reconocida",
            "Provider response was not recognized"),
        ErrorCode.NotInstalled => F("{0} no está instalado", "{0} is not installed",
            Source(error.Source)),
        ErrorCode.AntigravityNotInstalled => L("Antigravity CLI (agy) no está instalado",
            "Antigravity CLI (agy) is not installed"),
        ErrorCode.CannotRun => F("No se pudo ejecutar {0}", "Could not run {0}", Source(error.Source)),
        ErrorCode.Timeout => F("{0} no respondió a tiempo", "{0} did not respond in time", Source(error.Source)),
        ErrorCode.NoLimits => F("{0} no devolvió los límites", "{0} did not return limits", Source(error.Source)),
        ErrorCode.Unrecognized => F("Respuesta de {0} no reconocida", "{0} response was not recognized",
            Source(error.Source)),
        ErrorCode.OpenCodeNotInstalledWsl => L("OpenCode no está instalado en WSL",
            "OpenCode is not installed in WSL"),
        ErrorCode.OpenCodeNotInstalled => L("OpenCode no está instalado en Windows ni en WSL",
            "OpenCode is not installed in Windows or WSL"),
        ErrorCode.OpenCodeNoLimits => L("OpenCode Go no devolvió límites", "OpenCode Go did not return limits"),
        ErrorCode.UnknownProvider => L("Proveedor desconocido", "Unknown provider"),
        ErrorCode.SessionExpired => L("Sesión de Claude Code caducada", "Claude Code session expired"),
        ErrorCode.SessionNotStarted => F("Sesión de {0} no iniciada", "{0} session not started",
            Source(error.Source)),
        ErrorCode.NoPermissionRead => L("Sin permiso para leer las credenciales de Claude Code",
            "No permission to read Claude Code credentials"),
        ErrorCode.CredentialsLocked => L("Las credenciales de Claude Code están bloqueadas por otro programa",
            "Claude Code credentials are locked by another program"),
        ErrorCode.ServerTimeout => L("El servidor de Claude no respondió a tiempo",
            "The Claude server did not respond in time"),
        ErrorCode.HttpError => F("Error del servidor de Claude (HTTP {0})", "Claude server error (HTTP {0})",
            error.Status ?? 0),
        ErrorCode.NoConnection => L("Sin conexión con el servidor de Claude",
            "No connection to the Claude server"),
        ErrorCode.NoPermission => F("Sin permiso para ejecutar {0}", "No permission to run {0}",
            Source(error.Source)),
        ErrorCode.ConnectionClosed => F("{0} cerró la conexión", "{0} closed the connection",
            Source(error.Source)),
        ErrorCode.QueryRejected => F("{0} rechazó la consulta de límites", "{0} rejected the limits query",
            Source(error.Source)),
        ErrorCode.CodexNoLimits => L("Codex no informa de límites de 5 h ni semanales",
            "Codex does not report 5-hour or weekly limits"),
        ErrorCode.ApiKeyMode => L("agy usa una API key, que no informa de cuotas",
            "agy uses an API key, which does not report quotas"),
        ErrorCode.NoQuotas => F("{0} no devolvió cuotas", "{0} did not return quotas", Source(error.Source)),
        ErrorCode.Network => L("Sin conexión con Antigravity", "No connection to Antigravity"),
        ErrorCode.ProcessError => L("agy terminó con un error", "agy ended with an error"),
        ErrorCode.UnsupportedUsage => L("Esta versión de agy no admite /usage",
            "This agy version does not support /usage"),
        ErrorCode.CheckFailed => CheckFailed,
        _ => L("Error desconocido", "Unknown error")
    };
}
