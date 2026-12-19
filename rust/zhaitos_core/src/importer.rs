//! Fase 8: importacion desde otros navegadores (antes `Importer.cs`) y fusion del historial.
//! Estos parsers leen archivos que pueden venir de cualquier sitio, asi que en Rust:
//! * el recorrido de marcadores de Chromium es iterativo (un JSON muy anidado ya no desborda la pila);
//! * el HTML de marcadores se analiza sin regex, con limites de tamano;
//! * los textos con contrasenas se borran de memoria (`Zeroizing`) al terminar.
use serde::Serialize;
use zeroize::Zeroizing;

use crate::Status;

pub const MAX_ITEMS: usize = 200_000;
pub const MAX_FIELD: usize = 64 * 1024;

#[derive(Debug, Serialize, PartialEq)]
pub struct Bookmark { pub title: String, pub url: String }

pub struct Login { pub url: String, pub user: String, pub password: Zeroizing<String> }

fn is_web(url: &str) -> bool {
    let b = url.as_bytes();
    (b.len() >= 7 && b[..7].eq_ignore_ascii_case(b"http://")) || (b.len() >= 8 && b[..8].eq_ignore_ascii_case(b"https://"))
}

fn item(title: &str, url: String) -> Bookmark {
    let t = title.trim();
    Bookmark { title: if t.is_empty() { url.clone() } else { title.to_string() }, url }
}

// ───────────────────────────── Marcadores de Chromium (JSON) ─────────────────────────────

pub fn chromium_bookmarks(json: &[u8]) -> Result<Vec<Bookmark>, Status> {
    let root: serde_json::Value = serde_json::from_slice(json).map_err(|_| Status::InvalidArgument)?;
    let Some(roots) = root.get("roots").and_then(|r| r.as_object()) else { return Ok(Vec::new()) };
    let mut out = Vec::new();
    // Pila explicita, en el mismo orden que la recursion de C# (primero el nodo, luego sus hijos en orden).
    let mut stack: Vec<&serde_json::Value> = roots.values().rev().collect();
    while let Some(node) = stack.pop() {
        let Some(obj) = node.as_object() else { continue };
        if obj.get("type").and_then(|t| t.as_str()) == Some("url") {
            if let Some(url) = obj.get("url").and_then(|u| u.as_str()).filter(|u| is_web(u)) {
                let title = obj.get("name").and_then(|n| n.as_str()).unwrap_or("");
                if !title.trim().is_empty() { out.push(Bookmark { title: title.into(), url: url.into() }); }
                else { out.push(Bookmark { title: url.into(), url: url.into() }); }
                if out.len() >= MAX_ITEMS { break; }
            }
        }
        if let Some(children) = obj.get("children").and_then(|c| c.as_array()) {
            stack.extend(children.iter().rev());
        }
    }
    Ok(out)
}

// ───────────────────────────── Marcadores HTML (formato Netscape) ─────────────────────────────

/// Decodifica las entidades HTML habituales; las desconocidas se dejan tal cual.
pub fn html_decode(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let mut rest = s;
    while let Some(amp) = rest.find('&') {
        out.push_str(&rest[..amp]);
        rest = &rest[amp..];
        let end = rest[1..].find(';').map(|i| i + 1).filter(|&i| i <= 12);
        let decoded = end.and_then(|e| {
            let ent = &rest[1..e];
            let c = match ent {
                "amp" => Some('&'), "lt" => Some('<'), "gt" => Some('>'), "quot" => Some('"'),
                "apos" => Some('\''), "nbsp" => Some('\u{a0}'),
                _ if ent.starts_with("#x") || ent.starts_with("#X") => u32::from_str_radix(&ent[2..], 16).ok().and_then(char::from_u32),
                _ if ent.starts_with('#') => ent[1..].parse::<u32>().ok().and_then(char::from_u32),
                _ => None,
            }?;
            Some((c, e))
        });
        match decoded {
            Some((c, e)) => { out.push(c); rest = &rest[e + 1..]; }
            None => { out.push('&'); rest = &rest[1..]; }
        }
    }
    out.push_str(rest);
    out
}

fn strip_tags(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let mut in_tag = false;
    for c in s.chars() {
        match c { '<' => in_tag = true, '>' if in_tag => in_tag = false, _ if !in_tag => out.push(c), _ => {} }
    }
    out
}

fn find_ci(hay: &str, needle: &str, from: usize) -> Option<usize> {
    let (h, n) = (hay.as_bytes(), needle.as_bytes());
    if from > h.len() || n.len() > h.len() { return None; }
    (from..=h.len() - n.len()).find(|&i| h[i..i + n.len()].eq_ignore_ascii_case(n))
}

