//! Fase 4: motor de bloqueo de red (EasyList, EasyPrivacy, uBlock Origin, Brave) portado desde `AdEngine.cs`.
//!
//! Misma semantica que C#: indices por dominio (`||dominio^`), por token FNV-1a y listas sin token;
//! reglas `$important` > bloqueo > excepciones `@@`; reglas de pagina (`$document`, `$generichide`, `$elemhide`).
//!
//! Mejoras de seguridad respecto a C#:
//! * Comodines con algoritmo iterativo O(n·m): sin recursion ni riesgo de desbordar la pila.
//! * Expresiones regulares con el crate `regex` (tiempo lineal garantizado, sin ReDoS ni tiempos de espera).
//!   Las que usan lookaround o referencias hacia atras no son compatibles y se omiten (se cuentan en `skipped`).
//! * El motor es inmutable tras construirse: `Send + Sync`, se consulta desde cualquier hilo sin bloqueos.
use regex::{Regex, RegexBuilder};
use std::collections::{HashMap, HashSet};

pub mod req {
    pub const DOCUMENT: u16 = 1;
    pub const SUBDOCUMENT: u16 = 2;
    pub const SCRIPT: u16 = 4;
    pub const STYLESHEET: u16 = 8;
    pub const IMAGE: u16 = 16;
    pub const MEDIA: u16 = 32;
    pub const FONT: u16 = 64;
    pub const XHR: u16 = 128;
    pub const PING: u16 = 256;
    pub const WEBSOCKET: u16 = 512;
    pub const OBJECT: u16 = 1024;
    pub const OTHER: u16 = 2048;
    pub const POPUP: u16 = 4096;
    pub const ALL_DEFAULT: u16 = SUBDOCUMENT | SCRIPT | STYLESHEET | IMAGE | MEDIA | FONT | XHR | PING | WEBSOCKET | OBJECT | OTHER;
}

pub mod page {
    pub const ALLOW_ALL: u8 = 1;
    pub const NO_GENERIC: u8 = 2;
    pub const NO_COSMETIC: u8 = 4;
}

const MAX_TOKEN_RUNS: usize = 160;
const REGEX_SIZE_LIMIT: usize = 1 << 20;

pub struct Rule {
    pattern: Box<str>,
    host_anchor: bool,
    start_anchor: bool,
    end_anchor: bool,
    match_case: bool,
    important: bool,
    types: u16,
    party: i8,
    dom_inc: Option<Box<[Box<str>]>>,
    dom_exc: Option<Box<[Box<str>]>>,
    deny_allow: Option<Box<[Box<str>]>>,
    redirect: Option<Box<str>>,
    rx: Option<Regex>,
    rx_literal: Option<Box<str>>,
    page_flag: u8,
}

impl Default for Rule {
    fn default() -> Self {
        Rule { pattern: "*".into(), host_anchor: false, start_anchor: false, end_anchor: false, match_case: false,
               important: false, types: req::ALL_DEFAULT, party: 0, dom_inc: None, dom_exc: None, deny_allow: None,
               redirect: None, rx: None, rx_literal: None, page_flag: 0 }
    }
}

// ───────────────────────────── Utilidades (identicas a C#) ─────────────────────────────

#[inline]
fn is_alnum(b: u8) -> bool { b.is_ascii_alphanumeric() }

#[inline]
fn is_sep(b: u8) -> bool { !(b.is_ascii_alphanumeric() || b == b'_' || b == b'-' || b == b'.' || b == b'%') }

pub fn domain_match(host: &str, d: &str) -> bool {
    if host.is_empty() { return false; }
    if let Some(base) = d.strip_suffix(".*") {
        return host.starts_with(&format!("{base}.")) || host.contains(&format!(".{base}."));
    }
    host == d || (host.len() > d.len() && host.ends_with(d) && host.as_bytes()[host.len() - d.len() - 1] == b'.')
}

const SECOND_LEVEL: [&str; 17] = ["co", "com", "org", "net", "gov", "gob", "edu", "ac", "or", "ne", "go", "mil", "nom", "web", "info", "sch", "firm"];

/// Dominio registrable aproximado (igual que `AdEngine.RegDomain`).
pub fn reg_domain(host: &str) -> &str {
    if host.is_empty() { return host; }
    let parts: Vec<&str> = host.split('.').collect();
    let n = parts.len();
    if n <= 2 { return host; }
    if parts.iter().all(|x| !x.is_empty() && x.bytes().all(|b| b.is_ascii_digit())) { return host; }
    let (last, second) = (parts[n - 1], parts[n - 2]);
    let keep = if last.len() == 2 && SECOND_LEVEL.contains(&second) { 3 } else { 2 };
    let start = host.len() - parts[n - keep..].iter().map(|p| p.len()).sum::<usize>() - (keep - 1);
    &host[start..]
}

