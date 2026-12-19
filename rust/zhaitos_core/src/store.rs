//! Fase 6: escritura duradera de los archivos de datos (favoritos, historial, ajustes...).
//! C# sigue cifrando con DPAPI; Rust escribe el resultado de forma atomica:
//! temporal + `sync_all` (llega al disco) → copia `.bak` → `rename` (en Windows reemplaza el destino).
//! Antes, un corte de luz podia dejar el archivo vacio porque nunca se forzaba la escritura al disco.
use std::fs::{self, File};
use std::io::Write;
use std::path::{Path, PathBuf};

use crate::Status;

pub const MAX_FILE: usize = 128 * 1024 * 1024;

fn with_suffix(p: &Path, suffix: &str) -> PathBuf {
    let mut s = p.as_os_str().to_owned();
    s.push(suffix);
    PathBuf::from(s)
}

pub fn write_atomic(path: &Path, data: &[u8]) -> Result<(), Status> {
    if data.len() > MAX_FILE { return Err(Status::LimitExceeded); }
    let name = path.file_name().ok_or(Status::InvalidArgument)?;
    if name.is_empty() { return Err(Status::InvalidArgument); }
    if let Some(dir) = path.parent() { fs::create_dir_all(dir).map_err(|_| Status::EngineFailure)?; }

    let tmp = with_suffix(path, ".tmp");
    let res = (|| -> std::io::Result<()> {
        let mut f = File::create(&tmp)?;
        f.write_all(data)?;
        f.sync_all()
    })();
    if res.is_err() { let _ = fs::remove_file(&tmp); return Err(Status::EngineFailure); }

    if path.exists() { let _ = fs::copy(path, with_suffix(path, ".bak")); }
    fs::rename(&tmp, path).map_err(|_| { let _ = fs::remove_file(&tmp); Status::EngineFailure })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn escribe_reemplaza_y_respalda() {
        let dir = std::env::temp_dir().join(format!("zh_store_{}", std::process::id()));
        let p = dir.join("sub").join("history.json");
        write_atomic(&p, b"uno").unwrap();
        write_atomic(&p, b"dos").unwrap();
        assert_eq!(fs::read(&p).unwrap(), b"dos");
        assert_eq!(fs::read(with_suffix(&p, ".bak")).unwrap(), b"uno");
        assert!(!with_suffix(&p, ".tmp").exists());
        assert_eq!(write_atomic(&p, &vec![0u8; MAX_FILE + 1]), Err(Status::LimitExceeded));
        assert_eq!(fs::read(&p).unwrap(), b"dos", "un fallo no toca el archivo");
        fs::remove_dir_all(&dir).ok();
    }
}
