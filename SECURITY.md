# Seguridad

AudioPanel opera sobre endpoints de audio del equipo local mediante sus IDs y los controladores instalados. No sube a Internet grabaciones ni datos de audio. Los archivos `audio-health.json`, `mixer.json`, `cable-session.json`, diagnósticos e inventarios pueden revelar IDs o nombres locales: no los adjuntes a incidencias públicas.

La aplicación no está firmada con un certificado de firma de código. Avast detectó una versión anterior como `Win64:Malware-gen`; no hay confirmación del proveedor de antivirus de que fuera un falso positivo. No desactives la protección ni añadas excepciones por AudioPanel. Detén la ejecución si el antivirus lo bloquea.

No se publica aquí ningún ejecutable compilado de AudioPanel. Antes de publicar binarios de una versión nueva, compílalos desde el código visible, revisa su huella y somételos al análisis antivirus habitual. Las protecciones de integridad para los instaladores de terceros no sustituyen la revisión del código.