fn fnv(bytes: impl Iterator<Item = u8>) -> u32 {
    bytes.fold(2_166_136_261u32, |h, b| (h ^ b as u32).wrapping_mul(16_777_619))
}

fn host_bounds(s: &str) -> (usize, usize) {
    let b = s.as_bytes();
    let start = s.find("://").map_or(0, |i| i + 3);
    let mut e = start;
    while e < b.len() && !matches!(b[e], b'/' | b'?' | b'#' | b':') { e += 1; }
    (start, e)
}

/// Comodines: `*` cualquier texto, `^` separador o fin. Iterativo (vuelta atras solo al ultimo `*`).
fn glob(p: &[u8], u: &[u8], start: usize, end: bool) -> bool {
    let (mut pi, mut ui) = (0usize, start);
    let mut star: Option<(usize, usize)> = None;
    loop {
        if pi < p.len() {
            match p[pi] {
                b'*' => {
                    while pi < p.len() && p[pi] == b'*' { pi += 1; }
                    if pi == p.len() { return true; }
                    star = Some((pi, ui));
                    continue;
                }
                b'^' => {
                    if ui >= u.len() { pi += 1; continue; }
                    if is_sep(u[ui]) { pi += 1; ui += 1; continue; }
                }
                c => {
                    if ui < u.len() && u[ui] == c { pi += 1; ui += 1; continue; }
                }
            }
        } else if !end || ui == u.len() {
            return true;
        }
        match star {
            Some((sp, su)) if su < u.len() => { star = Some((sp, su + 1)); pi = sp; ui = su + 1; }
            _ => return false,
        }
    }
}

// ───────────────────────────── Contexto de peticion ─────────────────────────────

pub struct Ctx<'a> {
    url: &'a str,
    lower: String,
    host: String,
    page_host: &'a str,
    third: bool,
    ty: u16,
}

impl<'a> Ctx<'a> {
    pub fn new(url: &'a str, page_host: &'a str, ty: u16) -> Self {
        let lower = url.to_lowercase();
        let (s, e) = host_bounds(&lower);
        let host = lower[s..e].to_string();
        let third = !page_host.is_empty() && reg_domain(&host) != reg_domain(page_host);
        Ctx { url, lower, host, page_host, third, ty }
    }
}

impl Rule {
    fn options_match(&self, c: &Ctx<'_>) -> bool {
        if self.types & c.ty == 0 { return false; }
        if let Some(d) = &self.deny_allow { if d.iter().any(|x| domain_match(&c.host, x)) { return false; } }
        if self.party > 0 && !c.third { return false; }
        if self.party < 0 && c.third { return false; }
        if let Some(exc) = &self.dom_exc { if exc.iter().any(|x| domain_match(c.page_host, x)) { return false; } }
        if let Some(inc) = &self.dom_inc { if !inc.iter().any(|x| domain_match(c.page_host, x)) { return false; } }
        true
    }

    fn pattern_match(&self, c: &Ctx<'_>) -> bool {
        if let Some(rx) = &self.rx {
            if let Some(lit) = &self.rx_literal { if !c.lower.contains(&**lit) { return false; } }
            return rx.is_match(c.url);
        }
        let url = if self.match_case { c.url } else { c.lower.as_str() };
        let (u, p) = (url.as_bytes(), self.pattern.as_bytes());
        if self.host_anchor {
            let (hs, he) = host_bounds(url);
            return (hs..he).any(|i| (i == hs || u[i - 1] == b'.') && glob(p, u, i, self.end_anchor));
        }
        if self.start_anchor { return glob(p, u, 0, self.end_anchor); }
        // Atajo: si el patron empieza con un literal, solo se prueban las posiciones donde aparece.
        match p.first() {
            Some(&f) if f != b'*' && f != b'^' => (0..u.len()).filter(|&i| u[i] == f).any(|i| glob(p, u, i, self.end_anchor)),
            _ => (0..=u.len()).any(|i| glob(p, u, i, self.end_anchor)),
        }
    }

