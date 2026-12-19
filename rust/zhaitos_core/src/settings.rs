//! Fase 6: validacion de ajustes (`settings.json`). Un archivo danado o manipulado no puede dejar
//! direcciones sin cifrar, puertos imposibles ni listas gigantes. Solo toca claves conocidas;
//! el resto del JSON se conserva tal cual.
use serde_json::{Map, Value};

const DEFAULT_HOME: &str = "https://zhaid.home/index.html";
const DEFAULT_SEARCH: &str = "https://duckduckgo.com/?q=";
const DEFAULT_UPDATE: &str = "https://github.com/Sr343/Zhaitos-Browser/releases/latest/download/zhaid-update.json";
pub const MAX_LIST: usize = 2000;
const MAX_HOST: usize = 253;

const HOST_LISTS: [&str; 7] = ["NoSleepSites", "DownloadAllowedSites", "PopupAllowedSites", "ShieldOff",
    "FingerprintOff", "CompatSites", "TunnelSites"];
/// Listas con formato propio (p. ej. PermissionBlocked = "host|permiso"): solo se limitan, sin reescribir valores.
const FREE_LISTS: [&str; 1] = ["PermissionBlocked"];
const MAX_FREE_ITEM: usize = 512;

fn is_https(s: &str) -> bool {
    url::Url::parse(s).is_ok_and(|u| u.scheme() == "https" && u.host().is_some() && u.username().is_empty() && u.password().is_none())
}

fn valid_host(h: &str) -> bool {
    !h.is_empty() && h.len() <= MAX_HOST && !h.starts_with('.') && !h.ends_with('.')
        && h.bytes().all(|b| b.is_ascii_alphanumeric() || matches!(b, b'.' | b'-' | b'*' | b'_' | b':'))
}

/// Devuelve cuantos valores se corrigieron.
pub fn sanitize(root: &mut Value) -> u32 {
    let Some(m) = root.as_object_mut() else { *root = Value::Object(Map::new()); return 1; };
    let mut fixes = 0;

    let mut url_field = |m: &mut Map<String, Value>, key: &str, default: &str, allow_empty: bool, prefix_only: bool| {
        if let Some(v) = m.get(key) {
            let s = v.as_str().unwrap_or("");
            let ok = (allow_empty && s.is_empty())
                || if prefix_only { s.len() <= 2048 && s.starts_with("https://") && is_https(&format!("{s}x")) } else { s.len() <= 2048 && is_https(s) };
            if !ok { m.insert(key.into(), Value::String(default.into())); fixes += 1; }
        }
    };
    url_field(m, "Home", DEFAULT_HOME, false, false);
    url_field(m, "SearchEngine", DEFAULT_SEARCH, false, true); // se le concatena la busqueda
    url_field(m, "UpdateUrl", DEFAULT_UPDATE, true, false);

    for (key, allowed, default) in [("DownloadShield", &["strict", "ask", "off"][..], "strict"),
                                    ("UiMode", &["zhaitos", "classic"][..], "zhaitos")] {
        if let Some(v) = m.get(key) {
            let s = v.as_str().map(|s| s.to_ascii_lowercase());
            if !s.as_deref().is_some_and(|s| allowed.contains(&s)) { m.insert(key.into(), default.into()); fixes += 1; }
        }
    }

    for (key, min, max, default) in [("TunnelPort", 1, 65535, 1080), ("TunnelSshPort", 1, 65535, 22),
                                     ("TunnelLocalPort", 1, 65535, 10808), ("SleepAfterMinutes", 0, 1440, 0),
                                     ("DiscardAfterMinutes", 0, 10080, 30)] {
        if let Some(v) = m.get(key) {
            if !v.as_i64().is_some_and(|n| (min..=max).contains(&n)) { m.insert(key.into(), default.into()); fixes += 1; }
        }
    }

    for key in HOST_LISTS {
        let Some(v) = m.get_mut(key) else { continue };
        let Some(arr) = v.as_array() else { *v = Value::Array(vec![]); fixes += 1; continue; };
        let mut seen = std::collections::HashSet::new();
        let clean: Vec<Value> = arr.iter()
            .filter_map(|x| x.as_str())
            .map(|s| s.trim().trim_end_matches('.').to_ascii_lowercase())
            .filter(|s| valid_host(s) && seen.insert(s.clone()))
            .take(MAX_LIST)
            .map(Value::String)
            .collect();
        if clean.len() != arr.len() || clean.iter().zip(arr).any(|(a, b)| a != b) { fixes += 1; }
        *v = Value::Array(clean);
    }
    for key in FREE_LISTS {
        let Some(v) = m.get_mut(key) else { continue };
        let Some(arr) = v.as_array() else { *v = Value::Array(vec![]); fixes += 1; continue; };
        let mut seen = std::collections::HashSet::new();
        let clean: Vec<Value> = arr.iter()
            .filter_map(|x| x.as_str())
            .filter(|s| !s.is_empty() && s.len() <= MAX_FREE_ITEM && !s.chars().any(char::is_control) && seen.insert(s.to_string()))
            .take(MAX_LIST)
            .map(|s| Value::String(s.to_string()))
            .collect();
        if clean.len() != arr.len() { fixes += 1; }
        *v = Value::Array(clean);
    }
    fixes
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn corrige_valores_peligrosos_y_conserva_el_resto() {
        let mut v = json!({
            "Home": "http://inseguro.com", "SearchEngine": "javascript:alert(1)//", "UpdateUrl": "",
            "DownloadShield": "nada", "UiMode": "Classic", "TunnelPort": 99999, "SleepAfterMinutes": 5,
            "ShieldOff": [" Ejemplo.COM. ", "ejemplo.com", "", "<script>", 5],
            "Otro": {"x": 1}
        });
        let n = sanitize(&mut v);
        assert_eq!(v["Home"], DEFAULT_HOME);
        assert_eq!(v["SearchEngine"], DEFAULT_SEARCH);
        assert_eq!(v["UpdateUrl"], "", "vacio = actualizaciones desactivadas, permitido");
        assert_eq!(v["DownloadShield"], "strict");
        assert_eq!(v["UiMode"], "Classic", "mayusculas validas no se tocan");
        assert_eq!(v["TunnelPort"], 1080);
        assert_eq!(v["SleepAfterMinutes"], 5);
        assert_eq!(v["ShieldOff"], json!(["ejemplo.com"]));
        assert_eq!(v["Otro"], json!({"x": 1}));
        assert_eq!(n, 5);
    }

    #[test]
    fn ajustes_validos_no_cambian() {
        let mut v = json!({"Home": DEFAULT_HOME, "SearchEngine": "https://www.google.com/search?q=",
                           "UpdateUrl": DEFAULT_UPDATE, "TunnelSites": ["youtube.com", "*.twitch.tv"],
                           "PermissionBlocked": ["ejemplo.com|Camera", "otro.org|Microphone"]});
        let before = v.clone();
        assert_eq!(sanitize(&mut v), 0);
        assert_eq!(v, before);
    }
}
