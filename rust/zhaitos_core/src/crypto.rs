//! Criptografia de la boveda, compatible byte a byte con el formato v1 de C#:
//! HKDF-SHA256 (info "ZhaidBrowser.Vault.v1.<uso>"), AES-256-GCM (nonce 12, tag 16), HMAC-SHA256.
use aes_gcm::aead::{AeadInPlace, KeyInit};
use aes_gcm::{Aes256Gcm, Nonce, Tag};
use hkdf::Hkdf;
use hmac::{Hmac, Mac};
use sha2::Sha256;
use zeroize::{Zeroize, Zeroizing};

use crate::Status;

pub const KEY_LEN: usize = 32;
pub const NONCE_LEN: usize = 12;
pub const TAG_LEN: usize = 16;
pub const MAC_LEN: usize = 32;
pub const MIN_SALT_LEN: usize = 16;
/// Limite defensivo: ningun registro de la boveda se acerca a este tamano.
pub const MAX_PAYLOAD: usize = 16 * 1024 * 1024;

type HmacSha256 = Hmac<Sha256>;

/// Claves derivadas; se borran de memoria al liberarse.
pub struct VaultKeys {
    pub encryption: Zeroizing<[u8; KEY_LEN]>,
    pub index: Zeroizing<[u8; KEY_LEN]>,
    pub integrity: Zeroizing<[u8; KEY_LEN]>,
}

pub fn derive_keys(master: &[u8], salt: &[u8]) -> Result<VaultKeys, Status> {
    if master.is_empty() || salt.len() < MIN_SALT_LEN { return Err(Status::InvalidArgument); }
    let hk = Hkdf::<Sha256>::new(Some(salt), master);
    let mut keys = VaultKeys {
        encryption: Zeroizing::new([0u8; KEY_LEN]),
        index: Zeroizing::new([0u8; KEY_LEN]),
        integrity: Zeroizing::new([0u8; KEY_LEN]),
    };
    hk.expand(b"ZhaidBrowser.Vault.v1.encryption", &mut keys.encryption[..]).map_err(|_| Status::CryptoFailure)?;
    hk.expand(b"ZhaidBrowser.Vault.v1.index", &mut keys.index[..]).map_err(|_| Status::CryptoFailure)?;
    hk.expand(b"ZhaidBrowser.Vault.v1.integrity", &mut keys.integrity[..]).map_err(|_| Status::CryptoFailure)?;
    Ok(keys)
}

fn cipher(key: &[u8]) -> Result<Aes256Gcm, Status> {
    if key.len() != KEY_LEN { return Err(Status::InvalidArgument); }
    Aes256Gcm::new_from_slice(key).map_err(|_| Status::InvalidArgument)
}

/// Cifra `plaintext` en `out_ct` (mismo tamano) con nonce aleatorio del sistema.
pub fn seal(key: &[u8], plaintext: &[u8], aad: &[u8], out_nonce: &mut [u8; NONCE_LEN],
            out_tag: &mut [u8; TAG_LEN], out_ct: &mut [u8]) -> Result<(), Status> {
    if plaintext.len() > MAX_PAYLOAD || aad.len() > MAX_PAYLOAD { return Err(Status::LimitExceeded); }
    if out_ct.len() != plaintext.len() { return Err(Status::BufferTooSmall); }
    let c = cipher(key)?;
    getrandom::getrandom(&mut out_nonce[..]).map_err(|_| Status::RandomFailure)?;
    out_ct.copy_from_slice(plaintext);
    match c.encrypt_in_place_detached(Nonce::from_slice(&out_nonce[..]), aad, out_ct) {
        Ok(tag) => { out_tag.copy_from_slice(tag.as_slice()); Ok(()) }
        Err(_) => { out_ct.zeroize(); Err(Status::CryptoFailure) }
    }
}

/// Descifra y autentica. Si falla, `out_pt` queda a cero.
pub fn open(key: &[u8], nonce: &[u8], tag: &[u8], ciphertext: &[u8], aad: &[u8],
            out_pt: &mut [u8]) -> Result<(), Status> {
    if nonce.len() != NONCE_LEN || tag.len() != TAG_LEN { return Err(Status::InvalidArgument); }
    if ciphertext.len() > MAX_PAYLOAD || aad.len() > MAX_PAYLOAD { return Err(Status::LimitExceeded); }
    if out_pt.len() != ciphertext.len() { return Err(Status::BufferTooSmall); }
    let c = cipher(key)?;
    out_pt.copy_from_slice(ciphertext);
    c.decrypt_in_place_detached(Nonce::from_slice(nonce), aad, out_pt, Tag::from_slice(tag))
        .map_err(|_| { out_pt.zeroize(); Status::CryptoFailure })
}

pub fn hmac_sha256(key: &[u8], data: &[u8], out: &mut [u8; MAC_LEN]) -> Result<(), Status> {
    if data.len() > MAX_PAYLOAD { return Err(Status::LimitExceeded); }
    let mut m = <HmacSha256 as Mac>::new_from_slice(key).map_err(|_| Status::InvalidArgument)?;
    m.update(data);
    out.copy_from_slice(&m.finalize().into_bytes());
    Ok(())
}

/// Verificacion en tiempo constante.
pub fn hmac_verify(key: &[u8], data: &[u8], expected: &[u8]) -> Result<bool, Status> {
    if data.len() > MAX_PAYLOAD { return Err(Status::LimitExceeded); }
    let mut m = <HmacSha256 as Mac>::new_from_slice(key).map_err(|_| Status::InvalidArgument)?;
    m.update(data);
    Ok(m.verify_slice(expected).is_ok())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn hmac_rfc4231_caso2() {
        let mut out = [0u8; 32];
        hmac_sha256(b"Jefe", b"what do ya want for nothing?", &mut out).unwrap();
        assert_eq!(hex(&out), "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843");
        assert!(hmac_verify(b"Jefe", b"what do ya want for nothing?", &out).unwrap());
        out[0] ^= 1;
        assert!(!hmac_verify(b"Jefe", b"what do ya want for nothing?", &out).unwrap());
    }

    #[test]
    fn aead_ida_y_vuelta_y_alteracion() {
        let keys = derive_keys(&[7u8; 32], &[9u8; 16]).unwrap();
        let (mut n, mut t) = ([0u8; NONCE_LEN], [0u8; TAG_LEN]);
        let pt = b"contrasena secreta";
        let mut ct = [0u8; 18];
        seal(&keys.encryption[..], pt, b"aad", &mut n, &mut t, &mut ct).unwrap();
        let mut back = [0u8; 18];
        open(&keys.encryption[..], &n, &t, &ct, b"aad", &mut back).unwrap();
        assert_eq!(&back, pt);
        assert_eq!(open(&keys.encryption[..], &n, &t, &ct, b"otro", &mut back), Err(Status::CryptoFailure));
        assert_eq!(back, [0u8; 18]);
    }

    #[test]
    fn claves_distintas_y_validacion() {
        let k = derive_keys(&[1u8; 32], &[2u8; 16]).unwrap();
        assert_ne!(*k.encryption, *k.index);
        assert_ne!(*k.index, *k.integrity);
        assert!(derive_keys(&[1u8; 32], &[2u8; 15]).is_err());
    }

    fn hex(b: &[u8]) -> String { b.iter().map(|x| format!("{x:02x}")).collect() }
}
