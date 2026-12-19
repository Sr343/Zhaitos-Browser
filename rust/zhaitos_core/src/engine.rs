//! Fase 3: motor Ultralight (API C 1.4.x) cargado en tiempo de ejecucion.
//!
//! Garantias:
//! * Las DLL se cargan con `libloading`; si faltan, se devuelve `EngineUnavailable` y C# sigue con WebView2.
//! * Ultralight no es thread-safe: el motor vive en un `thread_local` del hilo que llama a `zh_ul_init`;
//!   cualquier otro hilo recibe `WrongThread`.
//! * C# nunca recibe punteros de Ultralight: las vistas se identifican con un id (u64). Un id cerrado
//!   devuelve `NotFound` en vez de provocar un uso tras liberacion.
//! * La copia de pixeles valida dimensiones, stride y tamano antes de tocar memoria y solo copia el
//!   rectangulo sucio, recortado a los limites del bitmap.
//! * Solo se navega a HTTPS; si una redireccion acaba en http://, la vista se detiene y se marca bloqueada.
use std::cell::RefCell;
use std::collections::HashMap;
use std::ffi::c_void;
use std::path::Path;
use std::sync::OnceLock;
use std::thread::{self, ThreadId};

use libloading::Library;

use crate::ffi::{guard, put, text, write_out};
use crate::origin;
use crate::Status;

type H = *mut c_void;

pub const MAX_DIMENSION: u32 = 16_384;
const BPP: usize = 4; // BGRA premultiplicado

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct IntRect { pub left: i32, pub top: i32, pub right: i32, pub bottom: i32 }

// ───────────────────────────── Logica pura (probada sin SDK) ─────────────────────────────

/// Recorta el rectangulo sucio al bitmap. `None` si queda vacio.
pub fn clamp_rect(r: IntRect, w: u32, h: u32) -> Option<IntRect> {
    let (w, h) = (w.min(i32::MAX as u32) as i32, h.min(i32::MAX as u32) as i32);
    let c = IntRect { left: r.left.clamp(0, w), top: r.top.clamp(0, h), right: r.right.clamp(0, w), bottom: r.bottom.clamp(0, h) };
    (c.right > c.left && c.bottom > c.top).then_some(c)
}

/// Copia `r` (ya recortado) de `src` a `dst`. Comprueba cada fila: nunca indexa fuera de rango.
pub fn copy_rect(src: &[u8], src_stride: usize, dst: &mut [u8], dst_stride: usize, r: IntRect) -> Result<(), Status> {
    let (x0, x1) = (r.left as usize * BPP, r.right as usize * BPP);
    for y in r.top as usize..r.bottom as usize {
        let s = src.get(y * src_stride + x0..y * src_stride + x1).ok_or(Status::BufferTooSmall)?;
        let d = dst.get_mut(y * dst_stride + x0..y * dst_stride + x1).ok_or(Status::BufferTooSmall)?;
        d.copy_from_slice(s);
    }
    Ok(())
}

fn is_insecure(url: &str) -> bool {
    // Por bytes: nunca corta un caracter UTF-8 por la mitad.
    url.as_bytes().get(..7).is_some_and(|p| p.eq_ignore_ascii_case(b"http://"))
}

fn check_dims(w: u32, h: u32) -> Result<(), Status> {
    if w == 0 || h == 0 || w > MAX_DIMENSION || h > MAX_DIMENSION { Err(Status::InvalidArgument) } else { Ok(()) }
}

// ───────────────────────────── Tabla de funciones de Ultralight ─────────────────────────────