/// Equivale a la regex de C#: `<A\s[^>]*HREF="..."[^>]*>(.*?)</A>` (sin distinguir mayusculas).
pub fn html_bookmarks(html: &str) -> Vec<Bookmark> {
    let mut out = Vec::new();
    let mut pos = 0;
    while let Some(a) = find_ci(html, "<a", pos) {
        pos = a + 2;
        if !html.as_bytes().get(pos).is_some_and(|b| b.is_ascii_whitespace()) { continue; }
        let Some(tag_end) = html[pos..].find('>').map(|i| pos + i) else { break };
        let tag = &html[pos..tag_end];
        let Some(h) = find_ci(tag, "href=\"", 0) else { continue };
        let Some(q) = tag[h + 6..].find('"') else { continue };
        let href = &tag[h + 6..h + 6 + q];
        let Some(close) = find_ci(html, "</a>", tag_end + 1) else { break };
        let inner = &html[tag_end + 1..close];
        pos = close + 4;
        if href.is_empty() || href.len() > MAX_FIELD { continue; }
        let url = html_decode(href);
        if !is_web(&url) { continue; }
        let title = html_decode(&strip_tags(inner));
        out.push(item(title.trim(), url));
        if out.len() >= MAX_ITEMS { break; }
    }
    out
}

// ───────────────────────────── CSV de contrasenas ─────────────────────────────

pub fn parse_csv(text: &str) -> Vec<Vec<Zeroizing<String>>> {
    let mut rows = Vec::new();
    let mut fields: Vec<Zeroizing<String>> = Vec::new();
    let mut cur = Zeroizing::new(String::new());
    let mut quoted = false;
    let mut it = text.chars().peekable();
    while let Some(c) = it.next() {
        if quoted {
            if c == '"' {
                if it.peek() == Some(&'"') { cur.push('"'); it.next(); } else { quoted = false; }
            } else { cur.push(c); }
        } else if c == '"' { quoted = true; }
        else if c == ',' { fields.push(std::mem::replace(&mut cur, Zeroizing::new(String::new()))); }
        else if c == '\n' || c == '\r' {
            if c == '\r' && it.peek() == Some(&'\n') { it.next(); }
            fields.push(std::mem::replace(&mut cur, Zeroizing::new(String::new())));
            if fields.len() > 1 || !fields[0].is_empty() { rows.push(std::mem::take(&mut fields)); } else { fields.clear(); }
            if rows.len() >= MAX_ITEMS { return rows; }
        } else { cur.push(c); }
    }
    if !cur.is_empty() || !fields.is_empty() { fields.push(cur); rows.push(fields); }
    rows
}

pub fn password_csv(text: &str) -> Result<Vec<Login>, &'static str> {
    let rows = parse_csv(text);
    if rows.len() < 2 { return Err("El archivo está vacío o no es un CSV de contraseñas."); }
    let header: Vec<String> = rows[0].iter().map(|h| h.trim().trim_matches('\u{feff}').to_lowercase()).collect();
    let find = |names: &[&str]| names.iter().find_map(|n| header.iter().position(|h| h == n));
    let i_url = find(&["url", "login_uri", "origin", "origin_url", "website", "web site", "uri", "hostname", "login url"]);
    let i_user = find(&["username", "login_username", "user", "login", "email", "user name"]);
    let i_pass = find(&["password", "login_password", "pass"]);
    let (Some(i_url), Some(i_pass)) = (i_url, i_pass) else {
        return Err("No se encontraron las columnas de dirección y contraseña. ¿Es un CSV de contraseñas?");
    };
    let mut out = Vec::new();
    for row in &rows[1..] {
        if row.len() <= i_url.max(i_pass) { continue; }
        let mut url = row[i_url].trim().to_string();
        if !url.contains("://") { url = format!("https://{url}"); }
        if !is_web(&url) || row[i_pass].is_empty() || row[i_pass].len() > MAX_FIELD { continue; }
        let user = i_user.and_then(|i| row.get(i)).map(|u| u.to_string()).unwrap_or_default();
        out.push(Login { url, user, password: Zeroizing::new(row[i_pass].to_string()) });
    }
    Ok(out)
}

// ───────────────────────────── Contrasenas de Chromium ─────────────────────────────

pub enum Blob { Plain(Zeroizing<Vec<u8>>), AppBound, Undecryptable, Legacy }

/// v10/v11 = AES-256-GCM con la clave de "Local State" (ya descifrada con DPAPI por C#).
/// v20 = App-Bound (solo Chrome puede descifrarlo). Sin prefijo = DPAPI antiguo (lo hace C#).
pub fn chromium_decrypt(blob: &[u8], key: Option<&[u8]>) -> Blob {
    if blob.len() > 3 && blob[0] == b'v' {
        match &blob[..3] {
            b"v20" => return Blob::AppBound,
            b"v10" | b"v11" if blob.len() >= 3 + 12 + 16 => {
                let Some(key) = key.filter(|k| k.len() == 32) else { return Blob::Undecryptable };
                let n = blob.len() - 3 - 12 - 16;
                let mut pt = Zeroizing::new(vec![0u8; n]);
                return match crate::crypto::open(key, &blob[3..15], &blob[blob.len() - 16..], &blob[15..15 + n], &[], &mut pt) {
                    Ok(()) => Blob::Plain(pt),
                    Err(_) => Blob::Undecryptable,
                };
            }
            _ => return Blob::Undecryptable,
        }
    }
    if blob.is_empty() { Blob::Undecryptable } else { Blob::Legacy }
}

