//! Fase 10: logica de sincronizacion con Supabase (antes en `SupabaseSync.cs`).
//! Las peticiones HTTP siguen en C#; Rust valida la configuracion, interpreta la sesion y
//! fusiona los favoritos recibidos del servidor (datos de red: no confiables, con limites).
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::collections::{HashMap, HashSet};

use crate::Status;

pub const MAX_ROWS: usize = 50_000;
pub const MAX_TOKEN: usize = 16 * 1024;
const MAX_TEXT: usize = 8192;

/// URL del proyecto: HTTPS, con host, sin credenciales; se quitan espacios y '/' finales.
pub fn validate_project(url: &str, key: &str) -> Result<(String, String), &'static str> {
    let u = url.trim();
    let parsed = url::Url::parse(u).map_err(|_| "La URL de Supabase debe usar HTTPS.")?;
    if parsed.scheme() != "https" || parsed.host_str().is_none() || !parsed.username().is_empty() || parsed.password().is_some() {
        return Err("La URL de Supabase debe usar HTTPS.");
    }
    let k = key.trim();
    if k.is_empty() { return Err("La publishable key no puede estar vacía."); }
    if k.len() > MAX_TOKEN || k.chars().any(|c| c.is_control() || c.is_whitespace()) { return Err("La publishable key no es válida."); }
    Ok((u.trim_end_matches('/').to_string(), k.to_string()))
}

#[derive(Debug, Serialize, PartialEq)]
pub struct Session { pub access: String, pub refresh: String, pub expires_at: i64, pub user_id: String, pub email: String }

fn token_ok(t: &str) -> bool { !t.is_empty() && t.len() <= MAX_TOKEN && t.bytes().all(|b| b.is_ascii_graphic()) }

/// Igual que `ApplySession`, pero ademas rechaza tokens con espacios/controles o gigantes.
pub fn parse_session(json: &[u8], now: i64, prev_refresh: &str, prev_user: &str, prev_email: &str) -> Option<Session> {
    let v: Value = serde_json::from_slice(json).ok()?;
    let access = v.get("access_token")?.as_str()?.to_string();
    if !token_ok(&access) { return None; }
    let refresh = v.get("refresh_token").and_then(Value::as_str).unwrap_or(prev_refresh).to_string();
    if !refresh.is_empty() && !token_ok(&refresh) { return None; }
    let mut expires_at = v.get("expires_at").and_then(Value::as_i64).unwrap_or(0);
    if expires_at == 0 {
        let expires_in = v.get("expires_in").and_then(Value::as_i64).unwrap_or(3600).clamp(0, 30 * 24 * 3600);
        expires_at = now.saturating_add(expires_in);
    }
    let user = v.get("user");
    let user_id = user.and_then(|u| u.get("id")).and_then(Value::as_str).unwrap_or(prev_user).to_string();
    let email = user.and_then(|u| u.get("email")).and_then(Value::as_str).unwrap_or(prev_email).to_string();
    if user_id.is_empty() || user_id.len() > 128 || email.len() > 320 { return None; }
    Some(Session { access, refresh, expires_at, user_id, email })
}

/// ¿El token sigue valido al menos 60 s mas?
pub fn token_fresh(has_access: bool, expires_at: i64, now: i64) -> bool { has_access && expires_at > now.saturating_add(60) }

/// Mensaje de error de Supabase: msg → error_description → message → fallback.
pub fn extract_error(body: &[u8], fallback: &str) -> String {
    serde_json::from_slice::<Value>(body).ok()
        .and_then(|v| ["msg", "error_description", "message"].iter().find_map(|k| v.get(*k)?.as_str().map(str::to_string)))
        .map(|m| m.chars().take(500).collect())
        .unwrap_or_else(|| fallback.to_string())
}

// ───────────────────────────── Favoritos ─────────────────────────────

#[derive(Debug, Deserialize, Serialize, Clone, PartialEq)]
pub struct Fav {
    pub u: String,
    pub t: String,
    /// Ticks de C# para los existentes; None para los nuevos (C# interpreta `saved_at`).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub k: Option<i64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub saved_at: Option<String>,
}

#[derive(Debug, Serialize)]
pub struct FavMerge { pub list: Vec<Fav>, pub changed: bool, pub count: u32, pub deleted: Vec<String> }

