//! Zhaitos Core (Fase 2): datos, seguridad y estado en Rust.
//! Toda la superficie publica hacia C# esta en `ffi`; el resto es Rust seguro.
#![deny(unsafe_op_in_unsafe_fn)]

pub mod cosmetic;
pub mod crypto;
pub mod dns;
#[cfg(feature = "ultralight")]
pub mod engine;
pub mod error;
pub mod ffi;
pub mod files;
pub mod importer;
pub mod netfilter;
pub mod omnibox;
pub mod origin;
pub mod policy;
pub mod settings;
pub mod state;
pub mod store;
pub mod sync;

pub use error::Status;

/// Version del contrato binario. C# rechaza la DLL si no coincide.
pub const ABI_VERSION: u32 = 10;
