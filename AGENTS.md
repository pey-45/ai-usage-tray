# AI Usage Tray — guía para agentes

App de bandeja de Windows (C#, WinForms, `net10.0-windows10.0.17763.0`) que muestra el uso de
Claude, Codex, Antigravity (`agy`), OpenCode Go y Ollama Cloud en un widget sobre la barra de tareas y en un panel emergente.

- Reglas de diseño: `docs/INSTRUCCIONES.md` (simple, sin interfaces ni DI, textos de UI en español,
  nunca registrar tokens ni claves). Única dependencia NuGet: `Microsoft.Toolkit.Uwp.Notifications`.
- Tareas abiertas y hechas: `docs/Pendientes.md`.
- Compilar: `dotnet build UsageTray.csproj -c Release`.
- Pruebas: `dotnet run -c Release --project tests/CodexUsageSource.Tests.csproj` (enlaza los `.cs` de
  `src/` salvo `App`, `UI/Widget/UsageWidget.cs` y `UsageNotifier`).
- No tocar `assets/`, `installer/` ni `build-installer.ps1` sin que se pida.

## Mapa del código

- `UsageTray.csproj`: WinExe, recursos incrustados (`assets/*.ico|png`); excluye `tests/` y `artifacts/`.
- `src/App/Program.cs`: `Program.Main` (mutex, `--demo-alert`, `--unregister-notifications`).
- `src/App/TrayApp.cs`: `TrayApp` (bandeja, menú, temporizadores, refresco, avisos) y `CurrentWidgetState`.
- `src/App/TrayContextMenu.cs`: `TrayContextMenu`, el menú emergente que no aparece en la barra ni en Alt+Tab.
- `src/UI/Widget/UsageWidget.cs`: ventana Win32 transparente sobre la barra, dibujada con GDI+, con
  resaltado/fundido.
- `src/UI/Widget/WidgetState.cs`: `WidgetState`, lo que el widget necesita saber de la bandeja (se pide en cada uso).
- `src/UI/Widget/TaskbarWatcher.cs`: `TaskbarWatcher` (pantalla completa, tema de la barra y orden Z del widget).
- `src/UI/Widget/HideDelay.cs`: `HideDelay`, la confirmación de 500 ms antes de ocultar por pantalla completa
  o barra autooculta.
- `src/UI/Widget/WidgetGeometry.cs`: medidas del widget (fuentes, logo y columnas) para el DPI y la altura actuales.
- `src/UI/Widget/WidgetPainter.cs`: dibujo del contenido del widget (fondo/resaltado con `PaintBackground`, filas
  con `PaintRow` y texto con `DrawText`).
- `src/UI/Widget/LayeredWindow.cs`: presenta el dibujo en la ventana por capas mediante un DIB (Win32/GDI).
- `src/UI/Panel/ProviderPanel.cs`: panel emergente estilo flyout de Windows 11, creado una sola vez y dibujado en un
  único control (tarjetas, porcentajes, reinicios, errores, barras, pie, desplazamiento y animación). Se reparte en
  `ProviderPanel.Layout.cs` (contenido, medidas y pie) y `ProviderPanel.Paint.cs` (dibujo y animación del pie).
- `src/UI/Settings/ConfigurationForm.cs`: proveedores (activar, ordenar, comprobar conexión, avisos por límite), tema,
  distribución del widget e inicio con Windows.
- `src/UI/Settings/AlertLimitsEditor.cs`: `AlertLimitsEditor`, editor de avisos por límite del proveedor seleccionado.
- `src/Model/UsageModels.cs`: `ProviderDefinition`, `UsageMetric` (con `Percentage`), `ProviderReading`,
  `MetricWindow`, `SourceKey`, `ErrorCode` y `ProviderError`.
- `src/Model/ProviderState.cs`: `ProviderState` y `ProviderQueries` (evita consultas simultáneas, respeta `RetryAt`).
- `src/Settings/Preferences.cs`: `ProviderPreference`, `WidgetLayout` y `TrayPreferences`.
- `src/Settings/ReadingCache.cs`: `SavedReading` y `ReadingCache` (último dato válido para el arranque).
- `src/Settings/SettingsStore.cs`: persistencia y migración de preferencias.
- `src/Sources/ProviderSources.cs`: `ProviderSources.All` y enrutado `ReadAsync` (incluido el modo demo).
- `src/Sources/ClaudeSource.cs`: Claude (credenciales de `~/.claude`, renovación con `claude`, API de uso OAuth).
- `src/Sources/CodexSource.cs`: localiza Codex y lee los límites por JSON-RPC con `codex app-server`.
- `src/Sources/AntigravitySource.cs`: ejecuta `agy`, lee su JSON y produce métricas «Gemini · …».
  El Id persistido sigue siendo `gemini`; los logos son `antigravity-*` (`IconPrefix`).
- `src/Sources/OpenCodeSource.cs`: lectura de OpenCode Go (local en Windows o WSL).
- `src/Sources/OllamaSource.cs`: lectura de Ollama Cloud con la sesión local de Ollama
  (`GET http://localhost:11434/api/balance`, Ollama 0.40.1+); plan antiguo (sesión y semanal) y plan de
  créditos (mensual).
- `src/Sources/SilentProcessJob.cs`: oculta los procesos hijos y los agrupa en un Job Object para que mueran con la app;
  `RunToEndAsync` cierra la entrada, vacía las dos tuberías y espera con plazo.
- `src/Alerts/AlertRuleCatalog.cs`: `AlertRule` y catálogo de límites por proveedor.
- `src/Alerts/UsageAlertTracker.cs`: `UsageAlertDetail`, `UsageAlertNotice` y `UsageAlertTracker`
  (avisa una vez por límite hasta su reinicio).
- `src/Alerts/UsageAlertText.cs`: composición del texto de las notificaciones.
- `src/Alerts/UsageNotifier.cs`: notificación nativa de Windows, su activación (abre el panel) y desregistro.
- `src/Localization/Localization.cs`: `AppLanguage`, `AppLanguageJsonConverter` y `Localization`.
- `src/Localization/Texts.cs`: `Texts` (textos de la interfaz en español e inglés).
- `src/Native/NativeMethods.cs`: P/Invoke y constantes compartidos por el panel y el widget.
- `tests/`: `Program.cs` (lanzador y pruebas de Codex), `ProviderTests.cs` (modelos, configuración,
  parsers, avisos, panel), `WidgetTests.cs` (visibilidad, filtros de ventanas, orden Z, etiquetas).

## Flujo

1. `Main` inicializa WinForms, atiende los argumentos especiales, obtiene el mutex y arranca `TrayApp`.
2. `TrayApp` carga preferencias, crea `ProviderState`, widget, panel, menú y temporizadores.
3. `RefreshAllAsync` pide a cada `ProviderState` que consulte si le toca; `Providers.ReadAsync` enruta
   a la fuente. Claude y Codex devuelven `UsageReading`, que `Providers.FromWindows` convierte en
   `ProviderReading`; Antigravity y OpenCode producen `ProviderReading` directamente.
4. `UpdateDisplay` actualiza widget y panel y evalúa los avisos (`UsageAlertTracker.Check`), que se
   muestran con `UsageNotifier`.
5. La configuración guarda proveedores, orden, avisos, tema y distribución del widget.