    fn matches(&self, c: &Ctx<'_>) -> bool { self.options_match(c) && self.pattern_match(c) }
}

// ───────────────────────────── Conjunto indexado ─────────────────────────────

#[derive(Default)]
struct RuleSet {
    hosts: HashMap<Box<str>, Vec<u32>>,
    tokens: HashMap<u32, Vec<u32>>,
    loose: Vec<u32>,
    regexes: Vec<u32>,
    count: usize,
}

impl RuleSet {
    fn add(&mut self, id: u32, r: &Rule) {
        self.count += 1;
        if r.rx.is_some() { self.regexes.push(id); return; }
        if let Some(k) = host_key(r) { self.hosts.entry(k.into()).or_default().push(id); return; }
        match pick_token(r) {
            Some(t) => self.tokens.entry(fnv(t.bytes())).or_default().push(id),
            None => self.loose.push(id),
        }
    }

    fn find(&self, rules: &[Rule], c: &Ctx<'_>) -> Option<u32> {
        if !self.hosts.is_empty() {
            let h = c.host.as_str();
            let mut i = 0;
            loop {
                if let Some(list) = self.hosts.get(&h[i..]) {
                    if let Some(&id) = list.iter().find(|&&id| rules[id as usize].options_match(c)) { return Some(id); }
                }
                match h[i..].find('.') { Some(d) => i += d + 1, None => break }
            }
        }
        let u = c.lower.as_bytes();
        let (n, mut p, mut runs) = (u.len(), 0usize, 0usize);
        while p < n && runs < MAX_TOKEN_RUNS {
            while p < n && !is_alnum(u[p]) { p += 1; }
            let s = p;
            while p < n && is_alnum(u[p]) { p += 1; }
            if p == s { continue; }
            runs += 1;
            if let Some(list) = self.tokens.get(&fnv(u[s..p].iter().copied())) {
                if let Some(&id) = list.iter().find(|&&id| rules[id as usize].matches(c)) { return Some(id); }
            }
        }
        self.loose.iter().chain(&self.regexes).copied().find(|&id| rules[id as usize].matches(c))
    }
}

fn host_key(r: &Rule) -> Option<&str> {
    if !r.host_anchor || r.end_anchor || r.match_case { return None; }
    let p = &*r.pattern;
    if p.len() < 4 || !p.ends_with('^') { return None; }
    let h = &p[..p.len() - 1];
    if !h.contains('.') || h.starts_with('.') || h.ends_with('.') { return None; }
    h.bytes().all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'.' || b == b'-').then_some(h)
}

fn pick_token(r: &Rule) -> Option<String> {
    let p = r.pattern.as_bytes();
    let mut best: Option<(usize, usize)> = None;
    let mut i = 0;
    while i < p.len() {
        if !is_alnum(p[i]) { i += 1; continue; }
        let s = i;
        while i < p.len() && is_alnum(p[i]) { i += 1; }
        let left = if s == 0 { r.host_anchor || r.start_anchor } else { p[s - 1] != b'*' };
        let right = if i == p.len() { r.end_anchor } else { p[i] != b'*' };
        if left && right && best.map_or(true, |(bs, be)| i - s > be - bs) { best = Some((s, i)); }
    }
    best.map(|(s, e)| r.pattern[s..e].to_ascii_lowercase())
}

// ───────────────────────────── Motor ─────────────────────────────

#[derive(Default)]
pub struct NetEngine {
    rules: Vec<Rule>,
    important: RuleSet,
    block: RuleSet,
    allow: RuleSet,
    page_rules: Vec<u32>,
    pub skipped: HashMap<String, u32>,
}