struct Api {
    _libs: Vec<Library>,
    create_config: unsafe extern "C" fn() -> H,
    destroy_config: unsafe extern "C" fn(H),
    config_set_resource_path_prefix: unsafe extern "C" fn(H, H),
    config_set_cache_path: unsafe extern "C" fn(H, H),
    create_renderer: unsafe extern "C" fn(H) -> H,
    destroy_renderer: unsafe extern "C" fn(H),
    update: unsafe extern "C" fn(H),
    render: unsafe extern "C" fn(H),
    purge_memory: unsafe extern "C" fn(H),
    create_session: unsafe extern "C" fn(H, bool, H) -> H,
    destroy_session: unsafe extern "C" fn(H),
    create_view_config: unsafe extern "C" fn() -> H,
    destroy_view_config: unsafe extern "C" fn(H),
    view_config_set_is_accelerated: unsafe extern "C" fn(H, bool),
    view_config_set_initial_device_scale: unsafe extern "C" fn(H, f64),
    create_view: unsafe extern "C" fn(H, u32, u32, H, H) -> H,
    destroy_view: unsafe extern "C" fn(H),
    view_load_url: unsafe extern "C" fn(H, H),
    view_resize: unsafe extern "C" fn(H, u32, u32),
    view_get_url: unsafe extern "C" fn(H) -> H,
    view_get_title: unsafe extern "C" fn(H) -> H,
    view_is_loading: unsafe extern "C" fn(H) -> bool,
    view_can_go_back: unsafe extern "C" fn(H) -> bool,
    view_can_go_forward: unsafe extern "C" fn(H) -> bool,
    view_go_back: unsafe extern "C" fn(H),
    view_go_forward: unsafe extern "C" fn(H),
    view_reload: unsafe extern "C" fn(H),
    view_stop: unsafe extern "C" fn(H),
    view_focus: unsafe extern "C" fn(H),
    view_unfocus: unsafe extern "C" fn(H),
    view_get_surface: unsafe extern "C" fn(H) -> H,
    surface_get_dirty_bounds: unsafe extern "C" fn(H) -> IntRect,
    surface_clear_dirty_bounds: unsafe extern "C" fn(H),
    bitmap_surface_get_bitmap: unsafe extern "C" fn(H) -> H,
    bitmap_lock_pixels: unsafe extern "C" fn(H) -> *mut c_void,
    bitmap_unlock_pixels: unsafe extern "C" fn(H),
    bitmap_get_width: unsafe extern "C" fn(H) -> u32,
    bitmap_get_height: unsafe extern "C" fn(H) -> u32,
    bitmap_get_row_bytes: unsafe extern "C" fn(H) -> u32,
    bitmap_get_size: unsafe extern "C" fn(H) -> usize,
    create_string_utf8: unsafe extern "C" fn(*const u8, usize) -> H,
    destroy_string: unsafe extern "C" fn(H),
    string_get_data: unsafe extern "C" fn(H) -> *const u8,
    string_get_length: unsafe extern "C" fn(H) -> usize,
    create_mouse_event: unsafe extern "C" fn(i32, i32, i32, i32) -> H,
    destroy_mouse_event: unsafe extern "C" fn(H),
    view_fire_mouse_event: unsafe extern "C" fn(H, H),
    create_scroll_event: unsafe extern "C" fn(i32, i32, i32) -> H,
    destroy_scroll_event: unsafe extern "C" fn(H),
    view_fire_scroll_event: unsafe extern "C" fn(H, H),
    create_key_event_windows: unsafe extern "C" fn(i32, usize, isize, bool) -> H,
    destroy_key_event: unsafe extern "C" fn(H),
    view_fire_key_event: unsafe extern "C" fn(H, H),
    enable_platform_font_loader: unsafe extern "C" fn(),
    enable_platform_file_system: unsafe extern "C" fn(H),
    enable_default_logger: unsafe extern "C" fn(H),
}

fn load<T: Copy>(libs: &[Library], name: &str) -> Result<T, Status> {
    let mut sym = name.as_bytes().to_vec();
    sym.push(0);
    for lib in libs {
        // SAFETY: el tipo T coincide con la firma documentada de la API C de Ultralight 1.4.
        if let Ok(s) = unsafe { lib.get::<T>(&sym) } { return Ok(*s); }
    }
    Err(Status::EngineUnavailable)
}

fn open_lib(path: &Path) -> Result<Library, Status> {
    #[cfg(windows)]
    {
        use libloading::os::windows::{Library as WinLib, LOAD_WITH_ALTERED_SEARCH_PATH};
        // SAFETY: DLL de Ultralight de una carpeta controlada por el instalador; sus dependencias
        // se resuelven en esa misma carpeta gracias a LOAD_WITH_ALTERED_SEARCH_PATH.
        unsafe { WinLib::load_with_flags(path, LOAD_WITH_ALTERED_SEARCH_PATH) }
            .map(Into::into).map_err(|_| Status::EngineUnavailable)
    }
    #[cfg(not(windows))]
    {
        unsafe { Library::new(path) }.map_err(|_| Status::EngineUnavailable)
    }
}

