# AudioPanel 11 · portátil 2.6.1

La versión 2.6.1 conserva el asistente de controladores de 2.6.0 y corrige el primer inicio del mezclador. Si la configuración anterior no contiene salidas o entradas elegidas, AudioPanel selecciona el dispositivo físico predeterminado de Windows para reproducción y comunicaciones, y arranca el flujo con ellos. La elección queda guardada; al usuario le basta con apagar/encender cada tarjeta para cambiarla. Si Windows no tiene un dispositivo predeterminado disponible, se usa el primer endpoint físico conectado de esa dirección.

Esta reparación evita que AudioPanel inicie con cero salidas y cero micrófonos, estado que activaba los buses virtuales pero no producía audio. Los canales virtuales instalados y deshabilitados se vuelven a habilitar al iniciar el mezclador.

La aplicación es portátil y autocontenida para Windows 11 x64: se extrae la carpeta y se ejecuta `AudioPanel11.exe`, sin instalar AudioPanel. El asistente aparece si faltan canales de VB-CABLE o Hi-Fi Cable. Los instaladores originales conservan sus permisos y avisos de Windows.

VB-CABLE Pack45 se incluye sin modificar con SHA-256 `B950E39F01AF1D04EA623C8F6D8EB9B6EA5C477C637295FABF20631C85116BFB`. Hi-Fi Cable se obtiene desde VB-Audio durante la primera preparación y su archivo se verifica antes de ejecutarlo. No se redistribuye en este ZIP porque no hay permiso confirmado para incluirlo. Esta primera preparación requiere Internet si falta Hi-Fi Cable.

## Entrega

- `AudioPanel11-2.6.1-portable-Windows11-x64.zip`: aplicación, auxiliar de audio, VB-CABLE, manual CloudTalk y fuentes.
- `portable-2.6.1/AudioPanel11/AudioPanel11.exe`: aplicación autocontenida, también dentro del ZIP.
- `src/`: código fuente de esta versión.

## Verificación y límites

Compilación `win-x64` autocontenida completada sin errores. El autodiagnóstico de la versión anterior pasó y el ZIP de VB-CABLE conserva su huella original. La activación real de controladores debe confirmarse en un PC Windows 11 y puede exigir permisos administrativos o reinicio; no se ejecutaron los instaladores durante esta compilación.

AudioPanel no tiene firma de código. Avast detectó una versión anterior y la detección sigue sin resolución del proveedor. No desactives el antivirus ni añadas excepciones; detén la instalación si lo bloquea. SoundVolumeView y los controladores conservan sus condiciones originales; el uso profesional de VB-Audio puede requerir licencia.
