//! Limite FFI (ABI C, v2).
//! Reglas de memoria:
//! * Rust nunca entrega memoria propia salvo el handle opaco de sesion (liberar con `zh_session_free`).
//! * Las salidas se escriben en buferes del llamador; `*written` informa el tamano necesario
//!   incluso cuando se devuelve `BufferTooSmall`.
//! * Ningun panic cruza el limite: todo pasa por `guard` (catch_unwind) y vuelve como codigo.
//! * Entradas `(ptr, len)`: se admite `ptr` nulo solo si `len == 0`.
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::slice;
use std::sync::Mutex;

use crate::crypto::{self, KEY_LEN, MAC_LEN, NONCE_LEN, TAG_LEN};
use crate::origin;
use crate::policy::{self, SaveContext};
use crate::netfilter::NetEngine;
use crate::state::Session;
use crate::{Status, ABI_VERSION};

pub(crate) fn guard(f: impl FnOnce() -> Result<(), Status>) -> i32 {
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(Ok(())) => Status::Ok as i32,
        Ok(Err(s)) => s as i32,
        Err(_) => Status::Panic as i32,
    }
}

/// # Safety: `p` debe apuntar a `len` bytes legibles durante la llamada.
pub(crate) unsafe fn input<'a>(p: *const u8, len: usize) -> Result<&'a [u8], Status> {
    if len == 0 { return Ok(&[]); }
    if p.is_null() { return Err(Status::NullPointer); }
    if len > isize::MAX as usize { return Err(Status::InvalidArgument); }
    // SAFETY: garantizado por el llamador (ver contrato).
    Ok(unsafe { slice::from_raw_parts(p, len) })
}

/// # Safety: `p` debe apuntar a `len` bytes escribibles y no solapados con las entradas.
pub(crate) unsafe fn output<'a>(p: *mut u8, len: usize) -> Result<&'a mut [u8], Status> {
    if len == 0 { return Ok(&mut []); }
    if p.is_null() { return Err(Status::NullPointer); }
    if len > isize::MAX as usize { return Err(Status::InvalidArgument); }
    // SAFETY: garantizado por el llamador (ver contrato).
    Ok(unsafe { slice::from_raw_parts_mut(p, len) })
}

pub(crate) unsafe fn text<'a>(p: *const u8, len: usize) -> Result<&'a str, Status> {
    std::str::from_utf8(unsafe { input(p, len) }?).map_err(|_| Status::InvalidUtf8)
}

pub(crate) unsafe fn fixed<'a, const N: usize>(p: *mut u8) -> Result<&'a mut [u8; N], Status> {
    if p.is_null() { return Err(Status::NullPointer); }
    // SAFETY: el llamador garantiza N bytes escribibles.
    Ok(unsafe { &mut *(p as *mut [u8; N]) })
}

pub(crate) unsafe fn put<T>(p: *mut T, v: T) -> Result<(), Status> {
    if p.is_null() { return Err(Status::NullPointer); }
    // SAFETY: puntero no nulo y alineado provisto por el llamador.
    unsafe { p.write(v) };
    Ok(())
}

pub(crate) unsafe fn write_out(src: &[u8], out: *mut u8, cap: usize, written: *mut usize) -> Result<(), Status> {
    unsafe { put(written, src.len()) }?;
    if cap < src.len() { return Err(Status::BufferTooSmall); }
    unsafe { output(out, src.len()) }?.copy_from_slice(src);
    Ok(())
}

#[no_mangle]
pub extern "C" fn zh_abi_version() -> u32 { ABI_VERSION }

// ───────────────────────────── Origen y politica ─────────────────────────────

/// Devuelve Ok y `origin_error = 0` si es valido; Ok y `origin_error > 0` si la URL se rechaza.
#[no_mangle]
pub unsafe extern "C" fn zh_origin_normalize(url: *const u8, url_len: usize, out: *mut u8, cap: usize,
                                             written: *mut usize, origin_error: *mut i32) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        match origin::normalize(text(url, url_len)?) {
            Ok(o) => { put(origin_error, 0)?; write_out(o.as_bytes(), out, cap, written) }
            Err(e) => put(origin_error, e as i32),
        }
    })
}

pub const CTX_PRIVATE: u32 = 1;
pub const CTX_TOP_LEVEL: u32 = 2;
pub const CTX_CERT_VALID: u32 = 4;
pub const CTX_FLAGGED_UNSAFE: u32 = 8;

