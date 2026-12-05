# Pendientes de AI Usage Tray

## Funcionalidad

- **Arreglar «Comprobar conexión» con Antigravity.** Con el proveedor `agy` se queda indefinidamente en «Comprobando» y nunca muestra el resultado.
- **Garantizar que ningún proceso interrumpe al usuario.** Verificar que ninguno de los procesos que la app invoca o crea (`claude`, `codex app-server`, `agy`, `wsl` y sus hijos, incluidos auto-updaters) abre ventanas, consolas ni roba el foco en situaciones normales. Ejemplo: jugando a pantalla completa no debe aparecer una terminal que saque al escritorio. Revisar `SilentProcessJob.ConfigureHidden` y cada `ProcessStartInfo`, y probarlo con un juego o vídeo a pantalla completa.
- **Internacionalizar la interfaz.** Como mínimo, español e inglés, según el idioma de Windows. Incluye widget, panel, Configuración, menú, notificaciones, mensajes de error y formato de fechas de reinicio.
- **Retirar el soporte de API key de OpenCode Go.** El campo para introducirla desapareció en `5ee2351`, así que solo funciona una clave guardada antes. Eliminar `AcceptsKey`, `SetKey`, `ReadKey`, `ProtectedKey`, DPAPI y `ReadOpenCodeHttpAsync` (con su `catch` duplicado), y quedarse solo con la consulta local por WSL. Ajustar el texto de ayuda y las pruebas que preparan claves cifradas.

## Simplificación del código (KISS / YAGNI)

Cambios pequeños, sin alterar el comportamiento visible ni añadir abstracciones. Ordenados por ahorro.

- **Un único modelo de lectura.** Claude (`UsageSources.cs`) y Codex (`CodexUsageSource.cs`) deben devolver `ProviderReading` usando `Providers.Percentage` (hacerlo `internal`). Eliminar `UsageReading`, `UsageWindow` y `Providers.FromWindows`. Mantener el orden Sesión/Semanal, la última ventana de cada duración en Codex y los mensajes de error actuales.
- **Matar procesos en un solo sitio.** El bloque `process.Kill(entireProcessTree: true)` con sus dos `catch` está repetido en `UsageSources.cs`, `Providers.cs`, `CodexUsageSource.cs` y `AntigravityUsageSource.cs`. Compartir solo eso en `SilentProcessJob.Kill(Process)`: cada fuente reacciona distinto al agotar el tiempo.
- **Unificar el dibujo con sombra del widget.** `DrawNumber` y `DrawTag` en `Program.cs` duplican el código: una función local con fuente, rectángulo y alineación. Conservar el desplazamiento y el ancho extra de la etiqueta, y la opacidad durante el refresco.
- **Simplificar el filtro de pantalla completa.** `IsShellOnlyClass` se comprueba dos veces. Los procesos del shell pasan a un `HashSet` con `StringComparer.OrdinalIgnoreCase`. `IsCaptureOverlay` debe seguir sin distinguir mayúsculas (un patrón `is` literal sí las distinguiría).
- **Quitar `NeedsKey`.** Es `false` en todos los proveedores. `Initials` solo se quitaría si se acepta que, sin logo, no se dibuje nada.
- **Unificar el cálculo de `Retry-After`.** Claude y OpenCode lo calculan casi igual (15 y 5 minutos por defecto). Ojo: Claude da prioridad al tiempo de espera y OpenCode a la fecha. Si se retira la API key de OpenCode, desaparece el duplicado.
- **Quitar las etiquetas antiguas del widget.** «5 horas» y «Gemini · 5 horas» en `MetricTag` y sus dos aserciones en `tests/WidgetTests.cs`. «Gemini · Sesión» y «Gemini · Semanal» siguen en uso.
- **Parámetros siempre iguales.** Fijar `claude.exe` en `CreateClaudeRefreshStartInfo`, quitar el `CancellationToken` que nadie pasa a `Providers.ReadAsync` y el segundo recorte del porcentaje en Antigravity.
- **No normalizar los avisos en cada refresco.** `UsageAlertTracker.Check` debe usar las reglas efectivas que `TrayApp` ya calcula al cargar y guardar. Mantener la migración «Gemini · X», el recorte de umbrales y la precedencia de la última regla.
- **P/Invoke duplicados.** `SetForegroundWindow`, `SetWindowPos`, `FindWindowEx`, `IsWindowVisible` y `DwmFlush` están declarados en el widget y en el panel: declararlos una sola vez.
- **Dos trazados redondeados en el panel.** Reutilizar `FillRounded` para las barras y el fondo de los botones, conservando el píxel de diferencia en los bordes.
- **Vista previa de avisos solo en Debug.** Compilar `_previewOpen` y su uso solo en Debug, manteniendo la salida temprana al pulsar una notificación con el diálogo abierto.
- **`UsageAlertNotice.ProviderId` sobra.** Solo lo lee una prueba: comprobar por `ProviderName`.
- **Redundancias menores.** Sobra el `catch` de `ObjectDisposedException` cuando ya se captura `InvalidOperationException`. La vista previa puede usar `Math.Clamp(actual, rule.Percent, 100)`. Una sola constante para el fundido de 83 ms. `now` obligatorio en `FormatReset`. Quitar `ShowItemToolTips`, que no se usa.
- **Solo 64 bits (opcional).** Si se fija `x64` en el proyecto, quitar las ramas `nint.Size == 8` y los P/Invoke `SetWindowLongW`/`GetWindowLongW` (también en `tests/WidgetTests.cs`).
