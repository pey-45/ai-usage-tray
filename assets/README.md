# Iconos

Los iconos se incluyen como recursos del ejecutable y se usan para identificar cada servicio.

- `claude-dark.ico` y `claude-light.ico`: iconos de bandeja de Claude Desktop 6.28899.6,
  procedentes de `resources/Tray-Win32-Dark.ico` y `resources/Tray-Win32.ico`.
- `codex-dark.ico` y `codex-light.ico`: iconos de bandeja de Codex Desktop 26.1120.6357.0,
  procedentes de `app/resources/chatgpt-tray-dark.ico` y `app/resources/chatgpt-tray-light.ico`.
- `antigravity-dark.png` y `antigravity-light.png`: silueta monocroma (64 × 64 px) del logo de
  Antigravity 2.36.0, obtenida de `icon.png` dentro de `resources/app.asar`. Se recorta a la forma y
  se rellena en blanco para fondo oscuro y en grafito `#1C1C1C` para fondo claro.
- `opencode-dark.png` y `opencode-light.png`: logos transparentes oficiales de
  [OpenCode](https://opencode.ai/brand), descargados de
  `https://opencode.ai/brand/files/opencode-logo-transparent-dark.png` y
  `https://opencode.ai/brand/files/opencode-logo-transparent-light.png`, respectivamente.
- `ollama-dark.png` y `ollama-light.png`: trazos monocromos (64 × 64 px) del icono de bandeja de la app de
  Windows de Ollama, `app/assets/tray.ico` del repositorio [ollama/ollama](https://github.com/ollama/ollama)
  (licencia MIT), descargado de `https://raw.githubusercontent.com/ollama/ollama/main/app/assets/tray.ico`.
  Del fotograma de 128 × 128 se conservan los trazos negros (el relleno blanco queda transparente), se
  engrosan 3 px para que se lean a 16 px, se recortan a la forma y se rellenan en blanco para fondo oscuro y en
  grafito `#1C1C1C` para fondo claro.

Los sufijos `dark` y `light` identifican el tema de fondo al que se destinan. Los PNG de OpenCode se
conservan sin modificar; todos los logos se dibujan en una caja máxima de 16 × 16 píxeles lógicos,
respetando sus proporciones.

Las marcas y los iconos pertenecen a Anthropic, OpenAI, Google, Anomaly y Ollama, respectivamente.
Este proyecto es independiente y no está afiliado a estas empresas. La licencia MIT del proyecto cubre el
código, no estos logos ni las marcas que representan.
