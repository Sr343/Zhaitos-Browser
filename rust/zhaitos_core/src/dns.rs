//! Fase 9: DNS cifrado (DoH, RFC 8484) y validaciones de red/tunel (antes en `Net.cs`).
//! La peticion HTTPS sigue en C# (HttpClient); Rust construye la consulta y analiza la respuesta,
//! que llega de la red y por tanto se trata como no confiable:
//! * todos los accesos comprueban limites (sin desbordes ni bucles con punteros de compresion);
//! * se exige QR=1, RCODE=0, ID=0 y que la pregunta coincida; los registros de otra clase se ignoran;
//! * los nombres internacionales se convierten a punycode en vez de enviarse como '?'.
use crate::Status;

pub const MAX_ANSWERS: usize = 64;
pub const QTYPE_A: u16 = 1;
pub const QTYPE_AAAA: u16 = 28;

/// Nombre DNS en ASCII (punycode), sin punto final. Rechaza etiquetas vacias o > 63 y nombres > 253.
pub fn ascii_name(host: &str) -> Result<String, Status> {
    let h = host.trim().trim_end_matches('.');
    if h.is_empty() || h.len() > 1024 { return Err(Status::InvalidArgument); }
    let ascii = match url::Host::parse(h).map_err(|_| Status::InvalidArgument)? {
        url::Host::Domain(d) => d,
        _ => return Err(Status::InvalidArgument), // las IP no se consultan
    };
    if ascii.len() > 253 || ascii.split('.').any(|l| l.is_empty() || l.len() > 63) { return Err(Status::InvalidArgument); }
    Ok(ascii)
}

/// Consulta DNS en formato binario (ID 0, RD=1), como pide RFC 8484 para poder cachearla.
pub fn build_query(host: &str, qtype: u16) -> Result<Vec<u8>, Status> {
    let name = ascii_name(host)?;
    let mut q = vec![0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0];
    for label in name.split('.') {
        q.push(label.len() as u8);
        q.extend_from_slice(label.as_bytes());
    }
    q.extend_from_slice(&[0, (qtype >> 8) as u8, qtype as u8, 0, 1]);
    Ok(q)
}

/// Base64 URL sin relleno (parametro `dns=` de DoH).
pub fn base64url(data: &[u8]) -> String {
    const T: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
    let mut out = String::with_capacity(data.len() * 4 / 3 + 4);
    for chunk in data.chunks(3) {
        let n = chunk.iter().enumerate().fold(0u32, |acc, (i, &b)| acc | (b as u32) << (16 - 8 * i));
        for i in 0..=chunk.len() { out.push(T[(n >> (18 - 6 * i) & 63) as usize] as char); }
    }
    out
}

fn u16_at(b: &[u8], p: usize) -> Option<u16> { Some(u16::from_be_bytes([*b.get(p)?, *b.get(p + 1)?])) }

/// Avanza sobre un nombre (con compresion). Nunca sigue punteros: solo los salta.
fn skip_name(b: &[u8], mut p: usize) -> Option<usize> {
    for _ in 0..128 {
        let len = *b.get(p)? as usize;
        if len == 0 { return Some(p + 1); }
        if (len & 0xC0) == 0xC0 { b.get(p + 1)?; return Some(p + 2); }
        if (len & 0xC0) != 0 { return None; }
        p += len + 1;
    }
    None
}

/// Lee un nombre sin compresion (la pregunta) para compararlo con lo enviado.
fn read_plain_name(b: &[u8], mut p: usize) -> Option<(String, usize)> {
    let mut name = String::new();
    for _ in 0..128 {
        let len = *b.get(p)? as usize;
        if len == 0 { return Some((name, p + 1)); }
        if len > 63 { return None; }
        let label = b.get(p + 1..p + 1 + len)?;
        if !name.is_empty() { name.push('.'); }
        name.push_str(std::str::from_utf8(label).ok()?);
        p += len + 1;
    }
    None
}