impl NetEngine {
    /// `lines`: lineas de red ya filtradas por C# (sin comentarios, condicionales ni cosmeticas).
    /// `bad`: claves `$badfilter` calculadas por C#.
    pub fn build<'a>(lines: impl Iterator<Item = &'a str>, bad: &HashSet<&str>) -> Self {
        let mut e = NetEngine::default();
        for line in lines {
            let line = line.trim();
            if line.is_empty() || bad.contains(line) { continue; }
            e.parse_network(line);
        }
        e
    }

    pub fn net_count(&self) -> usize { self.important.count + self.block.count + self.allow.count }
    pub fn skipped_count(&self) -> usize { self.skipped.values().map(|&v| v as usize).sum() }
    pub fn redirect(&self, id: u32) -> Option<&str> { self.rules.get(id as usize)?.redirect.as_deref() }

    fn skip(&mut self, why: String) { *self.skipped.entry(why).or_default() += 1; }

    fn push(&mut self, r: Rule) -> Option<u32> {
        let id = u32::try_from(self.rules.len()).ok()?;
        self.rules.push(r);
        Some(id)
    }

    pub fn should_block(&self, url: &str, page_host: &str, ty: u16) -> Option<u32> {
        let c = Ctx::new(url, page_host, ty);
        if let Some(id) = self.important.find(&self.rules, &c) { return Some(id); }
        let blk = self.block.find(&self.rules, &c)?;
        if self.allow.find(&self.rules, &c).is_some() { None } else { Some(blk) }
    }

    pub fn page_flags(&self, page_url: &str, page_host: &str) -> u8 {
        if self.page_rules.is_empty() { return 0; }
        let c = Ctx::new(page_url, page_host, req::DOCUMENT);
        self.page_rules.iter().map(|&id| &self.rules[id as usize]).filter(|r| r.matches(&c)).fold(0, |f, r| f | r.page_flag)
    }

    fn parse_network(&mut self, line: &str) {
        let (exc, body) = match line.strip_prefix("@@") { Some(b) => (true, b), None => (false, line) };
        let (pat, opts) = match option_dollar(body) { Some(d) => (&body[..d], &body[d + 1..]), None => (body, "") };

        let mut r = Rule::default();
        let (mut inc, mut ex, mut pf, mut doc_opt) = (0u16, 0u16, 0u8, false);

        for raw in opts.split(',').filter(|_| !opts.is_empty()) {
            let mut o = raw.trim();
            if o.is_empty() { continue; }
            let neg = o.starts_with('~');
            if neg { o = &o[1..]; }
            let (name, val) = match o.find('=') { Some(eq) => (&o[..eq], &o[eq + 1..]), None => (o, "") };
            let name = name.to_lowercase();
            let t = match name.as_str() {
                "third-party" | "3p" | "strict3p" => { r.party = if neg { -1 } else { 1 }; continue; }
                "first-party" | "1p" | "strict1p" => { r.party = if neg { 1 } else { -1 }; continue; }
                "important" => { r.important = true; continue; }
                "match-case" => { r.match_case = true; continue; }
                "badfilter" => return,
                "domain" | "from" => { if !parse_domains(val, &mut r) { return; } continue; }
                "redirect" => { r.redirect = (!val.is_empty()).then(|| val.into()); continue; }
                "generichide" | "ghide" => { pf |= page::NO_GENERIC; continue; }
                "elemhide" | "ehide" => { pf |= page::NO_COSMETIC; continue; }
                "document" | "doc" => { if !neg { doc_opt = true; } continue; }
                "all" => { inc |= req::ALL_DEFAULT | req::DOCUMENT | req::POPUP; continue; }
                "empty" | "mp4" => continue,
                "denyallow" => match parse_deny_allow(val) {
                    Some(d) => { r.deny_allow = Some(d); continue; }
                    None => { self.skip("$denyallow".into()); return; }
                },
                "popup" | "popunder" => req::POPUP,
                "script" => req::SCRIPT,
                "image" => req::IMAGE,
                "stylesheet" | "css" => req::STYLESHEET,
                "xmlhttprequest" | "xhr" => req::XHR,
                "subdocument" | "frame" => req::SUBDOCUMENT,
                "media" => req::MEDIA,
                "font" => req::FONT,
                "object" | "object-subrequest" => req::OBJECT,
                "ping" => req::PING,
                "websocket" => req::WEBSOCKET,
                "other" => req::OTHER,
                _ => { self.skip(format!("${name}")); return; }
            };
            if neg { ex |= t } else { inc |= t }
        }

        if doc_opt && !exc { inc |= req::DOCUMENT; }
        r.types = (if inc != 0 { inc } else { req::ALL_DEFAULT }) & !ex;
        let page_rule = exc && (pf != 0 || doc_opt);
        if r.types == 0 && !page_rule { return; }

        match parse_pattern(pat, &mut r) {
            Ok(()) => {}
            Err(Some(why)) => { self.skip(why.into()); return; }
            Err(None) => return,
        }

        if page_rule {
            r.page_flag = pf | if doc_opt { page::ALLOW_ALL } else { 0 };
            r.types = req::DOCUMENT;
            if let Some(id) = self.push(r) { self.page_rules.push(id); }
            return;
        }
        if pf != 0 { return; }
        if !exc && &*r.pattern == "*" && r.rx.is_none() && r.party == 0 && r.dom_inc.is_none() && r.types == req::ALL_DEFAULT { return; }

        let important = r.important;
        let Some(id) = self.push(r) else { return };
        let r = &self.rules[id as usize];
        if exc { self.allow.add(id, r) } else if important { self.important.add(id, r) } else { self.block.add(id, r) }
    }
}