// ───────────────────────────── Fusion del historial ─────────────────────────────

/// `existing` y `incoming`: (url, ticks). Devuelve los indices finales (0..existing = existentes,
/// existing.. = nuevos) ordenados del mas reciente al mas antiguo, sin URLs repetidas, maximo `cap`.
pub fn merge_history(existing: &[(String, i64)], incoming: &[(String, i64)], cap: usize) -> (Vec<u32>, usize) {
    let mut known: std::collections::HashSet<&str> = existing.iter().map(|(u, _)| u.as_str()).collect();
    let mut all: Vec<(i64, u32)> = existing.iter().enumerate().map(|(i, e)| (e.1, i as u32)).collect();
    let mut added = 0;
    for (j, (u, t)) in incoming.iter().enumerate() {
        if known.insert(u.as_str()) { all.push((*t, (existing.len() + j) as u32)); added += 1; }
    }
    if added == 0 { return ((0..existing.len() as u32).collect(), 0); }
    all.sort_by(|a, b| b.0.cmp(&a.0));
    all.truncate(cap);
    (all.into_iter().map(|(_, i)| i).collect(), added)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn marcadores_chromium_en_orden_y_sin_desbordar() {
        let j = br#"{"roots":{"bookmark_bar":{"children":[
            {"type":"url","name":"Uno","url":"https://uno.com"},
            {"type":"folder","children":[{"type":"url","name":"","url":"https://dos.com"},{"type":"url","url":"chrome://x"}]},
            {"type":"url","name":"Tres","url":"HTTP://tres.com"}]},"other":{"children":[]}}}"#;
        let b = chromium_bookmarks(j).unwrap();
        assert_eq!(b.iter().map(|x| x.url.as_str()).collect::<Vec<_>>(), ["https://uno.com", "https://dos.com", "HTTP://tres.com"]);
        assert_eq!(b[1].title, "https://dos.com");
        // 100 000 carpetas anidadas: serde rechaza la profundidad (limite 128) sin romper el proceso.
        let deep = format!(r#"{{"roots":{{"a":{}{}}}}}"#, r#"{"children":["#.repeat(100_000), "]}".repeat(100_000));
        assert!(chromium_bookmarks(deep.as_bytes()).is_err());
    }

    #[test]
    fn marcadores_html() {
        let h = r#"<DL><DT><A HREF="https://a.com/?x=1&amp;y=2" ADD_DATE="1">Sitio &amp; <b>Uno</b></A>
                   <dt><a href="javascript:alert(1)">Malo</a><DT><A
 HREF="https://b.com">  </A><DT><ABBR>no</ABBR>"#;
        let b = html_bookmarks(h);
        assert_eq!(b, vec![item("Sitio & Uno", "https://a.com/?x=1&y=2".into()), item("", "https://b.com".into())]);
        assert_eq!(html_decode("&#241;&#xF1;&desconocida;&"), "ññ&desconocida;&");
    }

    #[test]
    fn csv_de_contrasenas() {
        let csv = "\u{feff}Name,URL,Username,Password\r\nA,a.com,ana,\"p,\"\"1\"\"\"\nB,https://b.com,,\nC,ftp://c.com,x,y\n";
        let l = password_csv(csv).unwrap();
        assert_eq!(l.len(), 1);
        assert_eq!((l[0].url.as_str(), l[0].user.as_str(), l[0].password.as_str()), ("https://a.com", "ana", "p,\"1\""));
        assert!(password_csv("solo,una\n").is_err());
        assert!(password_csv("a,b\n1,2\n").is_err());
    }

    #[test]
    fn descifrado_chromium() {
        let key = [7u8; 32];
        let (mut n, mut t) = ([0u8; 12], [0u8; 16]);
        let mut ct = [0u8; 6];
        crate::crypto::seal(&key, b"secret", &[], &mut n, &mut t, &mut ct).unwrap();
        let blob = [b"v10".as_slice(), &n, &ct, &t].concat();
        assert!(matches!(chromium_decrypt(&blob, Some(&key)), Blob::Plain(p) if p.as_slice() == b"secret"));
        assert!(matches!(chromium_decrypt(&blob, Some(&[1u8; 32])), Blob::Undecryptable));
        assert!(matches!(chromium_decrypt(b"v20abc", None), Blob::AppBound));
        assert!(matches!(chromium_decrypt(b"\x01\x00\x00\x00dpapi", None), Blob::Legacy));
    }

    #[test]
    fn fusion_de_historial() {
        let ex = vec![("a".to_string(), 30), ("b".to_string(), 10)];
        let inc = vec![("b".to_string(), 99), ("c".to_string(), 20), ("c".to_string(), 50)];
        let (order, added) = merge_history(&ex, &inc, 1000);
        assert_eq!(added, 1, "b ya existe; la segunda c se ignora");
        assert_eq!(order, vec![0, 3, 1]);
        assert_eq!(merge_history(&ex, &inc, 2).0, vec![0, 3]);
        assert_eq!(merge_history(&ex, &[], 1000), (vec![0, 1], 0));
    }
}
