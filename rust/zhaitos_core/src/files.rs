//! Fase 5: Escudo de descargas en Rust (antes en `Shield.IsRiskyFile` y `DownloadShield.cs`).
//!
//! Ademas de la lista de extensiones de C#, detecta trucos habituales para disfrazar ejecutables:
//! * doble extension (`factura.pdf.exe`, tambien con espacios: `foto.jpg      .scr`);
//! * caracteres de control de direccion (RLO: `fact\u{202E}fdp.exe` se ve como `factexe.pdf`);
//! * puntos/espacios finales que Windows elimina (`virus.exe.` se guarda como `virus.exe`);
//! * flujos alternativos NTFS (`archivo.txt:oculto.exe`);
//! * contenido ejecutable con extension inocente (cabecera `MZ` o de acceso directo en `foto.jpg`).
use sha2::{Digest, Sha256};
use std::fs::File;
use std::io::{ErrorKind, Read};
use std::path::Path;

use crate::Status;

pub mod risk {
    pub const EXTENSION: u32 = 1;
    pub const DOUBLE_EXTENSION: u32 = 2;
    pub const BIDI_SPOOF: u32 = 4;
    pub const TRAILING_DOTS: u32 = 8;
    pub const ALT_STREAM: u32 = 16;
    pub const CONTENT_EXECUTABLE: u32 = 32;
}

/// Misma lista que `Shield.RiskyExtensions` (C#).
const RISKY: [&str; 26] = ["exe", "msi", "msix", "appx", "bat", "cmd", "ps1", "psm1", "scr", "js", "jse", "vbs", "vbe",
    "wsf", "jar", "hta", "lnk", "com", "pif", "reg", "dll", "cpl", "iso", "img", "vhd", "vhdx"];

/// Extensiones con las que se suele disfrazar un ejecutable.
const DECOY: [&str; 22] = ["pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "rtf", "jpg", "jpeg", "png",
    "gif", "bmp", "webp", "mp3", "mp4", "avi", "mkv", "zip", "rar", "7z"];

fn is_bidi(c: char) -> bool {
    matches!(c, '\u{200E}' | '\u{200F}' | '\u{202A}'..='\u{202E}' | '\u{2066}'..='\u{2069}' | '\u{061C}')
}

/// Nombre de archivo sin carpeta (acepta `\` y `/`).
pub fn file_name(path: &str) -> &str {
    path.rsplit(|c| c == '\\' || c == '/').next().unwrap_or(path)
}

/// Equivale a `Path.GetExtension` de C#, en minusculas y sin el punto.
pub fn extension(name: &str) -> Option<String> {
    let dot = name.rfind('.')?;
    let ext = &name[dot + 1..];
    (!ext.is_empty()).then(|| ext.to_ascii_lowercase())
}

/// Solo la regla historica de C# (para comparar en modo sombra).
pub fn legacy_risky(path: &str) -> bool {
    extension(file_name(path)).is_some_and(|e| RISKY.contains(&e.as_str()))
}

/// Riesgo segun el nombre. 0 = sin riesgo conocido.
pub fn name_risk(path: &str) -> u32 {
    let raw = file_name(path);
    let mut flags = 0;
    if raw.chars().any(is_bidi) { flags |= risk::BIDI_SPOOF; }
    if raw.contains(':') { flags |= risk::ALT_STREAM; }

    // Lo que Windows guardara de verdad: sin bidi y sin puntos/espacios finales.
    let visible: String = raw.chars().filter(|c| !is_bidi(*c)).collect();
    let stored = visible.trim_end_matches(|c| c == '.' || c == ' ');
    if stored.len() != visible.len() { flags |= risk::TRAILING_DOTS; }
    // En un flujo alternativo, lo que cuenta es el nombre tras el ultimo ':'.
    let stored = stored.rsplit(':').next().unwrap_or(stored);

    if let Some(ext) = extension(stored) {
        if RISKY.contains(&ext.as_str()) {
            flags |= risk::EXTENSION;
            let stem = &stored[..stored.len() - ext.len() - 1];
            if extension(stem.trim_end()).is_some_and(|e| DECOY.contains(&e.as_str())) { flags |= risk::DOUBLE_EXTENSION; }
        }
    }
    // Los trucos de nombre solo son peligrosos si esconden algo; con bidi o ADS se avisa siempre.
    if flags & risk::EXTENSION == 0 { flags &= !(risk::TRAILING_DOTS); }
    flags
}

/// Cabeceras de ejecutables de Windows: PE (`MZ`) y acceso directo (.lnk).
pub fn executable_magic(head: &[u8]) -> bool {
    const LNK: [u8; 8] = [0x4C, 0x00, 0x00, 0x00, 0x01, 0x14, 0x02, 0x00];
    head.starts_with(b"MZ") || head.starts_with(&LNK)
}

pub struct Inspection {
    pub sha256: [u8; 32],
    pub flags: u32,
    pub size: u64,
}