fn option_dollar(body: &str) -> Option<usize> {
    let d = body.rfind('$')?;
    if d == body.len() - 1 { return None; }
    body.as_bytes()[d + 1..].iter().all(|&ch| is_alnum(ch) || b"_-=~|,.*: +".contains(&ch)).then_some(d)
}

fn list(v: Vec<String>) -> Option<Box<[Box<str>]>> {
    (!v.is_empty()).then(|| v.into_iter().map(String::into_boxed_str).collect())
}

fn parse_deny_allow(val: &str) -> Option<Box<[Box<str>]>> {
    let mut out = Vec::new();
    for raw in val.split('|') {
        let d = raw.trim().to_lowercase();
        if d.is_empty() { continue; }
        if d.starts_with('~') || d.starts_with('/') || d.contains('*') { return None; }
        out.push(d);
    }
    list(out)
}

fn parse_domains(val: &str, r: &mut Rule) -> bool {
    let (mut inc, mut exc) = (Vec::new(), Vec::new());
    for raw in val.split('|') {
        let mut d = raw.trim().to_lowercase();
        if d.is_empty() { continue; }
        let neg = d.starts_with('~');
        if neg { d.remove(0); }
        if d.is_empty() || d.starts_with('/') { return false; }
        if let Some(star) = d.find('*') { if !(star == d.len() - 1 && d.ends_with(".*")) { return false; } }
        if neg { exc.push(d) } else { inc.push(d) }
    }
    let any = !inc.is_empty() || !exc.is_empty();
    r.dom_inc = list(inc);
    r.dom_exc = list(exc);
    any
}

/// Err(None) = descartar como en C#; Err(Some(motivo)) = descartar y contar como no soportada.
fn parse_pattern(pat: &str, r: &mut Rule) -> Result<(), Option<&'static str>> {
    if pat.len() >= 3 && pat.starts_with('/') && pat.ends_with('/') {
        let inner = &pat[1..pat.len() - 1];
        let lit = regex_literal(inner).ok_or(None)?;
        let rx = RegexBuilder::new(inner).case_insensitive(!r.match_case).size_limit(REGEX_SIZE_LIMIT).build()
            .map_err(|_| Some("regex-no-compatible"))?;
        r.rx = Some(rx);
        r.rx_literal = Some(lit.into());
        return Ok(());
    }
    let mut p = pat;
    if let Some(x) = p.strip_prefix("||") { r.host_anchor = true; p = x; }
    else if let Some(x) = p.strip_prefix('|') { r.start_anchor = true; p = x; }
    if let Some(x) = p.strip_suffix('|') { r.end_anchor = true; p = x; }
    if !r.end_anchor { p = p.trim_end_matches('*'); }
    if !r.host_anchor && !r.start_anchor { p = p.trim_start_matches('*'); }
    let p = if p.is_empty() { "*" } else { p };
    r.pattern = if r.match_case { p.into() } else { p.to_lowercase().into() };
    Ok(())
}

/// Texto fijo que toda coincidencia debe contener; None si no hay uno seguro (igual que C#).
fn regex_literal(rx: &str) -> Option<String> {
    if rx.contains(|c| matches!(c, '|' | '?' | '*' | '{')) { return None; }
    let (mut best, mut cur): (Option<String>, String) = (None, String::new());
    let (mut cls, mut esc) = (false, false);
    let mut chars = rx.chars().map(Some).chain(std::iter::once(None));
    while let Some(ch) = chars.next() {
        let mut alnum = false;
        if let Some(ch) = ch {
            if esc { esc = false; }
            else if ch == '\\' { esc = true; }
            else if cls { if ch == ']' { cls = false; } }
            else if ch == '[' { cls = true; }
            else { alnum = ch.is_ascii_alphanumeric(); }
            if alnum { cur.push(ch.to_ascii_lowercase()); }
        }
        if !alnum {
            if cur.len() >= 3 && best.as_ref().map_or(true, |b| cur.len() > b.len()) { best = Some(cur.clone()); }
            cur.clear();
        }
    }
    best
}

#[cfg(test)]
mod tests {
    use super::*;

    fn engine(lines: &str) -> NetEngine { NetEngine::build(lines.lines(), &HashSet::new()) }

