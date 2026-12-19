# Zhaitos Browser V145 · Migración a Rust/Ultralight

## Fase 1 (hecha)
- `Core/RendererBackend.cs`: interfaz `IRendererBackend` + adaptador WebView2; dos rutas de navegación delegadas.

## Fase 2 (esta entrega): datos, seguridad y estado en Rust
Crate `rust/zhaitos_core` (ABI v2):

| Módulo | Qué reemplaza | Notas |
|---|---|---|
| `origin.rs` | `OriginNormalizer` | HTTPS, sin credenciales en URL, IDN→punycode, sin IPv6, máx. 8192 bytes |
| `policy.rs` | `CredentialSavePolicy` | Mismo orden de reglas; «Nunca guardar» sigue en C# |
| `crypto.rs` | `VaultKeys`, `AeadCipher`, HMAC | Formato de bóveda v1 idéntico: tus contraseñas siguen siendo legibles |
| `state.rs` | (nuevo) estado de pestañas | Límites: 500 pestañas, URL 8192, título 1024, snapshot 8 MB; import atómico |
| `ffi.rs` | — | ABI C; `catch_unwind` en todas las funciones; buffers del llamador |

### Seguridad de memoria
- Rust no entrega memoria al llamador (salvo el handle de sesión, liberado por `SafeHandle`).
- Punteros nulos, UTF-8 inválido, tamaños excesivos y buffers cortos devuelven códigos de error, no fallos.
- Claves en `Zeroizing`; texto descifrado se borra si la autenticación falla; C# borra copias temporales.
- Ningún panic cruza el límite FFI (`panic = "unwind"` + `catch_unwind`).

### Activación segura (variable de entorno `ZHAID_RUST_CORE`)
| Valor | Efecto |
|---|---|
| sin definir / `off` | Solo C#. Igual que V145. |
| `shadow` | Calcula en ambos, usa C#, registra discrepancias (sin URLs ni claves). |
| `on` | Rust para origen, política, bloqueo de red y descargas. La cripto pasa a Rust solo si supera la autoprueba cruzada C#↔Rust. |

También se puede escribir el modo en `%LOCALAPPDATA%\ZhaidBrowser\rust-core.txt` (sirve al abrir desde un acceso directo).
Si falta la DLL o su ABI no es la esperada (ahora 5), vuelve a C# automáticamente.

## Cómo probar (Windows)
1. Instalar Rust: https://rustup.rs
2. `powershell -ExecutionPolicy Bypass -File build_rust_core.ps1` (ejecuta `cargo test` y copia la DLL a `native\`).
3. `dotnet build ZhaidBrowser.csproj -c Release`
4. Probar primero en modo sombra: `set ZHAID_RUST_CORE=shadow` y abrir el navegador desde esa consola.
5. Revisar el registro de errores del navegador: no debe haber líneas `RustCore discrepancia`.
6. Solo después: `set ZHAID_RUST_CORE=on`.

## Fase 3: Ultralight → descartado
Se probó un modo ligero con Ultralight, pero no reproduce vídeo/audio ni admite extensiones, WebGL o WebRTC.
**Decisión: WebView2 es el único motor.** El código de Ultralight queda en `engine.rs` detrás de la característica
`ultralight` (desactivada; no se compila) y se retiraron la ventana, el atajo y el script del SDK.

## Fase 4 (esta entrega): bloqueo de red en Rust
`rust/zhaitos_core/src/netfilter.rs` reemplaza la parte de red de `AdEngine.cs` (la que se ejecuta en **cada petición**):

- Mismo análisis de opciones (`$third-party`, `$domain`, `$denyallow`, `$redirect`, `$important`, `$document`, `$generichide`…),
  mismos índices (dominio, token FNV‑1a, sin token, regex) y misma prioridad: `$important` > bloqueo > `@@`.
- C# le pasa **exactamente las líneas** que su propio `ParseNetwork` recibe (condicionales `!#if`, cosméticos y `$badfilter`
  se resuelven igual que antes), así que el conjunto de reglas es el mismo.
