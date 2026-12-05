# AI Usage Tray

Muestra en la barra de tareas de Windows el uso de **Claude**, **Codex**, **Gemini** y **OpenCode Go**,
en un recuadro transparente a la izquierda de los iconos de la bandeja. Claude y Codex se muestran
por defecto; los demás se pueden conectar y activar desde **clic derecho → Configuración… → Proveedores**:

```
[logo Claude]  31  77
[logo Codex]   29  26
```

Las cifras son el porcentaje usado de las ventanas disponibles
(normalmente 5 h y semanal; OpenCode Go incluye también el límite mensual). Verde < 75 %, ámbar < 90 %, rojo ≥ 90 %.
El detalle se consulta al abrir el panel con un clic izquierdo.

- **Clic izquierdo:** panel con el detalle y la hora de reinicio de cada límite.
- **Doble clic** o enlace **Actualizar** del panel: refresca al momento.
- **Clic derecho:** actualizar, configuración y salir.
- **Aviso de límite:** cuando el uso de un proveedor alcanza un límite configurado
  (por defecto, semanal/mensual al 90 %), aparece un aviso junto a la barra de tareas.
  Se cierra con la **✕** o después de 30 segundos, con el temporizador en pausa mientras
  el cursor esté encima. Se repite tras el reinicio de cada límite y al hacer clic abre el panel de uso.
- Se oculta con aplicaciones a pantalla completa y si la barra está autooculta.

## De dónde salen los datos

- **Claude:** `GET https://api.anthropic.com/api/oauth/usage` con el token OAuth de Claude Code
  (`%USERPROFILE%\.claude\.credentials.json`). La app nunca escribe ese fichero: si el token ha caducado
  ejecuta `claude auth status`, que lo renueva. El endpoint **no es oficial** y puede cambiar; limita las
  peticiones, así que se consulta cada 5 min (hasta 15 min si devuelve error).
- **Codex:** consulta cada minuto `account/rateLimits/read` del App Server oficial, que obtiene los
  límites actuales del servidor. Requiere Codex Desktop o Codex CLI con sesión de ChatGPT iniciada;
  no necesita conversaciones recientes ni lee sus archivos. Se usa `codex.exe` del PATH, de las
  ubicaciones habituales de instalación o del paquete de Codex Desktop. Las ventanas se identifican
  por su duración (5 horas y 7 días), incluso si el servidor devuelve solo una de ellas.
  El panel indica cuándo se consultó cada proveedor, no la última vez que lo usaste.
