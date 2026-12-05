# AI Usage Tray — guía para agentes

App de bandeja de Windows (C#, WinForms, `net10.0-windows10.0.17763.0`) que muestra el uso de
Claude, Codex, Antigravity (`agy`) y OpenCode Go en un widget sobre la barra de tareas y en un panel emergente.

- Reglas de diseño: `docs/INSTRUCCIONES.md` (simple, sin interfaces ni DI, textos de UI en español,
  nunca registrar tokens ni claves). Única dependencia NuGet: `Microsoft.Toolkit.Uwp.Notifications`.
- Tareas abiertas y hechas: `docs/Pendientes.md`.
- Compilar: `dotnet build UsageTray.csproj -c Release`.
- Pruebas: `dotnet run --project tests/CodexUsageSource.Tests.csproj` (enlaza los `.cs` de la raíz).
- No tocar `assets/`, `installer/` ni `build-installer.ps1` sin que se pida.

## Mapa del código

- `UsageTray.csproj`: WinExe, recursos incrustados (`assets/*.ico|png`); excluye `tests/` y `artifacts/`.
- `Program.cs`: `Program.Main` (mutex, `--demo-alert`, `--unregister-notifications`), `TrayApp`
  (bandeja, menú, temporizadores, refresco, avisos), `TrayContextMenu` y `UsageWidget` (ventana Win32
  transparente sobre la barra, dibujada con GDI+, con resaltado/fundido y ocultación a pantalla completa).
- `ProviderPanel.cs`: panel emergente estilo flyout de Windows 11, creado una sola vez y dibujado en un
  único control (tarjetas, porcentajes, reinicios, errores, barras, pie, desplazamiento y animación).
- `ConfigurationForm.cs`: proveedores (activar, ordenar, comprobar conexión, avisos por límite), tema,
  distribución del widget e inicio con Windows.
- `Providers.cs`: `ProviderDefinition`, `UsageMetric`, `ProviderReading`, `ProviderState`,
  `ProviderQueries` (evita consultas simultáneas, respeta `RetryAt`), preferencias y su persistencia
  (`ProviderSettings`), enrutado `Providers.ReadAsync` y lectura de OpenCode Go (local por WSL o API key).
- `UsageSources.cs`: Claude (credenciales de `~/.claude`, renovación con `claude`, API de uso OAuth).
- `CodexUsageSource.cs`: localiza Codex y lee los límites por JSON-RPC con `codex app-server`.
- `AntigravityUsageSource.cs`: ejecuta `agy`, lee su JSON y produce métricas «Gemini · …».
  El Id persistido sigue siendo `gemini`; los logos son `antigravity-*` (`IconPrefix`).
- `UsageAlerts.cs`: catálogo de límites por proveedor, reglas efectivas y `UsageAlertTracker`
  (avisa una vez por límite hasta su reinicio).
- `UsageNotifier.cs`: notificación nativa de Windows, su activación (abre el panel) y desregistro.
- `SilentProcessJob.cs`: oculta los procesos hijos y los agrupa en un Job Object para que mueran con la app.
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
