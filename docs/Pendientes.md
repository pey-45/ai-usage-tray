# Pendientes de AI Usage Tray

## Estabilidad del widget y del panel

- [x] **Estabilizar el widget en la barra de tareas.** El widget se asocia como ventana propiedad de `Shell_TrayWnd` mediante `GWLP_HWNDPARENT` (recreándose si `explorer.exe` se reinicia), se excluyen los paneles emergentes del shell de Windows 11 24H2+ (`ControlCenterWindow` / `ShellHost`, etc.) de la detección de pantalla completa y la ocultación exige 500 ms continuos. Compilación y pruebas correctas, validado en uso real.
- [x] **Evitar que el panel de uso parpadee.** Al abrirlo con un clic, a veces aparece y desaparece aproximadamente cada segundo. Debe permanecer visible y actualizar sus datos sin cerrarse ni volver a abrirse.
- [x] **Eliminar el aviso emergente al pasar el cursor por el widget.** El aviso ocupa demasiado espacio e interfiere con el uso de la barra de tareas. El detalle se consulta al abrir el panel.

## Proveedores

- [x] **Mostrar el límite mensual de OpenCode Go también en el widget.** Debe aparecer junto a los indicadores de sesión y semanal, con su detalle en el panel de uso.
- [x] **Retirar temporalmente Ollama Cloud y OpenRouter.** Ocultarlos en el widget, el panel y Configuración, y dejar de consultarlos mientras se revisa su integración.

## Avisos

- [x] **Avisar al acercarse a un límite de uso.** En **Proveedores**, cada servicio tiene su casilla **Recibir avisos** y un catálogo fijo de límites. **Semanal** y **Mensual** están activos por defecto donde corresponda, con un umbral del 90 %. **Sesión** se puede activar en cualquier proveedor. La columna **Avisos** resume los límites activos. Gemini solo avisa sobre las cuotas de sus propios modelos. El aviso aparece junto a la barra de tareas una vez por límite hasta su reinicio y se cierra a los 30 segundos, con pausa al pasar el cursor. En Debug se puede probar el aviso del proveedor seleccionado.

## Diseño y textos

- [x] **Acercar los porcentajes al icono de su proveedor.** Reducir el espacio entre el icono y las cifras para que se lean como un grupo.
- [x] **Simplificar los nombres de las métricas.** Usar «Sesión», «Semanal», «Mensual» y «Presupuesto» donde corresponda. Sustituir «5 horas» por «Sesión».
- [x] **Simplificar las horas de reinicio.** Escribir «Reinicio» sin dos puntos. Si el reinicio es hoy, mostrar solo la hora. Si es mañana, añadir «mañana». Para fechas posteriores, mostrar el día de la semana abreviado y la fecha. Ejemplos: «Reinicio 21:10», «Reinicio mañana 13:30» y «Reinicio lun 30/12 23:59».
- [x] **Ocultar los mensajes de seguimiento de consultas.** Quitar del panel la hora de la última actualización y los textos «Limitado hasta las…» y «Consultado a las…». Mantener el control interno de los intervalos de consulta.
- [x] **Reforzar la jerarquía visual del panel.** Dar prioridad al nombre del proveedor y al valor de cada métrica. Usar tamaños, pesos y espacios consistentes para distinguirlos de las etiquetas y las horas de reinicio.
- [x] **Quitar la barra de título del panel de uso.** Eliminar «Uso de IA» y el botón de cierre. El panel debe cerrarse al hacer clic fuera.