#[no_mangle]
pub unsafe extern "C" fn zh_policy_evaluate(page: *const u8, page_len: usize, action: *const u8, action_len: usize,
                                            has_action: u8, flags: u32, out_allowed: *mut u8, out_reason: *mut i32,
                                            out_confirm: *mut u8, out_origin_error: *mut i32) -> i32 {
    guard(|| unsafe {
        let page = text(page, page_len)?;
        let action = if has_action != 0 { Some(text(action, action_len)?) } else { None };
        let d = policy::evaluate(&SaveContext {
            page_url: page,
            form_action_url: action,
            is_private_window: flags & CTX_PRIVATE != 0,
            is_top_level_frame: flags & CTX_TOP_LEVEL != 0,
            certificate_valid: flags & CTX_CERT_VALID != 0,
            navigation_flagged_unsafe: flags & CTX_FLAGGED_UNSAFE != 0,
        });
        put(out_allowed, d.allowed as u8)?;
        put(out_reason, d.reason as i32)?;
        put(out_confirm, d.requires_confirmation as u8)?;
        put(out_origin_error, d.origin_error.map_or(0, |e| e as i32))
    })
}

// ───────────────────────────── Criptografia ─────────────────────────────

/// Escribe 96 bytes: cifrado | indice | integridad. El llamador debe borrarlos tras usarlos.
#[no_mangle]
pub unsafe extern "C" fn zh_vault_derive_keys(master: *const u8, master_len: usize, salt: *const u8,
                                              salt_len: usize, out96: *mut u8) -> i32 {
    guard(|| unsafe {
        let k = crypto::derive_keys(input(master, master_len)?, input(salt, salt_len)?)?;
        let out = fixed::<{ KEY_LEN * 3 }>(out96)?;
        out[..32].copy_from_slice(&k.encryption[..]);
        out[32..64].copy_from_slice(&k.index[..]);
        out[64..].copy_from_slice(&k.integrity[..]);
        Ok(())
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_aead_seal(key: *const u8, key_len: usize, pt: *const u8, pt_len: usize,
                                      aad: *const u8, aad_len: usize, out_nonce12: *mut u8,
                                      out_tag16: *mut u8, out_ct: *mut u8, ct_len: usize) -> i32 {
    guard(|| unsafe {
        crypto::seal(input(key, key_len)?, input(pt, pt_len)?, input(aad, aad_len)?,
                     fixed::<NONCE_LEN>(out_nonce12)?, fixed::<TAG_LEN>(out_tag16)?, output(out_ct, ct_len)?)
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_aead_open(key: *const u8, key_len: usize, nonce: *const u8, nonce_len: usize,
                                      tag: *const u8, tag_len: usize, ct: *const u8, ct_len: usize,
                                      aad: *const u8, aad_len: usize, out_pt: *mut u8, pt_len: usize) -> i32 {
    guard(|| unsafe {
        crypto::open(input(key, key_len)?, input(nonce, nonce_len)?, input(tag, tag_len)?,
                     input(ct, ct_len)?, input(aad, aad_len)?, output(out_pt, pt_len)?)
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_hmac_sha256(key: *const u8, key_len: usize, data: *const u8, data_len: usize,
                                        out32: *mut u8) -> i32 {
    guard(|| unsafe { crypto::hmac_sha256(input(key, key_len)?, input(data, data_len)?, fixed::<MAC_LEN>(out32)?) })
}

/// `out_equal` = 1 si coincide (comparacion en tiempo constante).
#[no_mangle]
pub unsafe extern "C" fn zh_hmac_verify(key: *const u8, key_len: usize, data: *const u8, data_len: usize,
                                        expected: *const u8, expected_len: usize, out_equal: *mut u8) -> i32 {
    guard(|| unsafe {
        let ok = crypto::hmac_verify(input(key, key_len)?, input(data, data_len)?, input(expected, expected_len)?)?;
        put(out_equal, ok as u8)
    })
}

// ───────────────────────────── Estado de sesion ─────────────────────────────

pub struct SessionHandle(Mutex<Session>);

unsafe fn session<'a>(h: *mut SessionHandle) -> Result<&'a Mutex<Session>, Status> {
    if h.is_null() { return Err(Status::NullPointer); }
    // SAFETY: handle creado por zh_session_new y vivo hasta zh_session_free.
    Ok(unsafe { &(*h).0 })
}

fn with<T>(m: &Mutex<Session>, f: impl FnOnce(&mut Session) -> Result<T, Status>) -> Result<T, Status> {
    let mut g = m.lock().map_err(|_| Status::LockPoisoned)?;
    f(&mut g)
}

/// Devuelve nulo solo si ocurre un error interno.
#[no_mangle]
pub extern "C" fn zh_session_new() -> *mut SessionHandle {
    catch_unwind(|| Box::into_raw(Box::new(SessionHandle(Mutex::new(Session::new())))))
        .unwrap_or(std::ptr::null_mut())
}

/// # Safety: llamar una sola vez por handle; nulo se ignora.
#[no_mangle]
pub unsafe extern "C" fn zh_session_free(h: *mut SessionHandle) {
    if !h.is_null() {
        let _ = catch_unwind(AssertUnwindSafe(|| drop(unsafe { Box::from_raw(h) })));
    }
}

#[no_mangle]
pub unsafe extern "C" fn zh_session_open_tab(h: *mut SessionHandle, url: *const u8, url_len: usize,
                                             title: *const u8, title_len: usize, out_id: *mut u64) -> i32 {
    guard(|| unsafe {
        let (u, t) = (text(url, url_len)?, text(title, title_len)?);
        let id = with(session(h)?, |s| s.open_tab(u, t))?;
        put(out_id, id)
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_session_update(h: *mut SessionHandle, id: u64, url: *const u8, url_len: usize,
                                           title: *const u8, title_len: usize) -> i32 {
    guard(|| unsafe {
        let (u, t) = (text(url, url_len)?, text(title, title_len)?);
        with(session(h)?, |s| s.update(id, u, t))
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_session_set_flags(h: *mut SessionHandle, id: u64, flags: u32) -> i32 {
    guard(|| unsafe { with(session(h)?, |s| s.set_flags(id, flags)) })
}

#[no_mangle]
pub unsafe extern "C" fn zh_session_activate(h: *mut SessionHandle, id: u64) -> i32 {
    guard(|| unsafe { with(session(h)?, |s| s.activate(id)) })
}

#[no_mangle]
pub unsafe extern "C" fn zh_session_close(h: *mut SessionHandle, id: u64) -> i32 {
    guard(|| unsafe { with(session(h)?, |s| s.close(id)) })
}

#[no_mangle]
pub unsafe extern "C" fn zh_session_count(h: *mut SessionHandle, out_count: *mut usize) -> i32 {
    guard(|| unsafe {
        let n = with(session(h)?, |s| Ok(s.len()))?;
        put(out_count, n)
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_session_export(h: *mut SessionHandle, out: *mut u8, cap: usize, written: *mut usize) -> i32 {
    guard(|| unsafe {
        let json = with(session(h)?, |s| s.to_json())?;
        write_out(&json, out, cap, written)
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_session_import(h: *mut SessionHandle, json: *const u8, json_len: usize) -> i32 {
    guard(|| unsafe {
        let data = input(json, json_len)?;
        with(session(h)?, |s| s.load_json(data))
    })
}

// ───────────────────────────── Motor de bloqueo de red (Fase 4) ─────────────────────────────

/// Limite defensivo para el texto de listas (las listas reales suman unas pocas decenas de MB).
pub const MAX_FILTER_BYTES: usize = 256 * 1024 * 1024;
pub const NO_RULE: u32 = u32::MAX;

/// Motor inmutable: se puede consultar desde varios hilos a la vez.
pub struct NetHandle(NetEngine);

unsafe fn net<'a>(h: *const NetHandle) -> Result<&'a NetEngine, Status> {
    if h.is_null() { return Err(Status::NullPointer); }
    // SAFETY: handle de zh_net_build vivo hasta zh_net_free (SafeHandle en C# lo garantiza).
    Ok(unsafe { &(*h).0 })
}

/// `lines` y `bad`: texto UTF-8 separado por '\n'.
#[no_mangle]
pub unsafe extern "C" fn zh_net_build(lines: *const u8, lines_len: usize, bad: *const u8, bad_len: usize,
                                      out_handle: *mut *mut NetHandle) -> i32 {
    guard(|| unsafe {
        put(out_handle, std::ptr::null_mut())?;
        if lines_len > MAX_FILTER_BYTES || bad_len > MAX_FILTER_BYTES { return Err(Status::LimitExceeded); }
        let (lines, bad) = (text(lines, lines_len)?, text(bad, bad_len)?);
        let bad: std::collections::HashSet<&str> = bad.split('\n').map(str::trim).filter(|s| !s.is_empty()).collect();
        let engine = NetEngine::build(lines.split('\n'), &bad);
        put(out_handle, Box::into_raw(Box::new(NetHandle(engine))))
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_net_free(h: *mut NetHandle) {
    if !h.is_null() {
        let _ = catch_unwind(AssertUnwindSafe(|| drop(unsafe { Box::from_raw(h) })));
    }
}

/// `out_rule` = NO_RULE si la peticion puede pasar.
#[no_mangle]
pub unsafe extern "C" fn zh_net_should_block(h: *const NetHandle, url: *const u8, url_len: usize, page_host: *const u8,
                                             page_len: usize, req_type: u16, out_rule: *mut u32) -> i32 {
    guard(|| unsafe {
        put(out_rule, NO_RULE)?;
        let e = net(h)?;
        let (u, p) = (text(url, url_len)?, text(page_host, page_len)?);
        if u.len() > crate::origin::MAX_URL_LEN * 4 { return Ok(()); } // URLs enormes (data:...) no se filtran
        put(out_rule, e.should_block(u, p, req_type).unwrap_or(NO_RULE))
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_net_page_flags(h: *const NetHandle, url: *const u8, url_len: usize, page_host: *const u8,
                                           page_len: usize, out_flags: *mut u8) -> i32 {
    guard(|| unsafe {
        let e = net(h)?;
        put(out_flags, e.page_flags(text(url, url_len)?, text(page_host, page_len)?))
    })
}

/// `NotFound` si la regla no tiene $redirect.
#[no_mangle]
pub unsafe extern "C" fn zh_net_rule_redirect(h: *const NetHandle, rule: u32, out: *mut u8, cap: usize, written: *mut usize) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        let r = net(h)?.redirect(rule).ok_or(Status::NotFound)?;
        write_out(r.as_bytes(), out, cap, written)
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_net_stats(h: *const NetHandle, out_rules: *mut usize, out_skipped: *mut usize) -> i32 {
    guard(|| unsafe {
        let e = net(h)?;
        put(out_rules, e.net_count())?;
        put(out_skipped, e.skipped_count())
    })
}

// ───────────────────────────── Escudo de descargas (Fase 5) ─────────────────────────────

/// Riesgo por nombre (bits de `files::risk`). `out_legacy` = regla antigua de C# (para modo sombra).
#[no_mangle]
pub unsafe extern "C" fn zh_file_name_risk(path: *const u8, len: usize, out_flags: *mut u32, out_legacy: *mut u8) -> i32 {
    guard(|| unsafe {
        let p = text(path, len)?;
        if p.len() > 32 * 1024 { return Err(Status::LimitExceeded); }
        put(out_flags, crate::files::name_risk(p))?;
        put(out_legacy, crate::files::legacy_risky(p) as u8)
    })
}

/// SHA-256 (32 bytes) + riesgo por nombre y contenido + tamano, leyendo el archivo una sola vez.
#[no_mangle]
pub unsafe extern "C" fn zh_file_inspect(path: *const u8, len: usize, out_sha32: *mut u8, out_flags: *mut u32,
                                         out_size: *mut u64) -> i32 {
    guard(|| unsafe {
        let p = text(path, len)?;
        let r = crate::files::inspect(std::path::Path::new(p))?;
        fixed::<32>(out_sha32)?.copy_from_slice(&r.sha256);
        put(out_flags, r.flags)?;
        put(out_size, r.size)
    })
}

/// which: 0 = nombre seguro para cuarentena, 1 = URL limpia para el historial del Escudo.
#[no_mangle]
pub unsafe extern "C" fn zh_text_clean(which: u32, input_ptr: *const u8, len: usize, out: *mut u8, cap: usize,
                                       written: *mut usize) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        let s = text(input_ptr, len)?;
        let r = match which {
            0 => crate::files::safe_name(s),
            1 => crate::files::clean_log_url(s),
            _ => return Err(Status::InvalidArgument),
        };
        write_out(r.as_bytes(), out, cap, written)
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_text_has_hresult(input_ptr: *const u8, len: usize, out: *mut u8) -> i32 {
    guard(|| unsafe { put(out, crate::files::has_hresult(text(input_ptr, len)?) as u8) })
}

// ───────────────────────────── Datos: omnibox, ajustes, almacenamiento (Fase 6) ─────────────────────────────

/// `cands_json`: `[{"t":titulo,"u":url,"s":puntuacion}, ...]`. Escribe hasta `cap` indices en `out_idx`.
#[no_mangle]
pub unsafe extern "C" fn zh_omnibox_rank(cands_json: *const u8, cands_len: usize, query: *const u8, query_len: usize,
                                         out_idx: *mut u32, cap: usize, out_count: *mut usize) -> i32 {
    guard(|| unsafe {
        put(out_count, 0)?;
        if cands_len > 16 * 1024 * 1024 { return Err(Status::LimitExceeded); }
        let cands: Vec<crate::omnibox::Candidate> =
            serde_json::from_slice(input(cands_json, cands_len)?).map_err(|_| Status::InvalidArgument)?;
        let ranked = crate::omnibox::rank(&cands, text(query, query_len)?, cap);
        if ranked.is_empty() { return Ok(()); }
        if out_idx.is_null() { return Err(Status::NullPointer); }
        // SAFETY: el llamador aporta `cap` u32 escribibles; ranked.len() <= cap.
        std::slice::from_raw_parts_mut(out_idx, ranked.len()).copy_from_slice(&ranked);
        put(out_count, ranked.len())
    })
}

/// Valida `settings.json` (UTF-8). Devuelve el JSON corregido y el numero de correcciones.
#[no_mangle]
pub unsafe extern "C" fn zh_settings_sanitize(json: *const u8, len: usize, out: *mut u8, cap: usize, written: *mut usize,
                                              out_fixes: *mut u32) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        if len > 8 * 1024 * 1024 { return Err(Status::LimitExceeded); }
        let mut v: serde_json::Value = serde_json::from_slice(input(json, len)?).map_err(|_| Status::InvalidArgument)?;
        let fixes = crate::settings::sanitize(&mut v);
        put(out_fixes, fixes)?;
        let bytes = serde_json::to_vec(&v).map_err(|_| Status::InvalidArgument)?;
        write_out(&bytes, out, cap, written)
    })
}

/// Escritura atomica y duradera (temporal + sync + .bak + rename).
#[no_mangle]
pub unsafe extern "C" fn zh_store_write(path: *const u8, path_len: usize, data: *const u8, data_len: usize) -> i32 {
    guard(|| unsafe { crate::store::write_atomic(std::path::Path::new(text(path, path_len)?), input(data, data_len)?) })
}

// ───────────────────────────── Filtros cosmeticos y scriptlets (Fase 7) ─────────────────────────────

pub struct CosHandle(crate::cosmetic::CosEngine);

unsafe fn cos<'a>(h: *const CosHandle) -> Result<&'a crate::cosmetic::CosEngine, Status> {
    if h.is_null() { return Err(Status::NullPointer); }
    // SAFETY: handle de zh_cos_build vivo hasta zh_cos_free (SafeHandle en C#). Motor inmutable: Sync.
    Ok(unsafe { &(*h).0 })
}

#[no_mangle]
pub unsafe extern "C" fn zh_cos_build(lines: *const u8, len: usize, out_handle: *mut *mut CosHandle) -> i32 {
    guard(|| unsafe {
        put(out_handle, std::ptr::null_mut())?;
        if len > MAX_FILTER_BYTES { return Err(Status::LimitExceeded); }
        let e = crate::cosmetic::CosEngine::build(text(lines, len)?.split('\n'));
        put(out_handle, Box::into_raw(Box::new(CosHandle(e))))
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_cos_free(h: *mut CosHandle) {
    if !h.is_null() {
        let _ = catch_unwind(AssertUnwindSafe(|| drop(unsafe { Box::from_raw(h) })));
    }
}

#[derive(serde::Deserialize, Default)]
struct ClassIds { #[serde(default)] c: Vec<String>, #[serde(default)] i: Vec<String> }

/// kind: 0 selectores del sitio, 1 clases/ids genericos (`extra` = {"c":[..],"i":[..]}), 2 procedurales,
/// 3 scriptlets ([{host,name,args}]). Salida JSON.
#[no_mangle]
pub unsafe extern "C" fn zh_cos_query(h: *const CosHandle, kind: u32, host: *const u8, host_len: usize, flags: u8,
                                      extra: *const u8, extra_len: usize, out: *mut u8, cap: usize, written: *mut usize) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        let (e, host) = (cos(h)?, text(host, host_len)?);
        let json = match kind {
            0 => serde_json::to_vec(&e.host_selectors(host, flags)),
            1 => {
                if extra_len > 4 * 1024 * 1024 { return Err(Status::LimitExceeded); }
                let ci: ClassIds = if extra_len == 0 { ClassIds::default() }
                    else { serde_json::from_slice(input(extra, extra_len)?).map_err(|_| Status::InvalidArgument)? };
                serde_json::to_vec(&e.class_id_selectors(host, &ci.c, &ci.i, flags))
            }
            2 => serde_json::to_vec(&e.host_procedural(host, flags)),
            3 => serde_json::to_vec(&e.scriptlets_for(host)),
            _ => return Err(Status::InvalidArgument),
        }.map_err(|_| Status::InvalidArgument)?;
        write_out(&json, out, cap, written)
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_cos_has_scriptlets(h: *const CosHandle, host: *const u8, host_len: usize, out: *mut u8) -> i32 {
    guard(|| unsafe { put(out, cos(h)?.has_scriptlets(text(host, host_len)?) as u8) })
}

#[no_mangle]
pub unsafe extern "C" fn zh_cos_stats(h: *const CosHandle, out_cosmetic: *mut u32, out_scriptlets: *mut u32,
                                      out_procedural: *mut u32) -> i32 {
    guard(|| unsafe {
        let e = cos(h)?;
        put(out_cosmetic, e.cosmetic_count)?;
        put(out_scriptlets, e.scriptlet_count)?;
        put(out_procedural, e.procedural_count)
    })
}

// ───────────────────────────── Importacion e historial (Fase 8) ─────────────────────────────

#[derive(serde::Serialize)]
struct LoginOut<'a> { url: &'a str, user: &'a str, password: &'a str }

/// kind: 0 marcadores de Chromium (JSON), 1 marcadores HTML, 2 CSV de contrasenas.
/// Salida JSON. En el caso 2, si el CSV no es valido devuelve InvalidArgument y el motivo en la salida.
/// El bufer intermedio con contrasenas se borra de memoria al terminar.
#[no_mangle]
pub unsafe extern "C" fn zh_import_parse(kind: u32, data: *const u8, len: usize, out: *mut u8, cap: usize, written: *mut usize) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        if len > 256 * 1024 * 1024 { return Err(Status::LimitExceeded); }
        let bytes = input(data, len)?;
        let json = zeroize::Zeroizing::new(match kind {
            0 => serde_json::to_vec(&crate::importer::chromium_bookmarks(bytes)?),
            1 => serde_json::to_vec(&crate::importer::html_bookmarks(&String::from_utf8_lossy(bytes))),
            2 => {
                let text = zeroize::Zeroizing::new(String::from_utf8_lossy(bytes).into_owned());
                match crate::importer::password_csv(&text) {
                    Ok(list) => serde_json::to_vec(&list.iter()
                        .map(|l| LoginOut { url: &l.url, user: &l.user, password: &l.password }).collect::<Vec<_>>()),
                    Err(msg) => { let _ = write_out(msg.as_bytes(), out, cap, written); return Err(Status::InvalidArgument); }
                }
            }
            _ => return Err(Status::InvalidArgument),
        }.map_err(|_| Status::InvalidArgument)?);
        write_out(&json, out, cap, written)
    })
}

/// Contrasena de Chromium. result: 0 descifrada (texto en `out`), 1 App-Bound (v20), 2 no descifrable,
/// 3 formato DPAPI antiguo (debe descifrarlo C#). `key` puede ser nulo/vacio.
#[no_mangle]
pub unsafe extern "C" fn zh_import_chromium_decrypt(blob: *const u8, blob_len: usize, key: *const u8, key_len: usize,
                                                    out: *mut u8, cap: usize, written: *mut usize, result: *mut u32) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        let (b, k) = (input(blob, blob_len)?, input(key, key_len)?);
        use crate::importer::Blob;
        match crate::importer::chromium_decrypt(b, (!k.is_empty()).then_some(k)) {
            Blob::Plain(p) => { put(result, 0)?; write_out(&p, out, cap, written) }
            Blob::AppBound => put(result, 1),
            Blob::Undecryptable => put(result, 2),
            Blob::Legacy => put(result, 3),
        }
    })
}

/// `existing_json`/`incoming_json`: [["url", ticks], ...]. Escribe hasta `cap` indices (ver importer::merge_history).
#[no_mangle]
pub unsafe extern "C" fn zh_history_merge(existing_json: *const u8, existing_len: usize, incoming_json: *const u8,
                                          incoming_len: usize, max_items: u32, out_idx: *mut u32, cap: usize,
                                          out_count: *mut usize, out_added: *mut usize) -> i32 {
    guard(|| unsafe {
        put(out_count, 0)?;
        put(out_added, 0)?;
        if existing_len > 64 * 1024 * 1024 || incoming_len > 64 * 1024 * 1024 { return Err(Status::LimitExceeded); }
        let ex: Vec<(String, i64)> = serde_json::from_slice(input(existing_json, existing_len)?).map_err(|_| Status::InvalidArgument)?;
        let inc: Vec<(String, i64)> = serde_json::from_slice(input(incoming_json, incoming_len)?).map_err(|_| Status::InvalidArgument)?;
        let (order, added) = crate::importer::merge_history(&ex, &inc, max_items as usize);
        if order.len() > cap { return Err(Status::BufferTooSmall); }
        if !order.is_empty() {
            if out_idx.is_null() { return Err(Status::NullPointer); }
            // SAFETY: el llamador aporta `cap` u32 escribibles y order.len() <= cap.
            std::slice::from_raw_parts_mut(out_idx, order.len()).copy_from_slice(&order);
        }
        put(out_count, order.len())?;
        put(out_added, added)
    })
}

// ───────────────────────────── DNS cifrado y tunel (Fase 9) ─────────────────────────────

/// Parametro `dns=` (base64url) de la consulta DoH para `host`.
#[no_mangle]
pub unsafe extern "C" fn zh_dns_build_query(host: *const u8, host_len: usize, qtype: u16, out: *mut u8, cap: usize,
                                            written: *mut usize) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        let q = crate::dns::build_query(text(host, host_len)?, qtype)?;
        write_out(crate::dns::base64url(&q).as_bytes(), out, cap, written)
    })
}

/// Direcciones de la respuesta DoH, cada una como [longitud (4 o 16)][bytes]. Respuesta invalida = 0 bytes.
#[no_mangle]
pub unsafe extern "C" fn zh_dns_parse(resp: *const u8, resp_len: usize, host: *const u8, host_len: usize, qtype: u16,
                                      out: *mut u8, cap: usize, written: *mut usize) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        if resp_len > 64 * 1024 { return Err(Status::LimitExceeded); }
        let ips = crate::dns::parse_response(input(resp, resp_len)?, text(host, host_len)?, qtype);
        let mut flat = Vec::with_capacity(ips.len() * 17);
        for ip in ips { flat.push(ip.len() as u8); flat.extend_from_slice(&ip); }
        write_out(&flat, out, cap, written)
    })
}

/// kind: 0 host del tunel, 1 usuario SSH.
#[no_mangle]
pub unsafe extern "C" fn zh_net_validate(kind: u32, value: *const u8, len: usize, out: *mut u8) -> i32 {
    guard(|| unsafe {
        let v = text(value, len)?;
        let ok = match kind { 0 => crate::dns::valid_host(v), 1 => crate::dns::valid_user(v), _ => return Err(Status::InvalidArgument) };
        put(out, ok as u8)
    })
}

/// Lineas separadas por '\n' → JSON {"ok":[...],"bad":[...]}.
#[no_mangle]
pub unsafe extern "C" fn zh_net_normalize_sites(lines: *const u8, len: usize, out: *mut u8, cap: usize, written: *mut usize) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        if len > 4 * 1024 * 1024 { return Err(Status::LimitExceeded); }
        let (ok, bad) = crate::dns::normalize_sites(text(lines, len)?.split('\n'));
        let json = serde_json::to_vec(&serde_json::json!({ "ok": ok, "bad": bad })).map_err(|_| Status::InvalidArgument)?;
        write_out(&json, out, cap, written)
    })
}

// ───────────────────────────── Sincronizacion con Supabase (Fase 10) ─────────────────────────────

/// Salida: JSON ["url_normalizada","clave"]; si no es valida, InvalidArgument y el mensaje en `out`.
#[no_mangle]
pub unsafe extern "C" fn zh_sync_validate_project(url: *const u8, url_len: usize, key: *const u8, key_len: usize,
                                                  out: *mut u8, cap: usize, written: *mut usize) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        match crate::sync::validate_project(text(url, url_len)?, text(key, key_len)?) {
            Ok(pair) => write_out(&serde_json::to_vec(&pair).map_err(|_| Status::InvalidArgument)?, out, cap, written),
            Err(msg) => { let _ = write_out(msg.as_bytes(), out, cap, written); Err(Status::InvalidArgument) }
        }
    })
}

/// `prev` = JSON ["refresh","user_id","email"] actuales. NotFound si la sesion recibida no es valida.
#[no_mangle]
pub unsafe extern "C" fn zh_sync_parse_session(json: *const u8, len: usize, now_unix: i64, prev: *const u8, prev_len: usize,
                                               out: *mut u8, cap: usize, written: *mut usize) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        if len > 1024 * 1024 { return Err(Status::LimitExceeded); }
        let (r, u, e): (String, String, String) = serde_json::from_slice(input(prev, prev_len)?).map_err(|_| Status::InvalidArgument)?;
        let s = crate::sync::parse_session(input(json, len)?, now_unix, &r, &u, &e).ok_or(Status::NotFound)?;
        let bytes = zeroize::Zeroizing::new(serde_json::to_vec(&s).map_err(|_| Status::InvalidArgument)?);
        write_out(&bytes, out, cap, written)
    })
}

#[no_mangle]
pub unsafe extern "C" fn zh_sync_extract_error(body: *const u8, len: usize, fallback: *const u8, fb_len: usize,
                                               out: *mut u8, cap: usize, written: *mut usize) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        if len > 4 * 1024 * 1024 { return Err(Status::LimitExceeded); }
        let msg = crate::sync::extract_error(input(body, len)?, text(fallback, fb_len)?);
        write_out(msg.as_bytes(), out, cap, written)
    })
}

/// `local`: [{"u","t","k"}]; `rows`: respuesta de /rest/v1/favorites. Salida: JSON FavMerge.
#[no_mangle]
pub unsafe extern "C" fn zh_sync_merge_favorites(local: *const u8, local_len: usize, rows: *const u8, rows_len: usize,
                                                 out: *mut u8, cap: usize, written: *mut usize) -> i32 {
    guard(|| unsafe {
        put(written, 0)?;
        if local_len > 64 * 1024 * 1024 || rows_len > 64 * 1024 * 1024 { return Err(Status::LimitExceeded); }
        let l: Vec<crate::sync::Fav> = serde_json::from_slice(input(local, local_len)?).map_err(|_| Status::InvalidArgument)?;
        let m = crate::sync::merge_favorites(l, input(rows, rows_len)?)?;
        write_out(&serde_json::to_vec(&m).map_err(|_| Status::InvalidArgument)?, out, cap, written)
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr;

    #[test]
    fn nulos_y_buferes() {
        let mut w = 0usize;
        let mut e = 0i32;
        let url = b"https://Example.com/x";
        let mut small = [0u8; 4];
        let st = unsafe { zh_origin_normalize(url.as_ptr(), url.len(), small.as_mut_ptr(), 4, &mut w, &mut e) };
        assert_eq!(st, Status::BufferTooSmall as i32);
        assert_eq!(w, "https://example.com".len());
        assert_eq!(unsafe { zh_origin_normalize(ptr::null(), 5, ptr::null_mut(), 0, &mut w, &mut e) },
                   Status::NullPointer as i32);
        let bad = [0xffu8, 0xfe];
        assert_eq!(unsafe { zh_origin_normalize(bad.as_ptr(), 2, ptr::null_mut(), 0, &mut w, &mut e) },
                   Status::InvalidUtf8 as i32);
        assert_eq!(unsafe { zh_session_count(ptr::null_mut(), &mut w) }, Status::NullPointer as i32);
    }

    #[test]
    fn red_por_ffi() {
        let (lines, bad) = (b"||ads.com^$redirect=noop.js\n@@||ads.com/ok^", b"");
        let mut h: *mut NetHandle = ptr::null_mut();
        assert_eq!(unsafe { zh_net_build(lines.as_ptr(), lines.len(), bad.as_ptr(), 0, &mut h) }, 0);
        let (u, p) = (b"https://ads.com/x", b"site.com");
        let mut rule = 0u32;
        assert_eq!(unsafe { zh_net_should_block(h, u.as_ptr(), u.len(), p.as_ptr(), p.len(), 4, &mut rule) }, 0);
        assert_ne!(rule, NO_RULE);
        let mut w = 0usize;
        let mut buf = [0u8; 16];
        assert_eq!(unsafe { zh_net_rule_redirect(h, rule, buf.as_mut_ptr(), buf.len(), &mut w) }, 0);
        assert_eq!(&buf[..w], b"noop.js");
        assert_eq!(unsafe { zh_net_rule_redirect(h, 999, buf.as_mut_ptr(), buf.len(), &mut w) }, Status::NotFound as i32);
        assert_eq!(unsafe { zh_net_should_block(ptr::null(), u.as_ptr(), u.len(), p.as_ptr(), p.len(), 4, &mut rule) },
                   Status::NullPointer as i32);
        unsafe { zh_net_free(h) };
    }

    #[test]
    fn sesion_por_ffi() {
        let h = zh_session_new();
        let mut id = 0u64;
        let u = b"https://a.com";
        assert_eq!(unsafe { zh_session_open_tab(h, u.as_ptr(), u.len(), ptr::null(), 0, &mut id) }, 0);
        let mut w = 0usize;
        assert_eq!(unsafe { zh_session_export(h, ptr::null_mut(), 0, &mut w) }, Status::BufferTooSmall as i32);
        let mut buf = vec![0u8; w];
        assert_eq!(unsafe { zh_session_export(h, buf.as_mut_ptr(), buf.len(), &mut w) }, 0);
        assert_eq!(unsafe { zh_session_close(h, 999) }, Status::NotFound as i32);
        unsafe { zh_session_free(h) };
    }
}