/// Direcciones IP de la respuesta (4 bytes = IPv4, 16 = IPv6). Vacio si la respuesta no es valida.
pub fn parse_response(b: &[u8], host: &str, qtype: u16) -> Vec<Vec<u8>> {
    parse(b, host, qtype).unwrap_or_default()
}

fn parse(b: &[u8], host: &str, qtype: u16) -> Option<Vec<Vec<u8>>> {
    if b.len() < 12 || u16_at(b, 0)? != 0 { return None; }
    let flags = u16_at(b, 2)?;
    if (flags & 0x8000) == 0 || (flags & 0x000F) != 0 { return None; } // no es respuesta, o RCODE != 0
    let (qd, an) = (u16_at(b, 4)? as usize, u16_at(b, 6)? as usize);
    if qd != 1 { return None; }
    let (qname, mut p) = read_plain_name(b, 12)?;
    let expected = ascii_name(host).ok()?;
    if !qname.eq_ignore_ascii_case(&expected) || u16_at(b, p)? != qtype || u16_at(b, p + 2)? != 1 { return None; }
    p += 4;

    let mut out = Vec::new();
    for _ in 0..an.min(MAX_ANSWERS) {
        p = skip_name(b, p)?;
        let (ty, class, rdlen) = (u16_at(b, p)?, u16_at(b, p + 2)?, u16_at(b, p + 8)? as usize);
        p += 10;
        let data = b.get(p..p + rdlen)?;
        p += rdlen;
        if class != 1 { continue; }
        match (ty, rdlen) {
            (QTYPE_A, 4) | (QTYPE_AAAA, 16) if ty == qtype => out.push(data.to_vec()),
            _ => {} // CNAME y otros: se saltan
        }
    }
    Some(out)
}

// ───────────────────────────── Validaciones de red y tunel ─────────────────────────────

/// `^[A-Za-z0-9](?:[A-Za-z0-9.-]*[A-Za-z0-9])?$`, maximo 253.
pub fn valid_host(h: &str) -> bool {
    let b = h.as_bytes();
    !h.trim().is_empty() && b.len() <= 253 && b[0].is_ascii_alphanumeric() && b[b.len() - 1].is_ascii_alphanumeric()
        && b.iter().all(|c| c.is_ascii_alphanumeric() || *c == b'.' || *c == b'-')
}

/// `^[A-Za-z_][A-Za-z0-9._-]{0,31}$`
pub fn valid_user(u: &str) -> bool {
    let b = u.as_bytes();
    !b.is_empty() && b.len() <= 32 && (b[0].is_ascii_alphabetic() || b[0] == b'_')
        && b[1..].iter().all(|c| c.is_ascii_alphanumeric() || matches!(c, b'.' | b'_' | b'-'))
}

/// Igual que `Net.NormalizeSites`: devuelve (validos sin duplicados, lineas rechazadas).
pub fn normalize_sites<'a>(lines: impl Iterator<Item = &'a str>) -> (Vec<String>, Vec<String>) {
    let (mut ok, mut bad) = (Vec::new(), Vec::new());
    for raw in lines {
        let mut t = raw.trim().to_lowercase();
        if t.is_empty() || t.starts_with('#') { continue; }
        if let Some(i) = t.find("://") { t = t[i + 3..].to_string(); }
        if let Some(i) = t.find(|c| matches!(c, '/' | '?' | '#' | ':')) { t.truncate(i); }
        let t = t.trim_start_matches('*').trim_start_matches('.').trim_end_matches('.');
        let labels: Vec<&str> = t.split('.').collect();
        let valid = labels.len() >= 2 && labels.iter().all(|l| !l.is_empty() && l.bytes().all(|c| c.is_ascii_lowercase() || c.is_ascii_digit() || c == b'-'));
        if valid { if !ok.iter().any(|x: &String| x == t) { ok.push(t.to_string()); } }
        else { bad.push(raw.trim().to_string()); }
    }
    (ok, bad)
}