/// Aplica las filas remotas (tombstones `deleted_at` y cambios) sobre los favoritos locales,
/// con la misma semantica que `SyncFavoritesAsync` (URL sin distinguir mayusculas).
pub fn merge_favorites(local: Vec<Fav>, rows: &[u8]) -> Result<FavMerge, Status> {
    let rows: Vec<Value> = serde_json::from_slice(rows).map_err(|_| Status::InvalidArgument)?;
    if rows.len() > MAX_ROWS { return Err(Status::LimitExceeded); }
    let mut list: Vec<Option<Fav>> = local.into_iter().map(Some).collect();
    let mut map: HashMap<String, usize> = HashMap::new();
    for (i, f) in list.iter().enumerate() {
        let f = f.as_ref().unwrap();
        if !f.u.is_empty() { map.entry(f.u.to_lowercase()).or_insert(i); }
    }
    let (mut changed, mut count) = (false, 0u32);
    let mut deleted = Vec::new();
    let mut deleted_seen = HashSet::new();

    for r in &rows {
        let url = r.get("url").and_then(Value::as_str).unwrap_or("");
        if url.is_empty() || url.len() > MAX_TEXT { continue; }
        let key = url.to_lowercase();
        let deleted_at = r.get("deleted_at").and_then(Value::as_str).filter(|d| !d.is_empty());
        if deleted_at.is_some() {
            if deleted_seen.insert(key.clone()) { deleted.push(url.to_string()); }
            if let Some(i) = map.remove(&key) { list[i] = None; changed = true; }
        } else {
            let title: String = r.get("title").and_then(Value::as_str).unwrap_or("").chars().take(MAX_TEXT).collect();
            match map.get(&key) {
                Some(&i) => {
                    let f = list[i].as_mut().unwrap();
                    if f.t != title { f.t = title; changed = true; }
                }
                None => {
                    let saved_at = r.get("saved_at").and_then(Value::as_str).map(|s| s.chars().take(64).collect());
                    list.push(Some(Fav { u: url.to_string(), t: title, k: None, saved_at }));
                    map.insert(key, list.len() - 1);
                    changed = true;
                }
            }
        }
        count += 1;
    }
    Ok(FavMerge { list: list.into_iter().flatten().collect(), changed, count, deleted })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn fav(u: &str, t: &str, k: i64) -> Fav { Fav { u: u.into(), t: t.into(), k: Some(k), saved_at: None } }

    #[test]
    fn configuracion() {
        assert_eq!(validate_project(" https://abc.supabase.co/ ", " clave ").unwrap(), ("https://abc.supabase.co".into(), "clave".into()));
        assert!(validate_project("http://abc.supabase.co", "k").is_err());
        assert!(validate_project("https://u:p@abc.supabase.co", "k").is_err());
        assert!(validate_project("https://abc.supabase.co", "  ").is_err());
        assert!(validate_project("https://abc.supabase.co", "a b").is_err());
    }

    #[test]
    fn sesion() {
        let s = parse_session(br#"{"access_token":"aaa","expires_in":100,"user":{"id":"u1","email":"e@x"}}"#, 1000, "rprev", "", "").unwrap();
        assert_eq!(s, Session { access: "aaa".into(), refresh: "rprev".into(), expires_at: 1100, user_id: "u1".into(), email: "e@x".into() });
        assert!(parse_session(br#"{"access_token":""}"#, 0, "", "u", "").is_none());
        assert!(parse_session(br#"{"access_token":"a b"}"#, 0, "", "u", "").is_none(), "token con espacios");
        assert!(parse_session(br#"{"access_token":"a"}"#, 0, "", "", "").is_none(), "sin usuario");
        assert!(parse_session(b"no json", 0, "", "u", "").is_none());
        assert!(token_fresh(true, 200, 100) && !token_fresh(true, 150, 100) && !token_fresh(false, 999, 0));
        assert_eq!(extract_error(br#"{"message":"m","msg":"primero"}"#, "x"), "primero");
        assert_eq!(extract_error(b"<html>", "fallo"), "fallo");
    }

    #[test]
    fn fusion_de_favoritos() {
        let local = vec![fav("https://A.com", "A", 1), fav("https://b.com", "B", 2), fav("https://a.com", "dup", 3)];
        let rows = br#"[{"url":"https://a.com","deleted_at":"2026-01-01"},
                        {"url":"https://b.com","title":"B nuevo"},
                        {"url":"https://c.com","title":"C","saved_at":"2026-12-19T10:00:00Z"},
                        {"url":""}, {"title":"sin url"}]"#;
        let m = merge_favorites(local, rows).unwrap();
        assert!(m.changed);
        assert_eq!(m.count, 3);
        assert_eq!(m.deleted, ["https://a.com"]);
        // Como en C#: se quita la primera coincidencia; el duplicado local permanece.
        assert_eq!(m.list.iter().map(|f| f.u.as_str()).collect::<Vec<_>>(), ["https://b.com", "https://a.com", "https://c.com"]);
        assert_eq!(m.list[0].t, "B nuevo");
        assert_eq!(m.list[2].saved_at.as_deref(), Some("2026-12-19T10:00:00Z"));
        assert!(merge_favorites(vec![], b"{}").is_err());
    }
}