impl Api {
    fn load(dir: &Path) -> Result<Self, Status> {
        let names: &[&str] = if cfg!(windows) {
            &["UltralightCore.dll", "WebCore.dll", "Ultralight.dll", "AppCore.dll"]
        } else {
            &["libUltralightCore.so", "libWebCore.so", "libUltralight.so", "libAppCore.so"]
        };
        let mut libs = Vec::with_capacity(names.len());
        for n in names { libs.push(open_lib(&dir.join(n))?); }
        let l = &libs[..];
        Ok(Api {
            create_config: load(l, "ulCreateConfig")?,
            destroy_config: load(l, "ulDestroyConfig")?,
            config_set_resource_path_prefix: load(l, "ulConfigSetResourcePathPrefix")?,
            config_set_cache_path: load(l, "ulConfigSetCachePath")?,
            create_renderer: load(l, "ulCreateRenderer")?,
            destroy_renderer: load(l, "ulDestroyRenderer")?,
            update: load(l, "ulUpdate")?,
            render: load(l, "ulRender")?,
            purge_memory: load(l, "ulPurgeMemory")?,
            create_session: load(l, "ulCreateSession")?,
            destroy_session: load(l, "ulDestroySession")?,
            create_view_config: load(l, "ulCreateViewConfig")?,
            destroy_view_config: load(l, "ulDestroyViewConfig")?,
            view_config_set_is_accelerated: load(l, "ulViewConfigSetIsAccelerated")?,
            view_config_set_initial_device_scale: load(l, "ulViewConfigSetInitialDeviceScale")?,
            create_view: load(l, "ulCreateView")?,
            destroy_view: load(l, "ulDestroyView")?,
            view_load_url: load(l, "ulViewLoadURL")?,
            view_resize: load(l, "ulViewResize")?,
            view_get_url: load(l, "ulViewGetURL")?,
            view_get_title: load(l, "ulViewGetTitle")?,
            view_is_loading: load(l, "ulViewIsLoading")?,
            view_can_go_back: load(l, "ulViewCanGoBack")?,
            view_can_go_forward: load(l, "ulViewCanGoForward")?,
            view_go_back: load(l, "ulViewGoBack")?,
            view_go_forward: load(l, "ulViewGoForward")?,
            view_reload: load(l, "ulViewReload")?,
            view_stop: load(l, "ulViewStop")?,
            view_focus: load(l, "ulViewFocus")?,
            view_unfocus: load(l, "ulViewUnfocus")?,
            view_get_surface: load(l, "ulViewGetSurface")?,
            surface_get_dirty_bounds: load(l, "ulSurfaceGetDirtyBounds")?,
            surface_clear_dirty_bounds: load(l, "ulSurfaceClearDirtyBounds")?,
            bitmap_surface_get_bitmap: load(l, "ulBitmapSurfaceGetBitmap")?,
            bitmap_lock_pixels: load(l, "ulBitmapLockPixels")?,
            bitmap_unlock_pixels: load(l, "ulBitmapUnlockPixels")?,
            bitmap_get_width: load(l, "ulBitmapGetWidth")?,
            bitmap_get_height: load(l, "ulBitmapGetHeight")?,
            bitmap_get_row_bytes: load(l, "ulBitmapGetRowBytes")?,
            bitmap_get_size: load(l, "ulBitmapGetSize")?,
            create_string_utf8: load(l, "ulCreateStringUTF8")?,
            destroy_string: load(l, "ulDestroyString")?,
            string_get_data: load(l, "ulStringGetData")?,
            string_get_length: load(l, "ulStringGetLength")?,
            create_mouse_event: load(l, "ulCreateMouseEvent")?,
            destroy_mouse_event: load(l, "ulDestroyMouseEvent")?,
            view_fire_mouse_event: load(l, "ulViewFireMouseEvent")?,
            create_scroll_event: load(l, "ulCreateScrollEvent")?,
            destroy_scroll_event: load(l, "ulDestroyScrollEvent")?,
            view_fire_scroll_event: load(l, "ulViewFireScrollEvent")?,
            create_key_event_windows: load(l, "ulCreateKeyEventWindows")?,
            destroy_key_event: load(l, "ulDestroyKeyEvent")?,
            view_fire_key_event: load(l, "ulViewFireKeyEvent")?,
            enable_platform_font_loader: load(l, "ulEnablePlatformFontLoader")?,
            enable_platform_file_system: load(l, "ulEnablePlatformFileSystem")?,
            enable_default_logger: load(l, "ulEnableDefaultLogger")?,
            _libs: libs,
        })
    }