/// Lee el archivo una sola vez: SHA-256 en streaming (memoria constante) + cabecera.
pub fn inspect(path: &Path) -> Result<Inspection, Status> {
    let mut f = File::open(path).map_err(|e| if e.kind() == ErrorKind::NotFound { Status::NotFound } else { Status::InvalidArgument })?;
    let mut hasher = Sha256::new();
    let mut buf = vec![0u8; 64 * 1024];
    let (mut head, mut size) = (Vec::with_capacity(8), 0u64);
    loop {
        let n = match f.read(&mut buf) {
            Ok(0) => break,
            Ok(n) => n,
            Err(e) if e.kind() == ErrorKind::Interrupted => continue,
            Err(_) => return Err(Status::InvalidArgument),
        };
        if head.len() < 8 { head.extend_from_slice(&buf[..n.min(8 - head.len())]); }
        hasher.update(&buf[..n]);
        size += n as u64;
    }
    let name = path.to_string_lossy();
    let mut flags = name_risk(&name);
    if executable_magic(&head) && flags & risk::EXTENSION == 0 { flags |= risk::CONTENT_EXECUTABLE; }
    Ok(Inspection { sha256: hasher.finalize().into(), flags, size })
}

const MAX_SAFE_NAME: usize = 120;

/// Nombre seguro para la cuarentena: sin bidi, controles ni caracteres reservados de Windows.
pub fn safe_name(name: &str) -> String {
    let mut out: String = file_name(name).chars()
        .filter(|c| !is_bidi(*c))
        .map(|c| if c.is_control() || matches!(c, '<' | '>' | ':' | '"' | '/' | '\\' | '|' | '?' | '*') { '_' } else { c })
        .take(MAX_SAFE_NAME)
        .collect();
    let trimmed = out.trim_end_matches(|c| c == '.' || c == ' ').trim_start().len();
    out.truncate(out.trim_end_matches(|c| c == '.' || c == ' ').len());
    if trimmed == 0 { out = "archivo".into(); }
    let upper = out.split('.').next().unwrap_or("").to_ascii_uppercase();
    const RESERVED: [&str; 22] = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8",
        "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];
    if RESERVED.contains(&upper.as_str()) { out.insert(0, '_'); }
    out
}

/// Direccion para el historial del Escudo: sin parametros ni fragmento, maximo 300 caracteres.
pub fn clean_log_url(url: &str) -> String {
    let cut = url.find(|c| c == '?' || c == '#').map_or(url, |i| &url[..i]);
    cut.chars().take(300).collect()
}

/// ¿La salida de MpCmdRun contiene un codigo HRESULT (0x + 8 hex)? Sin regex.
pub fn has_hresult(text: &str) -> bool {
    let b = text.as_bytes();
    b.windows(10).any(|w| w[0] == b'0' && (w[1] | 0x20) == b'x' && w[2..].iter().all(u8::is_ascii_hexdigit))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;

    #[test]
    fn compatible_con_csharp() {
        assert!(legacy_risky(r"C:\Descargas\setup.EXE"));
        assert!(!legacy_risky("foto.jpg"));
        assert_eq!(name_risk("setup.exe"), risk::EXTENSION);
        assert_eq!(name_risk("informe.pdf"), 0);
        assert_eq!(name_risk("sin_extension"), 0);
    }

    #[test]
    fn trucos_de_nombre() {
        assert_eq!(name_risk("factura.pdf.exe"), risk::EXTENSION | risk::DOUBLE_EXTENSION);
        assert_eq!(name_risk("foto.jpg      .scr"), risk::EXTENSION | risk::DOUBLE_EXTENSION);
        let rlo = "fact\u{202E}fdp.exe";
        assert_ne!(name_risk(rlo) & risk::BIDI_SPOOF, 0);
        assert_ne!(name_risk("virus.exe. . ") & risk::TRAILING_DOTS, 0);
        assert_ne!(name_risk("virus.exe. . ") & risk::EXTENSION, 0);
        assert_eq!(name_risk("nota.txt."), 0, "punto final inocente no avisa");
        assert_ne!(name_risk("a.txt:oculto.exe") & (risk::ALT_STREAM | risk::EXTENSION), 0);
    }

    #[test]
    fn contenido_disfrazado_y_hash() {
        let dir = std::env::temp_dir().join(format!("zh_files_{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let p = dir.join("foto.jpg");
        File::create(&p).unwrap().write_all(b"MZ\x90\x00resto").unwrap();
        let i = inspect(&p).unwrap();
        assert_eq!(i.flags, risk::CONTENT_EXECUTABLE);
        assert_eq!(i.size, 9);
        let q = dir.join("vacio.txt");
        File::create(&q).unwrap();
        let e = inspect(&q).unwrap();
        // SHA-256 de la cadena vacia
        assert_eq!(e.sha256[..4], [0xe3, 0xb0, 0xc4, 0x42]);
        assert_eq!(e.flags, 0);
        assert_eq!(inspect(&dir.join("no_existe")).err(), Some(Status::NotFound));
        std::fs::remove_dir_all(&dir).ok();
    }

    #[test]
    fn nombres_seguros_y_textos() {
        assert_eq!(safe_name("fact\u{202E}fdp.exe"), "factfdp.exe");
        assert_eq!(safe_name(r"C:\x\a<b>:c.exe. "), "a_b__c.exe");
        assert_eq!(safe_name("CON.txt"), "_CON.txt");
        assert_eq!(safe_name("..."), "archivo");
        assert_eq!(safe_name(&"ñ".repeat(500)).chars().count(), MAX_SAFE_NAME);
        assert_eq!(clean_log_url("https://a.com/f.exe?token=1#x"), "https://a.com/f.exe");
        assert_eq!(clean_log_url(&"é".repeat(400)).chars().count(), 300);
        assert!(has_hresult("Error 0x80508023 servicio"));
        assert!(!has_hresult("0x8050 corto"));
    }
}
