//! Politica de guardado de credenciales equivalente a `CredentialSavePolicy` (C#).
//! "Nunca guardar" sigue en C# porque depende de la boveda desbloqueada.
use crate::origin::{self, OriginError};

pub struct SaveContext<'a> {
    pub page_url: &'a str,
    pub form_action_url: Option<&'a str>,
    pub is_private_window: bool,
    pub is_top_level_frame: bool,
    pub certificate_valid: bool,
    pub navigation_flagged_unsafe: bool,
}

#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Reason {
    Allowed = 0,
    PrivateWindow = 1,
    InFrame = 2,
    BadCertificate = 3,
    UnsafeSite = 4,
    InvalidOrigin = 5,
    ActionNotHttps = 6,
    CrossOriginAction = 7,
    InternationalizedDomain = 8,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Decision {
    pub allowed: bool,
    pub reason: Reason,
    pub requires_confirmation: bool,
    pub origin_error: Option<OriginError>,
}

const fn deny(reason: Reason) -> Decision {
    Decision { allowed: false, reason, requires_confirmation: false, origin_error: None }
}

pub fn evaluate(ctx: &SaveContext<'_>) -> Decision {
    if ctx.is_private_window { return deny(Reason::PrivateWindow); }
    if !ctx.is_top_level_frame { return deny(Reason::InFrame); }
    if !ctx.certificate_valid { return deny(Reason::BadCertificate); }
    if ctx.navigation_flagged_unsafe { return deny(Reason::UnsafeSite); }

    let page = match origin::normalize(ctx.page_url) {
        Ok(o) => o,
        Err(e) => return Decision { origin_error: Some(e), ..deny(Reason::InvalidOrigin) },
    };

    if let Some(action) = ctx.form_action_url.filter(|a| !a.trim().is_empty()) {
        match origin::normalize(action) {
            Err(_) => return deny(Reason::ActionNotHttps),
            Ok(a) if a != page => return deny(Reason::CrossOriginAction),
            Ok(_) => {}
        }
    }

    if origin::is_suspicious(&page) {
        return Decision { allowed: true, reason: Reason::InternationalizedDomain, requires_confirmation: true, origin_error: None };
    }
    Decision { allowed: true, reason: Reason::Allowed, requires_confirmation: false, origin_error: None }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn ctx<'a>(page: &'a str, action: Option<&'a str>) -> SaveContext<'a> {
        SaveContext { page_url: page, form_action_url: action, is_private_window: false,
            is_top_level_frame: true, certificate_valid: true, navigation_flagged_unsafe: false }
    }

    #[test]
    fn orden_de_reglas() {
        let mut c = ctx("http://x.com", None);
        c.is_private_window = true;
        assert_eq!(evaluate(&c).reason, Reason::PrivateWindow);
        c.is_private_window = false;
        assert_eq!(evaluate(&c).reason, Reason::InvalidOrigin);
        assert_eq!(evaluate(&c).origin_error, Some(OriginError::NotHttps));
    }

    #[test]
    fn destino_del_formulario() {
        assert!(evaluate(&ctx("https://a.com/l", Some("https://a.com/post"))).allowed);
        assert!(evaluate(&ctx("https://a.com/l", Some("   "))).allowed);
        assert_eq!(evaluate(&ctx("https://a.com", Some("https://b.com"))).reason, Reason::CrossOriginAction);
        assert_eq!(evaluate(&ctx("https://a.com", Some("http://a.com"))).reason, Reason::ActionNotHttps);
    }

    #[test]
    fn idn_pide_confirmacion() {
        let d = evaluate(&ctx("https://bücher.de", None));
        assert!(d.allowed && d.requires_confirmation);
    }
}
