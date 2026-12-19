//! Fase 6: ranking de sugerencias de la barra de direcciones (antes `OmniboxController.Refresh`).
//! Misma regla que C#: todas las palabras deben aparecer en «titulo + url»; puntuacion = coincidencia
//! inicial (url 110, titulo 90) + puntuacion base; orden estable; sin URLs repetidas; maximo `limit`.
use serde::Deserialize;
use std::collections::HashSet;

pub const MAX_CANDIDATES: usize = 20_000;
pub const MAX_QUERY: usize = 2048;

#[derive(Debug, Deserialize)]
pub struct Candidate {
    #[serde(rename = "t", default)]
    pub title: String,
    #[serde(rename = "u", default)]
    pub url: String,
    #[serde(rename = "s", default)]
    pub score: i32,
}

/// Devuelve los indices de `cands` en el orden en que deben mostrarse.
pub fn rank(cands: &[Candidate], query: &str, limit: usize) -> Vec<u32> {
    let q = query.trim();
    if q.is_empty() || q.len() > MAX_QUERY { return Vec::new(); }
    let ql = q.to_lowercase();
    let words: Vec<&str> = ql.split(' ').filter(|w| !w.is_empty()).collect();

    let mut hits: Vec<(i64, u32)> = Vec::new();
    for (i, c) in cands.iter().enumerate().take(MAX_CANDIDATES) {
        let (tl, ul) = (c.title.to_lowercase(), c.url.to_lowercase());
        let hay = format!("{tl} {ul}");
        if !words.iter().all(|w| hay.contains(w)) { continue; }
        let m = if ul.starts_with(&ql) { 110 } else if tl.starts_with(&ql) { 90 } else { 0 };
        hits.push((m + c.score as i64, i as u32));
    }
    hits.sort_by(|a, b| b.0.cmp(&a.0)); // estable, como OrderByDescending
    let mut seen = HashSet::new();
    hits.into_iter()
        .filter(|&(_, i)| seen.insert(cands[i as usize].url.to_lowercase()))
        .map(|(_, i)| i)
        .take(limit)
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    fn c(t: &str, u: &str, s: i32) -> Candidate { Candidate { title: t.into(), url: u.into(), score: s } }

    #[test]
    fn orden_filtro_y_duplicados() {
        let v = vec![
            c("YouTube", "https://youtube.com/", 85),
            c("Video de you", "https://otro.com/you", 95),
            c("YT pestaña", "https://YOUTUBE.com/", 95),
            c("Nada", "https://x.com", 99),
        ];
        // "you": url de [0] y [2] no empiezan por "you" (empiezan por https); titulo de [0] si (+90)
        assert_eq!(rank(&v, "you", 7), vec![0, 1]);
        assert_eq!(rank(&v, "https://you", 7), vec![2], "[1] no contiene el texto y [0] repite URL");
        assert_eq!(rank(&v, "video otro", 7), vec![1]);
        assert!(rank(&v, "   ", 7).is_empty());
        assert_eq!(rank(&v, "https", 2).len(), 2);
    }
}
