# Pendientes de AI Usage Tray

## Funcionalidad

- **Completar la verificación de consultas en segundo plano.** Todos los CLI ya arrancan sin consola, en un escritorio inactivo y con bloqueo de procesos hijos de Windows desde su creación. Tres rondas con vídeo a pantalla completa registraron cero ventanas visibles nuevas y cero cambios de foco. Falta repetir con una sesión iniciada en Antigravity y con OpenCode Go instalado en Ubuntu bajo WSL.

## Simplificación del código (KISS / YAGNI)

Cambios pequeños, sin alterar el comportamiento visible ni añadir abstracciones.

- **`ShowItemToolTips` sin textos.** En `ConfigurationForm` no hay ningún `ToolTipText`; antes de quitarlo, comprobar que no muestra el texto recortado de las columnas estrechas.
- **Solo 64 bits (opcional).** El instalador ya publica `win-x64`. Si se fija `x64` en el proyecto, quitar las ramas `nint.Size == 8` y los P/Invoke `SetWindowLongW`/`GetWindowLongW` (también en `tests/WidgetTests.cs`).
