# AI Usage Tray

Muestra en la barra de tareas de Windows el uso de **Claude**, **Codex**, **OpenCode Go**, **OpenRouter** y **Ollama Cloud**,
en un recuadro transparente a la izquierda de los iconos de la bandeja. Claude y Codex se muestran
por defecto; los demás se pueden conectar y activar desde **clic derecho → Configuración… → Proveedores**:

```
[logo Claude]  31  77
[logo Codex]   29  26
```

Para Claude, Codex y OpenCode Go, las dos cifras son el porcentaje usado de las ventanas disponibles
(normalmente 5 h y semanal). Verde < 75 %, ámbar < 90 %, rojo ≥ 90 %.
Para OpenRouter, son el gasto mensual y el presupuesto restante de la clave, en USD.
El nombre de cada métrica se ve al pasar el ratón y en el panel de detalle.

- **Clic izquierdo:** panel con el detalle y la hora de reinicio de cada límite.
- **Doble clic** o enlace **Actualizar** del panel: refresca al momento.
- **Clic derecho:** actualizar, configuración y salir.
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
- **OpenCode Go:** `GET https://opencode.ai/inference/go/v1/usage` con una API key de Go.
  El widget muestra las primeras dos ventanas disponibles y el panel incluye también el límite mensual.
  Requiere una suscripción Go; instalar el cliente OpenCode no implica tener este plan.
  [Documentación del endpoint](https://opencode.ai/docs/console/go/#usage).
- **OpenRouter:** `GET https://openrouter.ai/api/v1/key` con la clave que quieres supervisar.
  Muestra `usage_monthly` y `limit_remaining`. El presupuesto corresponde a esa clave y a su periodo
  configurado; no equivale al saldo global ni necesariamente al presupuesto mensual.
  Una clave sin presupuesto configurado muestra «Sin límite».
  [Documentación del endpoint](https://openrouter.ai/docs/api/api-reference/api-keys/get-current-api-key).
- **Ollama Cloud:** `GET https://ollama.com/api/balance` con una API key de
  `https://ollama.com/settings/keys`. Muestra los créditos incluidos restantes y los comprados,
  en USD. El panel añade el porcentaje consumido y el reinicio del periodo. Los planes antiguos
  muestran sus límites de sesión y semanales, convertidos de porcentaje restante a usado.
  No necesita instalar Ollama local. [Documentación del endpoint](https://docs.ollama.com/api/balance).
- **Logos:** se incluyen como recursos del ejecutable, con variantes para los temas claro y oscuro.
  No requieren instalar las aplicaciones de escritorio de Claude o Codex. Su procedencia figura en `assets/README.md`.
  OpenCode Go, OpenRouter y Ollama Cloud también incluyen sus logos oficiales para ambos temas.

## Elegir y conectar proveedores

Abre **Configuración… → Proveedores**. Marca los servicios que quieras mostrar y usa **Subir / Bajar**
para cambiar el orden. Selecciona OpenCode Go, OpenRouter u Ollama Cloud, introduce la API key y pulsa
**Comprobar conexión**. **Guardar** aplica los cambios; **Cancelar** los descarta.
Vaciar la API key y guardar elimina la credencial de ese proveedor.

En **Apariencia** puedes elegir un tema claro, oscuro o el predeterminado de Windows para el widget
y el panel de uso. En **Otras opciones** puedes cambiar si la aplicación arranca al iniciar sesión en Windows.

El widget distribuye los servicios en columnas de hasta dos filas. El panel de detalle tiene
desplazamiento para mostrar todas las métricas. Si ocultas todos los proveedores, queda un icono
en la bandeja; su menú y el doble clic permiten volver a abrir la configuración.

Las preferencias se guardan en `%LOCALAPPDATA%\AI Usage Tray\settings.json` y las API keys se cifran
con DPAPI para el usuario actual de Windows. No se guardan en texto plano ni se envían a un servidor
intermedio: cada clave solo se envía a su proveedor. Si copias la configuración a otro usuario o equipo,
deberás introducirlas otra vez. La desinstalación conserva las preferencias.

Solo se consultan los proveedores activados. Claude se consulta cada 5 minutos y los demás cada minuto.
Los errores aumentan la espera hasta 15 minutos y las respuestas `Retry-After` se respetan también al
actualizar manualmente. Si falla una consulta, se conserva el último dato válido en gris y el panel
muestra el error y la hora de ese dato.

## Modo demo

Cierra la instancia que esté abierta y ejecuta este comando en PowerShell desde el directorio del proyecto:

```powershell
$env:AI_USAGE_TRAY_FAKE = '1'; dotnet run --project .
```

Activa OpenCode Go, OpenRouter y Ollama Cloud en **Configuración… → Proveedores** para mostrar datos
marcados como **demo**, sin claves ni peticiones a esos servicios. Claude y Codex siguen usando datos
reales. Para volver al modo normal, cierra la aplicación y ejecuta `Remove-Item Env:AI_USAGE_TRAY_FAKE`
en la misma sesión de PowerShell antes de volver a iniciarla.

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
Solo necesitas las sesiones o API keys de los proveedores que actives.

```powershell
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

El ejecutable queda en `bin\Release\net10.0-windows\win-x64\publish\UsageTray.exe`.

`docs/` contiene las instrucciones con las que se fue construyendo la app.

## Comprobaciones

```powershell
dotnet run --project tests/CodexUsageSource.Tests.csproj
# Consulta real de los límites con la sesión local de Codex:
dotnet run --project tests/CodexUsageSource.Tests.csproj -- --live
# Renderizar las ventanas con datos de ejemplo y comprobar la edición de preferencias:
dotnet run --project tests/CodexUsageSource.Tests.csproj -- --preview artifacts/ui-preview
```

Las pruebas cubren el protocolo de Codex, los formatos de Go y OpenRouter, respuestas HTTP de error,
`Retry-After`, persistencia, orden, proveedores ocultos y cifrado de credenciales. No necesitan claves
reales; `--live` consulta solo Codex.
