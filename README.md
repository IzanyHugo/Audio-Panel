# Audio Panel

AudioPanel 11 es una aplicación portátil para Windows 11 x64 que mezcla el sonido del PC hacia varias salidas físicas y los micrófonos seleccionados hacia un canal virtual. Permite controlar cada salida y entrada desde una interfaz WinForms compacta. El código de esta carpeta corresponde a la versión 2.6.1.

## Ejecutar y compilar

La carpeta `src` contiene el proyecto C#/.NET 10. Para compilar en Windows 11 x64 con el SDK .NET 10:

```powershell
.\scripts\Build-Portable.ps1
```

El script genera el ZIP portátil en `dist`. Para usar la app, extrae el ZIP completo y abre `AudioPanel11.exe`. La aplicación es autocontenida y no instala AudioPanel ni requiere tener .NET instalado.

En el primer inicio, si no hay selección guardada, AudioPanel elige el dispositivo físico predeterminado de Windows para escuchar y para el micrófono. Mantén la aplicación abierta mientras uses las rutas virtuales.

## Controladores de audio

El ZIP generado incluye el paquete original de VB-CABLE Pack45 y los archivos originales de SoundVolumeView 2.53. Se conservan sin modificar. Si falta Hi-Fi Cable, AudioPanel descarga su instalador desde el sitio de VB-Audio, verifica la huella SHA-256 fijada en el código y ejecuta el instalador original. Hace falta Internet para ese componente en equipos donde no esté instalado.

AudioPanel no tiene instalador propio. Los controladores son componentes del sistema y su instalación sí requiere ejecutar el instalador original del proveedor; Windows puede pedir permisos de administrador y reinicio. Consulta [avisos de terceros](THIRD-PARTY-NOTICES.md) y las condiciones enlazadas antes de distribuir en equipos de empresa.

## Documentación

- [Manual breve de CloudTalk](docs/Manual-CloudTalk.pdf)
- [Notas de la versión 2.6.1](docs/ENTREGA-2.6.1.md)
- [Seguridad y antivirus](SECURITY.md)

## Acceso público y licencia

Este repositorio es público para consulta y descarga. Aún no se ha elegido una licencia para el código de AudioPanel; la publicación pública no concede por sí misma permiso para reutilizar, modificar, redistribuir o comercializarlo. Los componentes de terceros mantienen sus propias licencias y avisos.

No se incluyen ejecutables compilados de AudioPanel, instaladores anteriores, capturas, diagnósticos, inventarios del PC ni configuraciones de audio personales. No compartas archivos generados localmente que contengan nombres o ID de dispositivos.

DI-SALA