    #[test]
    fn comodines() {
        assert!(glob(b"ads^", b"x.com/ads/1", 6, false));
        assert!(glob(b"ads^", b"x.com/ads", 6, true), "^ coincide con el final");
        assert!(!glob(b"ads^", b"x.com/adsx", 6, false));
        assert!(glob(b"a*b*c", b"aXXbYYc", 0, true));
        assert!(!glob(b"a*b*c", b"aXXbYY", 0, true));
        assert!(glob(b"a*", b"abc", 0, true), "* final acepta todo aunque haya |");
        // Patron patologico: en C# recursivo es exponencial; aqui termina al instante.
        let u = vec![b'a'; 4000];
        assert!(!glob(b"*a*a*a*a*a*a*a*a*b", &u, 0, false));
    }

    #[test]
    fn dominio_registrable() {
        assert_eq!(reg_domain("a.b.example.com"), "example.com");
        assert_eq!(reg_domain("www.bbc.co.uk"), "bbc.co.uk");
        assert_eq!(reg_domain("192.168.0.4"), "192.168.0.4");
        assert_eq!(reg_domain("example.com"), "example.com");
        assert!(domain_match("ads.example.com", "example.com"));
        assert!(!domain_match("badexample.com", "example.com"));
        assert!(domain_match("google.es", "google.*"));
    }

    #[test]
    fn bloqueo_y_excepciones() {
        let e = engine("||ads.example.com^\n/banner/*$image\n@@||ads.example.com/ok^\n||track.net^$third-party,redirect=noop.js\n");
        assert!(e.should_block("https://ads.example.com/x.js", "site.com", req::SCRIPT).is_some());
        assert!(e.should_block("https://ads.example.com/ok/1", "site.com", req::SCRIPT).is_none());
        assert!(e.should_block("https://cdn.com/banner/1.png", "site.com", req::IMAGE).is_some());
        assert!(e.should_block("https://cdn.com/banner/1.js", "site.com", req::SCRIPT).is_none());
        let id = e.should_block("https://track.net/p", "site.com", req::SCRIPT).unwrap();
        assert_eq!(e.redirect(id), Some("noop.js"));
        assert!(e.should_block("https://track.net/p", "track.net", req::SCRIPT).is_none(), "1p no se bloquea");
    }

    #[test]
    fn important_gana_a_excepcion() {
        let e = engine("||x.com^$important\n@@||x.com^");
        assert!(e.should_block("https://x.com/a", "s.com", req::SCRIPT).is_some());
    }

    #[test]
    fn opciones_de_dominio_y_reglas_de_pagina() {
        let e = engine("/ad.js$domain=a.com|~b.a.com\n@@||safe.org^$document\n@@||nogen.org^$generichide");
        assert!(e.should_block("https://c.com/ad.js", "a.com", req::SCRIPT).is_some());
        assert!(e.should_block("https://c.com/ad.js", "b.a.com", req::SCRIPT).is_none());
        assert!(e.should_block("https://c.com/ad.js", "z.com", req::SCRIPT).is_none());
        assert_eq!(e.page_flags("https://safe.org/", "safe.org"), page::ALLOW_ALL);
        assert_eq!(e.page_flags("https://nogen.org/", "nogen.org"), page::NO_GENERIC);
    }

    #[test]
    fn regex_y_no_soportadas() {
        let e = engine("/track[0-9]+pixel/\n/(abc)\\1def/\n||a.com^$csp=foo");
        assert!(e.should_block("https://x.com/TRACK12pixel", "s.com", req::IMAGE).is_some());
        assert_eq!(e.skipped.get("regex-no-compatible"), Some(&1));
        assert_eq!(e.skipped.get("$csp"), Some(&1));
        assert_eq!(e.net_count(), 1);
    }

    #[test]
    fn patron_vacio_no_bloquea_todo() {
        let e = engine("*\n$script");
        assert!(e.should_block("https://a.com/x", "b.com", req::IMAGE).is_none());
        assert!(e.should_block("https://a.com/x", "b.com", req::SCRIPT).is_some());
    }

    #[test]
    fn badfilter_y_unicode() {
        let bad: HashSet<&str> = ["||ads.com^"].into_iter().collect();
        let e = NetEngine::build(["||ads.com^", "/ñandú/"].into_iter(), &bad);
        assert!(e.should_block("https://ads.com/", "x.com", req::SCRIPT).is_none());
        assert!(e.should_block("https://x.com/ñandú/1", "s.com", req::SCRIPT).is_some());
    }
}