    /// ULString temporal que se destruye al salir de alcance.
    fn string(&self, s: &str) -> Result<UlString<'_>, Status> {
        // SAFETY: ptr/len validos durante la llamada; Ultralight copia el texto.
        let h = unsafe { (self.create_string_utf8)(s.as_ptr(), s.len()) };
        if h.is_null() { Err(Status::EngineFailure) } else { Ok(UlString { api: self, h }) }
    }

    /// Copia una ULString prestada (propiedad de la vista) a String.
    fn read(&self, h: H) -> String {
        if h.is_null() { return String::new(); }
        // SAFETY: h es una ULString viva devuelta por Ultralight en esta misma llamada.
        unsafe {
            let (p, n) = ((self.string_get_data)(h), (self.string_get_length)(h));
            if p.is_null() || n == 0 { return String::new(); }
            String::from_utf8_lossy(std::slice::from_raw_parts(p, n)).into_owned()
        }
    }
}

struct UlString<'a> { api: &'a Api, h: H }
impl Drop for UlString<'_> {
    fn drop(&mut self) { unsafe { (self.api.destroy_string)(self.h) } }
}

/// Desbloquea el bitmap aunque la copia falle.
struct PixelLock<'a> { api: &'a Api, bitmap: H }
impl Drop for PixelLock<'_> {
    fn drop(&mut self) { unsafe { (self.api.bitmap_unlock_pixels)(self.bitmap) } }
}

// ───────────────────────────── Estado del motor (confinado a un hilo) ─────────────────────────────

struct View { raw: H, blocked: bool }

struct Engine { api: Api, renderer: H, session: H, private_session: H, views: HashMap<u64, View>, next_id: u64 }

thread_local! { static ENGINE: RefCell<Option<Engine>> = const { RefCell::new(None) }; }
static OWNER: OnceLock<ThreadId> = OnceLock::new();

fn with_engine<T>(f: impl FnOnce(&mut Engine) -> Result<T, Status>) -> Result<T, Status> {
    match OWNER.get() {
        None => return Err(Status::NotInitialized),
        Some(t) if *t != thread::current().id() => return Err(Status::WrongThread),
        _ => {}
    }
    ENGINE.with(|cell| {
        let mut b = cell.try_borrow_mut().map_err(|_| Status::EngineFailure)?;
        f(b.as_mut().ok_or(Status::NotInitialized)?)
    })
}

impl Engine {
    fn view(&self, id: u64) -> Result<&View, Status> { self.views.get(&id).ok_or(Status::NotFound) }

    fn create(sdk_dir: &str, cache_dir: &str) -> Result<Engine, Status> {
        let api = Api::load(Path::new(sdk_dir))?;
        unsafe {
            (api.enable_platform_font_loader)();
            let base = api.string(sdk_dir)?;
            (api.enable_platform_file_system)(base.h);
            let log = api.string(&Path::new(cache_dir).join("ultralight.log").to_string_lossy())?;
            (api.enable_default_logger)(log.h);

            let config = (api.create_config)();
            if config.is_null() { return Err(Status::EngineFailure); }
            let prefix = api.string("resources/")?;
            let cache = api.string(cache_dir)?;
            (api.config_set_resource_path_prefix)(config, prefix.h);
            (api.config_set_cache_path)(config, cache.h);
            let renderer = (api.create_renderer)(config);
            (api.destroy_config)(config); // el renderer copia la configuracion
            if renderer.is_null() { return Err(Status::EngineFailure); }

            let name = api.string("zhaitos-lite")?;
            let pname = api.string("zhaitos-lite-private")?;
            let session = (api.create_session)(renderer, true, name.h);
            let private_session = (api.create_session)(renderer, false, pname.h);
            if session.is_null() || private_session.is_null() { return Err(Status::EngineFailure); }
            drop((base, log, prefix, cache, name, pname));
            Ok(Engine { api, renderer, session, private_session, views: HashMap::new(), next_id: 1 })
        }
    }

