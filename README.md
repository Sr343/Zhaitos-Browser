# Zhaitos Browser

**Zhaitos Browser** es un navegador para Windows x64 basado en Microsoft Edge WebView2. Combina controles de privacidad, protección de descargas, gestión adaptativa de pestañas y una Biblioteca integrada para manga, manhwa, anime y donghua.

> **Estado del proyecto:** Windows está en beta. Zhaitos Browser Mobile para Android es un proyecto separado en fase alfa; no tiene todavía las mismas funciones que la edición de Windows.

## Instalar en Windows

1. Abre la [última publicación de Zhaitos Browser](https://github.com/Sr343/Zhaitos-Browser/releases/latest).
2. En **Assets**, descarga `ZhaitosBrowserSetup.exe` si está disponible. Si no aparece, usa el instalador `.cmd` de esa publicación.
3. Ejecuta el instalador y sigue las indicaciones. Si ya tienes Zhaitos instalado, conserva una copia de `%LOCALAPPDATA%\ZhaidBrowser` antes de actualizar a una beta.

### Instalador puente: `ZhaitosBrowserSetup.exe`

El Setup comprueba si está instalado el SDK de .NET 8. Si falta, intenta instalarlo con WinGet o, si WinGet no está disponible, con el instalador oficial de Microsoft. Después consulta el manifiesto de la última publicación, descarga el instalador indicado y comprueba su SHA-256 antes de ejecutarlo. Así, el mismo Setup puede servir para instalar versiones posteriores.

### Instalación manual con `.cmd`

Descarga el archivo `Instalar_ZhaitosBrowser_*.cmd` correspondiente a la versión que quieres instalar. El script compila Zhaitos en tu equipo, por lo que necesita el **SDK**, no solo el runtime de .NET. Para una instalación con Rust, usa la DLL de la misma publicación; no mezcles DLL de distintas versiones.

### Requisitos de la edición actual

- Windows 10 u 11 de 64 bits (x64).
- Microsoft Edge WebView2 Runtime.
- SDK de .NET 8 para los instaladores que compilan el navegador en el equipo.

Si necesitas instalar el SDK manualmente, abre CMD o PowerShell:

```powershell
winget install --id Microsoft.DotNet.SDK.8 --exact
```

Cierra y vuelve a abrir la consola. Ejecuta `dotnet --list-sdks` y comprueba que aparezca una versión `8.x`. También puedes usar la [descarga oficial del SDK de .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0).

> **Nota de mantenimiento:** .NET 8 es un requisito de esta edición de Zhaitos, pero Microsoft ya lo marca como fuera de soporte. La migración a una versión compatible de .NET es una tarea pendiente del proyecto; instalar otro SDK no cambia por sí solo el destino de compilación del navegador.

## Privacidad y seguridad

### Escudo de privacidad

- Bloqueo de anuncios, rastreadores y ventanas emergentes.
- Controles contra fingerprinting y exposición mediante WebRTC.
- HTTPS obligatorio, Global Privacy Control (GPC) y limpieza de parámetros de seguimiento.
- DNS cifrado, excepciones por sitio y modo privado.

### Escudo de descargas

Los modos **Estricto**, **Riesgosas** y **Libre** permiten ajustar cuándo se pide autorización. El Escudo incluye protección adicional para ejecutables y scripts como EXE, MSI, CMD, BAT y PowerShell, una lista de sitios permitidos y un historial de intentos bloqueados.

También puede calcular la huella SHA-256 de los archivos descargados, analizarlos localmente con Microsoft Defender y poner en cuarentena los que se detecten como amenaza. Zhaitos no sube los archivos a un servicio de análisis propio. El comportamiento de Microsoft Defender depende de su configuración en Windows.

### Bóveda y cuenta de sincronización

La bóveda protege datos sensibles locales mediante **Windows DPAPI**, vinculado a la cuenta de Windows. Las contraseñas de la bóveda no se sincronizan automáticamente.

La **cuenta de sincronización** es independiente de la bóveda. Si olvidas su contraseña, abre **Cuenta y sincronización → ¿Olvidaste tu contraseña?**, solicita un correo nuevo y sigue el enlace de recuperación. Puedes abrirlo desde el celular y, después de cambiar la contraseña, volver a iniciar sesión en Windows. Este proceso no cambia la protección de la bóveda local.

## Rendimiento y núcleo Rust

**WebView2 sigue siendo el motor web de Windows.** Rust no sustituye al motor: complementa a C# en módulos como el filtrado de red y cosmético, la inspección de descargas, las sugerencias de la barra de direcciones y la preparación y lectura de mensajes DNS cifrados. La edición beta puede funcionar con C# si el núcleo nativo no está disponible o no es compatible.

Zhaitos ajusta su comportamiento según los recursos disponibles. Los perfiles son **Protección del sistema**, **Ultra ligero**, **Ahorro**, **Equilibrado**, **Rendimiento** y **Alto rendimiento**.

| Indicador | Estado | Qué ocurre al volver |
| --- | --- | --- |
| `zz` | Pestaña dormida: WebView2 suspende la actividad de la página. | La pestaña se reactiva. |
| `zZ` | Pestaña liberada: ante presión de memoria, se descarga la página y se conservan la URL, el título y la posición aproximada de desplazamiento. | La página se vuelve a cargar. |

Puedes excluir de la suspensión sitios de música, streaming o comunicación.

## Zhaitos Biblioteca

- **Manga y manhwa:** integración con MangaDex y fuentes configurables, lector, capítulos, portadas, seguimiento de progreso, caché y recuperación ante fallos.
- **Anime:** MyAnimeList como catálogo principal. La Biblioteca compara la disponibilidad entre proveedores configurados y distingue títulos alternativos, temporadas, películas, OVA/OAD, especiales y partes o *cours*. Muestra horarios de emisión cuando el catálogo los proporciona.
- **Donghua:** sección separada para animación china, con conectores específicos.

### Diagnóstico de conectores

En **Biblioteca → Ajustes → Estado de conectores** puedes ver el estado de cada fuente, su última respuesta correcta, el último error y los fallos consecutivos. También puedes generar un diagnóstico para revisar cambios en sitios externos sin ejecutar sus scripts. La disponibilidad del contenido depende de cada fuente.

## Actualizaciones

Zhaitos consulta el [manifiesto de actualización](https://github.com/Sr343/Zhaitos-Browser/releases/latest/download/zhaid-update.json). Cuando detecta una versión más reciente, descarga el instalador, comprueba su SHA-256 y guarda una copia de la instalación anterior. Después de instalar, comprueba el arranque y puede restaurar la versión anterior si la nueva no inicia correctamente.

Para buscar una actualización manualmente, abre **Menú → Ajustes → Buscar actualizaciones…**.

## Zhaitos Browser Mobile (Android)

La **alfa 0.1.0** es un proyecto separado de Windows. Usa **Kotlin, Jetpack Compose y GeckoView**, con el icono oficial de Zhaitos. El código de la primera entrega incluye barra de direcciones, navegación, hasta 12 pestañas, modo privado, favoritos e historial locales.

**Estado de la entrega:** código fuente con un flujo de GitHub Actions para generar una APK de prueba. La compilación de Android y las pruebas en un celular siguen pendientes; no se presenta como una APK estable ni como sustituto de la edición de Windows.

**Próximos hitos:** validar la navegación y la restauración de pestañas en un teléfono, implementar descargas y permisos, integrar el núcleo Rust y el bloqueador, y probar la sincronización con Supabase sin afectar los datos de Windows.