/// ¿El host (o un dominio padre) esta en la lista del tunel selectivo?
pub fn is_tunneled(host: &str, sites: &std::collections::HashSet<String>) -> bool {
    let h = host.trim_end_matches('.').to_lowercase();
    std::iter::once(h.as_str()).chain(h.match_indices('.').map(|(i, _)| &h[i + 1..])).any(|x| sites.contains(x))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn answer(q: &[u8], records: &[(u16, &[u8])]) -> Vec<u8> {
        let mut r = q.to_vec();
        r[2] = 0x81; r[3] = 0x80; // QR, RD, RA
        r[7] = records.len() as u8;
        for (ty, data) in records {
            r.extend_from_slice(&[0xC0, 12]);
            r.extend_from_slice(&ty.to_be_bytes());
            r.extend_from_slice(&[0, 1, 0, 0, 0, 60]);
            r.extend_from_slice(&(data.len() as u16).to_be_bytes());
            r.extend_from_slice(data);
        }
        r
    }

    #[test]
    fn consulta_y_punycode() {
        let q = build_query("Example.COM.", QTYPE_A).unwrap();
        assert_eq!(&q[12..], b"\x07example\x03com\x00\x00\x01\x00\x01");
        let idn = build_query("bücher.de", QTYPE_A).unwrap();
        assert!(idn.windows(4).any(|w| w == b"xn--"));
        assert!(build_query("192.168.0.4", QTYPE_A).is_err());
        assert!(build_query(&format!("{}.com", "a".repeat(64)), QTYPE_A).is_err());
        assert_eq!(base64url(&[0xfb, 0xff]), "-_8");
        assert_eq!(base64url(b"abc"), "YWJj");
    }

    #[test]
    fn respuesta_valida_con_cname() {
        let q = build_query("ejemplo.com", QTYPE_A).unwrap();
        let r = answer(&q, &[(5, b"\x03www\xC0\x0C"), (1, &[1, 2, 3, 4]), (28, &[0u8; 16])]);
        assert_eq!(parse_response(&r, "ejemplo.com", QTYPE_A), vec![vec![1, 2, 3, 4]]);
    }

    #[test]
    fn respuestas_maliciosas_o_rotas() {
        let q = build_query("ejemplo.com", QTYPE_A).unwrap();
        let ok = answer(&q, &[(1, &[1, 2, 3, 4])]);
        assert!(parse_response(&ok, "otro.com", QTYPE_A).is_empty(), "pregunta distinta");
        let mut bad_id = ok.clone(); bad_id[1] = 9;
        assert!(parse_response(&bad_id, "ejemplo.com", QTYPE_A).is_empty());
        let mut nx = ok.clone(); nx[3] |= 3;
        assert!(parse_response(&nx, "ejemplo.com", QTYPE_A).is_empty(), "NXDOMAIN");
        let mut lies = ok.clone(); lies[7] = 200; // dice 200 respuestas pero trae 1
        assert!(parse_response(&lies, "ejemplo.com", QTYPE_A).is_empty());
        for n in 0..ok.len() { let _ = parse_response(&ok[..n], "ejemplo.com", QTYPE_A); } // truncada: sin panic
        assert!(parse_response(&q, "ejemplo.com", QTYPE_A).is_empty(), "la propia consulta no es respuesta");
    }

    #[test]
    fn validaciones_de_tunel() {
        assert!(valid_host("vps.ejemplo.com") && valid_host("10.0.0.1") && !valid_host("-x.com") && !valid_host("a b"));
        assert!(valid_user("zhaid") && valid_user("_a.b-c") && !valid_user("1abc") && !valid_user(&"a".repeat(33)));
        let (ok, bad) = normalize_sites(["https://ChatGPT.com/c/1", "*.x.com", "x.com", "# nota", "localhost", "a_b.com"].into_iter());
        assert_eq!(ok, ["chatgpt.com", "x.com"]);
        assert_eq!(bad, ["localhost", "a_b.com"]);
        let set: std::collections::HashSet<String> = ok.into_iter().collect();
        assert!(is_tunneled("CDN.ChatGPT.com.", &set) && !is_tunneled("notchatgpt.com", &set));
    }
}