    fn tick(&mut self) {
        unsafe {
            (self.api.update)(self.renderer);
            for v in self.views.values_mut() {
                if !v.blocked && is_insecure(&self.api.read((self.api.view_get_url)(v.raw))) {
                    (self.api.view_stop)(v.raw);
                    v.blocked = true;
                }
            }
            (self.api.render)(self.renderer);
        }
    }

    fn copy_pixels(&self, id: u64, dst: *mut u8, dst_stride: usize, dst_w: u32, dst_h: u32)
        -> Result<(u32, u32, Option<IntRect>), Status> {
        let v = self.view(id)?;
        let a = &self.api;
        unsafe {
            let surface = (a.view_get_surface)(v.raw);
            if surface.is_null() { return Err(Status::EngineFailure); }
            let bitmap = (a.bitmap_surface_get_bitmap)(surface);
            if bitmap.is_null() { return Err(Status::EngineFailure); }
            let (bw, bh) = ((a.bitmap_get_width)(bitmap), (a.bitmap_get_height)(bitmap));
            if bw != dst_w || bh != dst_h { return Ok((bw, bh, None)); } // C# redimensiona y reintenta
            let Some(dirty) = clamp_rect((a.surface_get_dirty_bounds)(surface), bw, bh) else { return Ok((bw, bh, None)); };

            let row = (a.bitmap_get_row_bytes)(bitmap) as usize;
            let need_src = row.checked_mul(bh as usize).ok_or(Status::LimitExceeded)?;
            let need_dst = dst_stride.checked_mul(bh as usize).ok_or(Status::LimitExceeded)?;
            if row < bw as usize * BPP || (a.bitmap_get_size)(bitmap) < need_src || dst_stride < bw as usize * BPP {
                return Err(Status::BufferTooSmall);
            }
            if dst.is_null() { return Err(Status::NullPointer); }

            let px = (a.bitmap_lock_pixels)(bitmap) as *const u8;
            let _lock = PixelLock { api: a, bitmap };
            if px.is_null() { return Err(Status::EngineFailure); }
            // SAFETY: tamanos verificados arriba; el bitmap esta bloqueado y el destino lo aporta C# (LockBits).
            let src = std::slice::from_raw_parts(px, need_src);
            let out = std::slice::from_raw_parts_mut(dst, need_dst);
            copy_rect(src, row, out, dst_stride, dirty)?;
            drop(_lock);
            (a.surface_clear_dirty_bounds)(surface);
            Ok((bw, bh, Some(dirty)))
        }
    }

    fn destroy_all(self) {
        unsafe {
            for (_, v) in self.views { (self.api.destroy_view)(v.raw); }
            (self.api.destroy_session)(self.session);
            (self.api.destroy_session)(self.private_session);
            (self.api.destroy_renderer)(self.renderer);
        }
        // Las DLL no se descargan: Ultralight solo admite un renderer por proceso.
        std::mem::forget(self.api._libs);
    }
}

// ───────────────────────────── FFI ─────────────────────────────

/// Inicializa en el hilo que llama (debe ser el hilo de la interfaz). Idempotente en ese hilo.
#[no_mangle]
pub unsafe extern "C" fn zh_ul_init(sdk_dir: *const u8, sdk_len: usize, cache_dir: *const u8, cache_len: usize) -> i32 {
    guard(|| unsafe {
        let (sdk, cache) = (text(sdk_dir, sdk_len)?, text(cache_dir, cache_len)?);
        if let Some(t) = OWNER.get() {
            if *t != thread::current().id() { return Err(Status::WrongThread); }
            return ENGINE.with(|c| if c.borrow().is_some() { Ok(()) } else { Err(Status::EngineFailure) });
        }
        let engine = Engine::create(sdk, cache)?;
        OWNER.set(thread::current().id()).map_err(|_| Status::WrongThread)?;
        ENGINE.with(|c| *c.borrow_mut() = Some(engine));
        Ok(())
    })
}