- **OpenCode Go:** `GET /api/experimental/usage/limits` de la API local de OpenCode, ejecutada a
  través de WSL (`wsl.exe -d Ubuntu -- .../opencode api GET ...`). OpenCode resuelve y refresca el
  token OAuth por su cuenta. Si ya hay una clave de Go guardada, se conserva y se sigue usando
  el endpoint oficial (`https://opencode.ai/inference/go/v1/usage`).
  Muestra las ventanas de 5 horas, semanal y mensual tanto en el widget como en el panel.
  Requiere WSL en marcha con OpenCode instalado y sesión iniciada.
  [Documentación del endpoint](https://opencode.ai/docs/console/go/#usage).
- **Logos:** se incluyen como recursos del ejecutable, con variantes para los temas claro y oscuro.
  No requieren instalar las aplicaciones de escritorio de Claude o Codex. Su procedencia figura en `assets/README.md`.
  Gemini y OpenCode Go también incluyen sus logos para ambos temas.

## Elegir y conectar proveedores

Abre **Configuración… → Proveedores**. Marca los servicios que quieras mostrar y usa
**Subir / Bajar** para cambiar el orden. La columna **Estado** indica si cada proveedor está
**Conectado** o **No conectado**. Selecciona un proveedor y usa el enlace **Comprobar conexión**:
a su derecha aparece **Conectado** o **No conectado** con el motivo del error.
**Guardar** aplica los cambios y **Cancelar** los descarta.

Debajo de la lista, en **Avisos de \<proveedor\>**, activa **Recibir avisos** para el proveedor
seleccionado y elige qué límites avisan. Claude, Codex y Gemini
ofrecen **Sesión** y **Semanal**. OpenCode Go también ofrece **Mensual**. Los avisos de Gemini
corresponden a las cuotas de sus propios modelos. Cada límite tiene un umbral del 1 al 100 %,
con un 90 % inicial. Todos los límites empiezan activos.
La columna **Avisos** resume los límites activos, por ejemplo, **S 90% · W 90% · M 90%**.
Las compilaciones Debug incluyen **Probar aviso** para el proveedor seleccionado.

En **Apariencia** puedes elegir un tema claro, oscuro o el predeterminado de Windows para el widget
y el panel de uso. En **Distribución del widget** puedes elegir **Una fila** (predeterminada) o
**Dos filas**, como en la versión 1.1.0. En dos filas, los proveedores se colocan de arriba
abajo en cada columna.
En **Otras opciones** puedes cambiar si la aplicación arranca al iniciar sesión en Windows.

El widget muestra cada servicio con su logo y sus métricas. El panel de detalle tiene
desplazamiento para mostrar todas las métricas. Si ocultas todos los proveedores, queda un icono
en la bandeja; su menú y el doble clic permiten volver a abrir la configuración.

Las preferencias se guardan en `%LOCALAPPDATA%\AI Usage Tray\settings.json`. La aplicación usa las
sesiones iniciadas en Claude Code, Codex, Antigravity y OpenCode, y conserva las claves de Go ya
guardadas y cifradas.

Solo se consultan los proveedores activados. Claude y OpenCode Go se consultan cada 5 minutos y los
demás cada minuto. Los errores aumentan la espera hasta 15 minutos. Si falla una consulta, se conserva el último dato válido en gris y el panel
muestra el error y la hora de ese dato.

## Modo demo

Cierra la instancia que esté abierta y ejecuta este comando en PowerShell desde el directorio del proyecto:

```powershell
$env:AI_USAGE_TRAY_FAKE = '1'; dotnet run --project .
```

Activa OpenCode Go en **Configuración… → Proveedores** para mostrar datos
marcados como **demo**, sin clave ni peticiones a ese servicio. Claude y Codex siguen usando datos
reales. Para volver al modo normal, cierra la aplicación y ejecuta `Remove-Item Env:AI_USAGE_TRAY_FAKE`
en la misma sesión de PowerShell antes de volver a iniciarla.

Para ver una muestra del aviso de límite sin esperar a que OpenCode Go llegue al umbral:

```powershell
.\UsageTray.exe --demo-alert
```

También se puede probar desde el código con `dotnet run --project . -- --demo-alert`. El aviso se
cierra con la **✕** o después de 30 segundos, con pausa mientras el cursor esté encima.

## Instalación

Descarga y ejecuta el archivo `AI-Usage-Tray-<versión>-Setup.exe` de la release que quieras instalar.
El instalador coloca la aplicación en `%LOCALAPPDATA%\Programs\AI Usage Tray`,
crea un acceso en el menú Inicio y no requiere permisos de administrador ni instalar .NET.
La opción **Arrancar con Windows** está marcada por defecto y se puede desmarcar durante
la instalación o cambiar después desde el menú de la aplicación.

Para actualizar, cierra la aplicación y ejecuta el nuevo instalador. Conserva la carpeta
y las opciones elegidas en la instalación anterior. Puedes desinstalarla desde la configuración
de aplicaciones de Windows; también se elimina la entrada de inicio automático.

## Generar el instalador

En PowerShell, con el SDK de .NET 10 instalado:

```powershell
.\build-installer.ps1 -Version 1.1.0
```

El script publica la aplicación con .NET incluido y genera
`artifacts\installer\AI-Usage-Tray-1.1.0-Setup.exe`, listo para adjuntar a una release.
Si no encuentra `ISCC.exe` en el PATH, descarga una copia portable de Inno Setup 6.7.4
en `.tools` y verifica su firma antes de ejecutarla. También puedes indicar un compilador
existente con `-IsccPath 'C:\ruta\ISCC.exe'`.

## Requisitos y compilación manual

Windows 10/11, .NET 10 (SDK para compilar, runtime de escritorio para ejecutar la compilación manual).
Solo necesitas las sesiones locales de los proveedores que actives.

```powershell
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

El ejecutable queda en `bin\Release\net10.0-windows\win-x64\publish\UsageTray.exe`.

`docs/` contiene las instrucciones con las que se fue construyendo la app.

## Comprobaciones

```powershell
dotnet run --project tests/CodexUsageSource.Tests.csproj -c Release
# Consulta real de los límites con la sesión local de Codex:
dotnet run --project tests/CodexUsageSource.Tests.csproj -- --live
# Renderizar las ventanas con datos de ejemplo y comprobar la edición de preferencias:
dotnet run --project tests/CodexUsageSource.Tests.csproj -- --preview artifacts/ui-preview
```

Las pruebas cubren el protocolo de Codex, los formatos de Go y Gemini, respuestas HTTP de error,
`Retry-After`, persistencia, reglas de avisos, orden, proveedores ocultos y cifrado de credenciales.
No necesitan claves reales. La opción `--live` consulta solo Codex.
