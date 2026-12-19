/// Codigos de estado del limite FFI. Deben coincidir con `RustStatus` en C#.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Status {
    Ok = 0,
    NullPointer = 1,
    InvalidUtf8 = 2,
    InvalidArgument = 3,
    BufferTooSmall = 4,
    CryptoFailure = 5,
    Panic = 6,
    LockPoisoned = 7,
    LimitExceeded = 8,
    NotFound = 9,
    RandomFailure = 10,
    /// Llamada al motor desde un hilo distinto del que lo inicializo.
    WrongThread = 11,
    /// Faltan las DLL de Ultralight o algun simbolo requerido.
    EngineUnavailable = 12,
    NotInitialized = 13,
    EngineFailure = 14,
    /// Navegacion rechazada por la politica (solo HTTPS).
    Blocked = 15,
}
