//! Normalizacion de origen equivalente a `OriginNormalizer` (C#).
use url::{Host, Url};

pub const MAX_URL_LEN: usize = 8192;

#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum OriginError {
    InvalidUrl = 1,
    NotHttps = 2,
    EmbeddedCredentials = 3,
    UnsupportedHost = 4,
    EmptyHost = 5,
}

/// Devuelve `https://host[:puerto]` con host IDN en ASCII (punycode) y minusculas.
pub fn normalize(input: &str) -> Result<String, OriginError> {
    let s = input.trim();
    if s.is_empty() || s.len() > MAX_URL_LEN {
        return Err(OriginError::InvalidUrl);
    }
    let url = Url::parse(s).map_err(|_| OriginError::InvalidUrl)?;
    if url.scheme() != "https" {
        return Err(OriginError::NotHttps);
    }
    if !url.username().is_empty() || url.password().is_some() {
        return Err(OriginError::EmbeddedCredentials);
    }
    let host = match url.host() {
        Some(Host::Domain(d)) => d.trim_end_matches('.').to_ascii_lowercase(),
        Some(Host::Ipv4(ip)) => ip.to_string(),
        Some(Host::Ipv6(_)) => return Err(OriginError::UnsupportedHost),
        None => return Err(OriginError::EmptyHost),
    };
    if host.is_empty() {
        return Err(OriginError::EmptyHost);
    }
    Ok(match url.port() {
        Some(port) => format!("https://{host}:{port}"),
        None => format!("https://{host}"),
    })
}

/// Dominio internacionalizado: requiere confirmacion adicional del usuario.
pub fn is_suspicious(origin: &str) -> bool {
    origin.to_ascii_lowercase().contains("xn--")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn normaliza_basico() {
        assert_eq!(normalize("  HTTPS://Example.COM/login?x=1 ").unwrap(), "https://example.com");
        assert_eq!(normalize("https://example.com:443/").unwrap(), "https://example.com");
        assert_eq!(normalize("https://example.com:8443/a").unwrap(), "https://example.com:8443");
        assert_eq!(normalize("https://example.com./").unwrap(), "https://example.com");
        assert_eq!(normalize("https://192.168.0.4/").unwrap(), "https://192.168.0.4");
    }

    #[test]
    fn idn_a_punycode() {
        let o = normalize("https://bücher.de/").unwrap();
        assert_eq!(o, "https://xn--bcher-kva.de");
        assert!(is_suspicious(&o));
    }

    #[test]
    fn rechazos() {
        assert_eq!(normalize("http://example.com"), Err(OriginError::NotHttps));
        assert_eq!(normalize("https://u:p@example.com"), Err(OriginError::EmbeddedCredentials));
        assert_eq!(normalize("https://[::1]/"), Err(OriginError::UnsupportedHost));
        assert_eq!(normalize("no es url"), Err(OriginError::InvalidUrl));
        assert_eq!(normalize(""), Err(OriginError::InvalidUrl));
        assert_eq!(normalize(&"a".repeat(MAX_URL_LEN + 1)), Err(OriginError::InvalidUrl));
    }
}