/// Actualiza temporizadores/red/JS y pinta todas las vistas. Llamar ~60 veces por segundo.
#[no_mangle]
pub extern "C" fn zh_ul_tick() -> i32 { guard(|| with_engine(|e| { e.tick(); Ok(()) })) }

#[no_mangle]
pub extern "C" fn zh_ul_purge_memory() -> i32 {
    guard(|| with_engine(|e| { unsafe { (e.api.purge_memory)(e.renderer) }; Ok(()) }))
}

/// Libera vistas y renderer. No se puede reinicializar en el mismo proceso.
#[no_mangle]
pub extern "C" fn zh_ul_shutdown() -> i32 {
    guard(|| {
        with_engine(|_| Ok(()))?;
        let e = ENGINE.with(|c| c.try_borrow_mut().map(|mut b| b.take()).map_err(|_| Status::EngineFailure))?;
        if let Some(e) = e { e.destroy_all(); }
        Ok(())
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_ul_view_create(width: u32, height: u32, device_scale: f64, private_session: u8, out_id: *mut u64) -> i32 {
    guard(|| unsafe {
        check_dims(width, height)?;
        if !device_scale.is_finite() || !(0.5..=4.0).contains(&device_scale) { return Err(Status::InvalidArgument); }
        let id = with_engine(|e| {
            let a = &e.api;
            let cfg = (a.create_view_config)();
            if cfg.is_null() { return Err(Status::EngineFailure); }
            (a.view_config_set_is_accelerated)(cfg, false); // renderer CPU: pixeles en memoria
            (a.view_config_set_initial_device_scale)(cfg, device_scale);
            let session = if private_session != 0 { e.private_session } else { e.session };
            let raw = (a.create_view)(e.renderer, width, height, cfg, session);
            (a.destroy_view_config)(cfg);
            if raw.is_null() { return Err(Status::EngineFailure); }
            let id = e.next_id;
            e.next_id += 1;
            e.views.insert(id, View { raw, blocked: false });
            Ok(id)
        })?;
        put(out_id, id)
    })
}

#[no_mangle]
pub extern "C" fn zh_ul_view_destroy(id: u64) -> i32 {
    guard(|| with_engine(|e| {
        let v = e.views.remove(&id).ok_or(Status::NotFound)?;
        unsafe { (e.api.destroy_view)(v.raw) };
        Ok(())
    }))
}

/// Solo HTTPS (misma normalizacion que la boveda). Devuelve `Blocked` si no cumple.
#[no_mangle]
pub unsafe extern "C" fn zh_ul_view_load_url(id: u64, url: *const u8, url_len: usize) -> i32 {
    guard(|| unsafe {
        let url = text(url, url_len)?.trim();
        if origin::normalize(url).is_err() { return Err(Status::Blocked); }
        with_engine(|e| {
            let raw = e.view(id)?.raw;
            let s = e.api.string(url)?;
            (e.api.view_load_url)(raw, s.h);
            drop(s);
            if let Some(v) = e.views.get_mut(&id) { v.blocked = false; }
            Ok(())
        })
    })
}

#[no_mangle]
pub extern "C" fn zh_ul_view_resize(id: u64, width: u32, height: u32) -> i32 {
    guard(|| {
        check_dims(width, height)?;
        with_engine(|e| { unsafe { (e.api.view_resize)(e.view(id)?.raw, width, height) }; Ok(()) })
    })
}

pub const NAV_BACK: u32 = 0;
pub const NAV_FORWARD: u32 = 1;
pub const NAV_RELOAD: u32 = 2;
pub const NAV_STOP: u32 = 3;
pub const NAV_FOCUS: u32 = 4;
pub const NAV_UNFOCUS: u32 = 5;

#[no_mangle]
pub extern "C" fn zh_ul_view_nav(id: u64, op: u32) -> i32 {
    guard(|| with_engine(|e| {
        let (a, raw) = (&e.api, e.view(id)?.raw);
        let f = match op {
            NAV_BACK => a.view_go_back, NAV_FORWARD => a.view_go_forward, NAV_RELOAD => a.view_reload,
            NAV_STOP => a.view_stop, NAV_FOCUS => a.view_focus, NAV_UNFOCUS => a.view_unfocus,
            _ => return Err(Status::InvalidArgument),
        };
        unsafe { f(raw) };
        Ok(())
    }))
}

/// bit0 cargando · bit1 puede ir atras · bit2 puede ir adelante · bit3 bloqueada (redireccion a http)
#[no_mangle]
pub unsafe extern "C" fn zh_ul_view_state(id: u64, out_flags: *mut u32) -> i32 {
    guard(|| unsafe {
        let flags = with_engine(|e| {
            let v = e.view(id)?;
            let a = &e.api;
            Ok(((a.view_is_loading)(v.raw) as u32) | (((a.view_can_go_back)(v.raw) as u32) << 1)
                | (((a.view_can_go_forward)(v.raw) as u32) << 2) | ((v.blocked as u32) << 3))
        })?;
        put(out_flags, flags)
    })
}

/// which: 0 = URL, 1 = titulo. Protocolo de bufer igual que en el resto del ABI.
#[no_mangle]
pub unsafe extern "C" fn zh_ul_view_get_text(id: u64, which: u32, out: *mut u8, cap: usize, written: *mut usize) -> i32 {
    guard(|| unsafe {
        let s = with_engine(|e| {
            let raw = e.view(id)?.raw;
            Ok(match which {
                0 => e.api.read((e.api.view_get_url)(raw)),
                1 => e.api.read((e.api.view_get_title)(raw)),
                _ => return Err(Status::InvalidArgument),
            })
        })?;
        write_out(s.as_bytes(), out, cap, written)
    })
}

/// Copia solo la zona sucia al bufer BGRA de C# (`dst_stride * dst_h` bytes).
/// Si el tamano no coincide, devuelve Ok con `out_has_dirty = 0` y el tamano real en `out_w/out_h`.
#[no_mangle]
pub unsafe extern "C" fn zh_ul_view_copy_pixels(id: u64, dst: *mut u8, dst_stride: usize, dst_w: u32, dst_h: u32,
                                                out_w: *mut u32, out_h: *mut u32, out_dirty: *mut IntRect,
                                                out_has_dirty: *mut u8) -> i32 {
    guard(|| unsafe {
        let (w, h, dirty) = with_engine(|e| e.copy_pixels(id, dst, dst_stride, dst_w, dst_h))?;
        put(out_w, w)?;
        put(out_h, h)?;
        put(out_has_dirty, dirty.is_some() as u8)?;
        put(out_dirty, dirty.unwrap_or_default())
    })
}

/// kind: 0 mover, 1 pulsar, 2 soltar · button: 0 ninguno, 1 izq, 2 central, 3 der
#[no_mangle]
pub extern "C" fn zh_ul_view_mouse(id: u64, kind: i32, x: i32, y: i32, button: i32) -> i32 {
    guard(|| {
        if !(0..=2).contains(&kind) || !(0..=3).contains(&button) { return Err(Status::InvalidArgument); }
        with_engine(|e| unsafe {
            let (a, raw) = (&e.api, e.view(id)?.raw);
            let ev = (a.create_mouse_event)(kind, x, y, button);
            if ev.is_null() { return Err(Status::EngineFailure); }
            (a.view_fire_mouse_event)(raw, ev);
            (a.destroy_mouse_event)(ev);
            Ok(())
        })
    })
}

/// kind: 0 por pixeles, 1 por pagina
#[no_mangle]
pub extern "C" fn zh_ul_view_scroll(id: u64, kind: i32, dx: i32, dy: i32) -> i32 {
    guard(|| {
        if !(0..=1).contains(&kind) { return Err(Status::InvalidArgument); }
        with_engine(|e| unsafe {
            let (a, raw) = (&e.api, e.view(id)?.raw);
            let ev = (a.create_scroll_event)(kind, dx, dy);
            if ev.is_null() { return Err(Status::EngineFailure); }
            (a.view_fire_scroll_event)(raw, ev);
            (a.destroy_scroll_event)(ev);
            Ok(())
        })
    })
}

/// kind: 0 KeyDown, 1 KeyUp, 2 RawKeyDown, 3 Char (mensajes WM_* sin traducir)
#[no_mangle]
pub extern "C" fn zh_ul_view_key_windows(id: u64, kind: i32, wparam: usize, lparam: isize, is_system: u8) -> i32 {
    guard(|| {
        if !(0..=3).contains(&kind) { return Err(Status::InvalidArgument); }
        with_engine(|e| unsafe {
            let (a, raw) = (&e.api, e.view(id)?.raw);
            let ev = (a.create_key_event_windows)(kind, wparam, lparam, is_system != 0);
            if ev.is_null() { return Err(Status::EngineFailure); }
            (a.view_fire_key_event)(raw, ev);
            (a.destroy_key_event)(ev);
            Ok(())
        })
    })
}

/// Comprueba si el SDK existe sin inicializar nada (para mostrar/ocultar el modo ligero).
#[no_mangle]
pub unsafe extern "C" fn zh_ul_probe(sdk_dir: *const u8, sdk_len: usize) -> i32 {
    guard(|| unsafe {
        let dir = text(sdk_dir, sdk_len)?;
        if OWNER.get().is_some() { return Ok(()); }
        Api::load(Path::new(dir)).map(|api| std::mem::forget(api._libs))
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn recorte_de_rectangulos() {
        let r = IntRect { left: -5, top: -5, right: 50, bottom: 50 };
        assert_eq!(clamp_rect(r, 10, 20), Some(IntRect { left: 0, top: 0, right: 10, bottom: 20 }));
        assert_eq!(clamp_rect(IntRect { left: 5, top: 5, right: 5, bottom: 9 }, 10, 10), None);
        assert_eq!(clamp_rect(IntRect { left: i32::MIN, top: 0, right: i32::MAX, bottom: 1 }, 3, 3),
                   Some(IntRect { left: 0, top: 0, right: 3, bottom: 1 }));
    }

    #[test]
    fn copia_solo_zona_sucia_con_strides_distintos() {
        let (w, h) = (4usize, 3usize);
        let src_stride = w * 4 + 8; // relleno al final de cada fila
        let src: Vec<u8> = (0..src_stride * h).map(|i| (i % 251) as u8).collect();
        let mut dst = vec![0u8; w * 4 * h];
        let r = IntRect { left: 1, top: 1, right: 3, bottom: 3 };
        copy_rect(&src, src_stride, &mut dst, w * 4, r).unwrap();
        for y in 0..h { for x in 0..w { for c in 0..4 {
            let d = dst[y * w * 4 + x * 4 + c];
            let inside = (1..3).contains(&x) && (1..3).contains(&y);
            assert_eq!(d, if inside { src[y * src_stride + x * 4 + c] } else { 0 });
        }}}
    }

    #[test]
    fn copia_fuera_de_rango_falla_sin_panic() {
        let src = vec![0u8; 16];
        let mut dst = vec![0u8; 16];
        let r = IntRect { left: 0, top: 0, right: 4, bottom: 2 };
        assert_eq!(copy_rect(&src, 16, &mut dst, 16, r), Err(Status::BufferTooSmall));
    }

    #[test]
    fn politica_de_esquema_y_dimensiones() {
        assert!(is_insecure("HTTP://x.com"));
        assert!(!is_insecure("https://x.com"));
        assert!(!is_insecure("about:blank"));
        assert!(!is_insecure("ñandú"));
        assert_eq!(check_dims(0, 10), Err(Status::InvalidArgument));
        assert_eq!(check_dims(MAX_DIMENSION + 1, 10), Err(Status::InvalidArgument));
    }

    #[test]
    fn sin_inicializar_responde_con_codigo() {
        assert_eq!(zh_ul_tick(), Status::NotInitialized as i32);
        assert_eq!(zh_ul_view_destroy(1), Status::NotInitialized as i32);
        let d = b"/ruta/que/no/existe";
        assert_eq!(unsafe { zh_ul_probe(d.as_ptr(), d.len()) }, Status::EngineUnavailable as i32);
    }
}