- Comodines iterativos O(n·m): sin recursión (en C# un patrón con muchos `*` podía disparar el tiempo de cómputo).
- Regex con el crate `regex` (tiempo lineal, sin ReDoS). Las regex con lookaround o referencias hacia atrás no son compatibles:
  se omiten y se cuentan como `regex-no-compatible`.
- Motor inmutable y seguro entre hilos; el `SafeHandle` de C# impide liberarlo mientras haya consultas en curso.
- En modo `on`, C# libera sus índices de red (no se duplica la memoria). En `shadow` compara cada petición.
- El estado del Escudo muestra qué motor está activo: `motor Rust`, `motor C#` o `motor C# (Rust en sombra)`.

Siguen en C#: filtros cosméticos, scriptlets y procedurales (generan CSS/JS para WebView2).

## Fase 5 (esta entrega): Escudo de descargas en Rust
`rust/zhaitos_core/src/files.rs`:

| Función | Antes (C#) | Ahora (Rust) |
|---|---|---|
| ¿Archivo peligroso? | Solo la extensión | Extensión **+** doble extensión (`factura.pdf.exe`, `foto.jpg      .scr`), caracteres bidi (RLO), puntos/espacios finales, flujos NTFS (`a.txt:x.exe`) |
| Huella SHA‑256 | Lectura completa en .NET | Lectura en bloques de 64 KB (memoria constante) **y** revisión de cabecera en la misma pasada |
| Contenido | — | Detecta programas (`MZ`) y accesos directos (.lnk) con extensión inocente → «Ejecutable disfrazado» |
| Nombre en cuarentena | Nombre original | Sin bidi, controles, reservados de Windows (`CON`, `NUL`…) ni `<>:"/\|?*`; máx. 120 caracteres |
| URL del historial | Recorte por índice | Recorte seguro en UTF‑8 (nunca parte un carácter) |
| Error del antivirus | Regex | Búsqueda simple de `0x` + 8 hex |

Al abrir un archivo peligroso, el aviso explica ahora la señal de engaño detectada.
Sigue en C#: llamar a Microsoft Defender (`MpCmdRun.exe`) y la ventana del Escudo.

## Fase 6 (esta entrega): datos y barra de direcciones
| Módulo Rust | Qué hace |
|---|---|
| `omnibox.rs` | Ranking de sugerencias (mismas reglas: todas las palabras, +110 URL / +90 título, sin URL repetidas, máx. 7) |
| `settings.rs` | Valida `settings.json` al arrancar: Inicio/Buscador/Actualizaciones solo HTTPS, modos válidos, puertos 1‑65535, listas de sitios limpias (minúsculas, sin duplicados, máx. 2000). `PermissionBlocked` («host\|permiso») solo se limita, no se reescribe. El resto de claves no se toca |
| `store.rs` | Escritura duradera de favoritos/historial/ajustes: temporal + `sync_all` + `.bak` + reemplazo atómico. Antes no se forzaba el disco y un corte de luz podía dejar un archivo vacío |

El cifrado DPAPI sigue en C# (Rust solo escribe los bytes ya cifrados).
En modo `shadow`, los ajustes no se modifican: solo se registra cuántos valores se corregirían.

## Fase 7 (esta entrega): filtros cosméticos y scriptlets
`rust/zhaitos_core/src/cosmetic.rs` reemplaza la parte cosmética de `AdEngine.cs`:

- Ocultar elementos por sitio (`sitio##selector`), genéricos (`##.clase`, `##div[...]`) y excepciones (`#@#`, `~sitio`).
- Filtros procedurales (`:has-text(`, `:upward(`, `:style(`…), máx. 300 por sitio.
- Scriptlets `+js(...)` con los mismos alias (aopr, nowoif, acs, aeld, nostif…), excepciones y el mismo límite de 300.
- Selectores validados igual que antes (paréntesis/corchetes/comillas equilibrados, sin `{}`, `<`, `::`…).
- C# solo le pasa las líneas que reconoció como cosméticas y sigue generando el CSS/JS que se inyecta en WebView2.
- En modo `on` se liberan los diccionarios cosméticos de C#; en `shadow` se compara cada consulta.

## Fase 8 (esta entrega): importación e historial
`rust/zhaitos_core/src/importer.rs` (archivos que pueden venir de cualquier sitio → parsers en Rust):

| Pieza | Mejora |
|---|---|
| Marcadores de Chrome/Edge/Brave (JSON) | Recorrido iterativo; un JSON con miles de carpetas anidadas ya no puede desbordar la pila (límite de 128 niveles) |
| Marcadores HTML | Sin regex; entidades `&amp;`, `&#241;`, `&#xF1;`…; solo http/https |
| CSV de contraseñas | Mismas columnas reconocidas; los textos con contraseñas se borran de memoria (`Zeroizing`) |
| Contraseñas de Chromium | v10/v11 con AES‑256‑GCM en Rust; v20 (App‑Bound) se cuenta; DPAPI antiguo sigue en C# |
| Fusión del historial | Sin URLs repetidas, orden de más reciente a más antiguo, máx. 1000 |

Límite: 200 000 elementos por archivo. Lectura de SQLite (historial de Chrome/Firefox) y DPAPI siguen en C#.
Estas piezas solo se activan en modo `on`; en `shadow` solo se comparan los marcadores de Chromium.

## Fase 9 (esta entrega): DNS cifrado y túnel
`rust/zhaitos_core/src/dns.rs`. La petición HTTPS sigue en C#; Rust construye y **analiza** los mensajes DoH:

- Respuesta tratada como no confiable: se exige ID 0, QR=1, RCODE=0 y que la pregunta sea la enviada;
  todos los accesos comprueban límites; máx. 64 registros; los punteros de compresión se saltan, nunca se siguen.
- Dominios con acentos → punycode (antes se enviaban como `?`).
- Validación de servidor/usuario del túnel sin regex y normalización de la lista de sitios del túnel selectivo.
- `shadow` compara cada respuesta DoH y cada validación; `on` usa Rust.

## Fase 10 (esta entrega): sincronización con Supabase
`rust/zhaitos_core/src/sync.rs`. Las peticiones HTTP siguen en C#; Rust se encarga de:

- **Configuración:** URL solo HTTPS, sin usuario/contraseña incrustados; clave sin espacios ni controles.
- **Sesión:** interpreta la respuesta de inicio de sesión/renovación; rechaza tokens vacíos, con espacios o > 16 KB,
  y caducidades absurdas (máx. 30 días). Los búferes con tokens se borran de memoria.
- **Favoritos:** aplica borrados remotos (`deleted_at`) y cambios con la misma semántica que antes (máx. 50 000 filas).
- **Mensajes de error** del servidor (máx. 500 caracteres).

En modo `on` se usan todas; en `shadow` solo se comparan los mensajes de error.

## Fase 11 (esta entrega): sesión de pestañas
Se conecta por fin `state.rs` (Fase 2): al guardar y al restaurar `session.json`, en modo `on` las pestañas pasan por
`RustSession`, que aplica sus límites (500 pestañas, URL ≤ 8192 bytes, título ≤ 1024) y ahora **rechaza URLs con saltos
de línea u otros caracteres de control**. Las entradas inválidas se descartan y se anota cuántas en el registro.

## Pendiente (próximas fases Rust)
- Historial/pestañas/zoom/reglas de Supabase siguen en C#; túnel SSH (proceso externo) y diálogos de red también.
- `BrowserForm` sigue manteniendo sus propias pestañas en memoria (son controles WebView2); Rust valida lo que se guarda y restaura.
- Nada se ha compilado aquí: el entorno no tiene `cargo` ni `dotnet`.

## Fase 12 · Rendimiento y fidelidad (sin cambio de ABI, sigue en 10)
- `rust/zhaitos_core/examples/bench.rs`: benchmark sintético del núcleo Rust (60 000 reglas, 200 000 peticiones, 20 000 consultas cosméticas). La memoria ahora cuenta también `realloc`.
  Ejecutar: `cd rust\zhaitos_core` → `cargo run --release --example bench`
- `Core/RustBench.cs`: compara C# y Rust con **tus listas reales** y URLs del historial + 30 000 peticiones típicas de anuncios.
  Ejecutar con el navegador cerrado: `ZhaidBrowser.exe --rust-bench` → informe `ZhaitosRustBench.txt` en el Escritorio.
  Mide latencia (media, p50, p99, máx), memoria, reglas cargadas y **cuántas decisiones difieren** entre C# y Rust.
- Criterio para pasar a modo `on`: 0 diferencias, 0 errores y p99 de Rust ≤ p99 de C#.
- Nada se envía a Internet; las URLs del informe se recortan sin parámetros.

## Fase 13 - Verificación automática (sin cambio de ABI)
- `verificar_zhaitos.ps1`: ejecuta comprobación de exports C#↔Rust, `cargo test`, DLL, benchmark y `dotnet build`; guarda todo en `verificacion.log`.
- `.github/workflows/verificar.yml`: lo mismo en GitHub Actions (Windows) en cada push, y publica el build como artefacto descargable.
