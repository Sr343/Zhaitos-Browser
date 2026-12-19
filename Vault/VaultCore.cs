// Zhaid Browser - Bóveda de contraseñas (núcleo criptográfico y utilidades)
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZhaidBrowser.Security.Vault;

public class VaultException : Exception
{
    public VaultException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class VaultLockedException : VaultException
{
    public VaultLockedException() : base("La bóveda está bloqueada.") { }
}

public sealed class VaultCorruptedException : VaultException
{
    public VaultCorruptedException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class VaultAuthenticationException : VaultException
{
    public VaultAuthenticationException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class VaultOriginException : VaultException
{
    public VaultOriginException(string message) : base(message) { }
}

public sealed class VaultPolicyException : VaultException
{
    public VaultPolicyException(string message) : base(message) { }
}

public sealed class VaultPaths
{
    public string DirectoryPath { get; }
    public string MasterKeyFile => Path.Combine(DirectoryPath, "masterkey.dpapi");
    public string VaultFile => Path.Combine(DirectoryPath, "vault.json");
    public string BackupFile => Path.Combine(DirectoryPath, "vault.json.bak");
    public string TempFile => Path.Combine(DirectoryPath, "vault.json.tmp");
    public string LockFile => Path.Combine(DirectoryPath, "vault.lock");

    public VaultPaths(string? baseDirectory = null)
    {
        DirectoryPath = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ZhaidBrowser", "Vault");
    }
}

internal sealed class SealedBox
{
    public string Nonce { get; set; } = "";
    public string Tag { get; set; } = "";
    public string Ciphertext { get; set; } = "";
}

internal sealed class StoredCredential
{
    public Guid Id { get; set; }
    public string OriginIndex { get; set; } = "";
    public SealedBox Metadata { get; set; } = new();
    public SealedBox Secret { get; set; } = new();
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

internal sealed class VaultDocument
{
    public int Version { get; set; } = 1;
    public string KdfSalt { get; set; } = "";
    public long Revision { get; set; }
    public List<StoredCredential> Credentials { get; set; } = new();
    public List<string> NeverSaveIndexes { get; set; } = new();

    /// <summary>Datos personales cifrados. Null en bóvedas antiguas para no alterar su firma.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<StoredIdentity>? Identities { get; set; }

    public string Mac { get; set; } = "";
}

internal sealed class StoredIdentity
{
    public Guid Id { get; set; }
    public SealedBox Data { get; set; } = new();
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>Datos personales para autorrellenar formularios.</summary>
public sealed class IdentityData
{
    public Guid Id { get; set; }
    public string Label { get; set; } = "";
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Address { get; set; } = "";
    public string City { get; set; } = "";
    public string PostalCode { get; set; } = "";
    public string Country { get; set; } = "";
}

internal sealed class CredentialMetadata
{
    public string Origin { get; set; } = "";
    public string Username { get; set; } = "";
}

public sealed record CredentialSummary(
    Guid Id, string Origin, string Username, DateTime CreatedUtc, DateTime UpdatedUtc);

[SupportedOSPlatform("windows")]
internal static class DpapiKeyProtector
{
    private static readonly byte[] Entropy =
        SHA256.HashData(Encoding.UTF8.GetBytes("ZhaidBrowser.PasswordVault.MasterKey.v1"));

    public static byte[] Protect(byte[] masterKey) =>
        ProtectedData.Protect(masterKey, Entropy, DataProtectionScope.CurrentUser);

    public static byte[] Unprotect(byte[] protectedKey)
    {
        try
        {
            return ProtectedData.Unprotect(protectedKey, Entropy, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException ex)
        {
            throw new VaultAuthenticationException(
                "No se pudo descifrar la clave maestra con la cuenta actual de Windows.", ex);
        }
    }
}

internal sealed class VaultKeys : IDisposable
{
    public byte[] EncryptionKey { get; }
    public byte[] IndexKey { get; }
    public byte[] IntegrityKey { get; }

    private VaultKeys(byte[] enc, byte[] index, byte[] integrity)
    {
        EncryptionKey = enc;
        IndexKey = index;
        IntegrityKey = integrity;
    }

    public static VaultKeys Derive(byte[] masterKey, byte[] salt)
    {
        if (RustCore.CryptoActive)
        {
            try
            {
                var k = RustCore.DeriveKeys(masterKey, salt);
                return new VaultKeys(k.Enc, k.Index, k.Integrity);
            }
            catch (RustCoreException ex) { Program.Log(ex); }
        }
        return DeriveManaged(masterKey, salt);
    }

    private static VaultKeys DeriveManaged(byte[] masterKey, byte[] salt) => new(
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, 32, salt, Info("encryption")),
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, 32, salt, Info("index")),
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, 32, salt, Info("integrity")));

    private static byte[] Info(string purpose) =>
        Encoding.UTF8.GetBytes("ZhaidBrowser.Vault.v1." + purpose);

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(EncryptionKey);
        CryptographicOperations.ZeroMemory(IndexKey);
        CryptographicOperations.ZeroMemory(IntegrityKey);
    }
}

internal static class AeadCipher
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    public static SealedBox Seal(ReadOnlySpan<byte> plaintext, byte[] key, ReadOnlySpan<byte> aad)
    {
        if (RustCore.CryptoActive)
        {
            try
            {
                var r = RustCore.Seal(plaintext, key, aad);
                return new SealedBox
                {
                    Nonce = Convert.ToBase64String(r.Nonce),
                    Tag = Convert.ToBase64String(r.Tag),
                    Ciphertext = Convert.ToBase64String(r.Ciphertext)
                };
            }
            catch (RustCoreException ex) { Program.Log(ex); }
        }
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
        byte[] ciphertext = new byte[plaintext.Length];
        byte[] tag = new byte[TagSize];

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);

        return new SealedBox
        {
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Ciphertext = Convert.ToBase64String(ciphertext)
        };
    }

    public static byte[] Open(SealedBox box, byte[] key, ReadOnlySpan<byte> aad)
    {
        byte[] nonce, tag, ciphertext;
        try
        {
            nonce = Convert.FromBase64String(box.Nonce);
            tag = Convert.FromBase64String(box.Tag);
            ciphertext = Convert.FromBase64String(box.Ciphertext);
        }
        catch (FormatException ex)
        {
            throw new VaultCorruptedException("Registro cifrado con formato inválido.", ex);
        }

        if (nonce.Length != NonceSize || tag.Length != TagSize)
            throw new VaultCorruptedException("Registro cifrado con tamaño inválido.");

        if (RustCore.CryptoActive)
        {
            try { return RustCore.Open(nonce, tag, ciphertext, key, aad); }
            catch (RustCoreException ex) when (ex.Status == RustStatus.CryptoFailure)
            {
                throw new VaultCorruptedException("Registro alterado o clave incorrecta.", ex);
            }
            catch (RustCoreException ex) { Program.Log(ex); }
        }

        byte[] plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
            return plaintext;
        }
        catch (CryptographicException ex)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new VaultCorruptedException("Registro alterado o clave incorrecta.", ex);
        }
    }
}

public static class OriginNormalizer
{
    /// <summary>Fase 2: compara/usa el nucleo Rust segun ZHAID_RUST_CORE (off/shadow/on).</summary>
    public static bool TryNormalize(string? url, out string origin, out string? error)
    {
        bool ok = TryNormalizeManaged(url, out origin, out error);
        if (!RustCore.TryOrigin(url, out var rOrigin, out int rErr)) return ok;

        bool rOk = rErr == 0;
        if (rOk != ok || (ok && !string.Equals(rOrigin, origin, StringComparison.Ordinal)))
            RustCore.ReportMismatch("origin", $"csharp={(ok ? "ok" : "rechazo")} rust={(rOk ? "ok" : "rechazo")} codigo={rErr}");

        if (!RustCore.Active) return ok;
        origin = rOk ? rOrigin : "";
        error = rOk ? null : RustCore.OriginMessage(rErr);
        return rOk;
    }

    private static bool TryNormalizeManaged(string? url, out string origin, out string? error)
    {
        origin = "";
        error = null;

        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri))
        {
            error = "URL no válida.";
            return false;
        }
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            error = "Solo se admiten sitios HTTPS.";
            return false;
        }
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "La URL contiene credenciales incrustadas.";
            return false;
        }
        if (uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4))
        {
            error = "Tipo de host no admitido.";
            return false;
        }

        string host = uri.IdnHost.TrimEnd('.').ToLower(CultureInfo.InvariantCulture);
        if (host.Length == 0)
        {
            error = "Host vacío.";
            return false;
        }

        origin = uri.IsDefaultPort ? $"https://{host}" : $"https://{host}:{uri.Port}";
        return true;
    }

    public static string Normalize(string url) =>
        TryNormalize(url, out var origin, out var error)
            ? origin
            : throw new VaultOriginException(error ?? "Origen no válido.");

    public static bool IsSuspicious(string origin) =>
        origin.Contains("xn--", StringComparison.OrdinalIgnoreCase);
}

internal sealed class VaultFileStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly VaultPaths _paths;

    public VaultFileStore(VaultPaths paths) => _paths = paths;

    public VaultDocument? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<VaultDocument>(File.ReadAllBytes(path), Json);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Write(VaultDocument doc)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(doc, Json);

        using (var fs = new FileStream(_paths.TempFile, FileMode.Create, FileAccess.Write,
                   FileShare.None, 4096, FileOptions.WriteThrough))
        {
            fs.Write(bytes);
            fs.Flush(flushToDisk: true);
        }

        if (File.Exists(_paths.VaultFile))
            File.Replace(_paths.TempFile, _paths.VaultFile, _paths.BackupFile, ignoreMetadataErrors: true);
        else
            File.Move(_paths.TempFile, _paths.VaultFile);
    }

    public void Quarantine(string path)
    {
        if (!File.Exists(path)) return;
        string target = $"{path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}";
        File.Move(path, target);
    }

    public FileStream AcquireLock(TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (true)
        {
            try
            {
                return new FileStream(_paths.LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(50);
            }
            catch (IOException ex)
            {
                throw new VaultException("Otra instancia está usando la bóveda.", ex);
            }
        }
    }

    public static byte[] Canonical(VaultDocument doc)
    {
        string mac = doc.Mac;
        doc.Mac = "";
        try { return JsonSerializer.SerializeToUtf8Bytes(doc, Json); }
        finally { doc.Mac = mac; }
    }

    public static VaultDocument Clone(VaultDocument doc) =>
        JsonSerializer.Deserialize<VaultDocument>(JsonSerializer.SerializeToUtf8Bytes(doc, Json), Json)
        ?? throw new VaultCorruptedException("No se pudo clonar el documento.");
}

[SupportedOSPlatform("windows")]
internal static class VaultAcl
{
    public static bool TryHarden(string directory)
    {
        try
        {
            var dir = Directory.CreateDirectory(directory);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var user = WindowsIdentity.GetCurrent().User
                       ?? throw new InvalidOperationException("Usuario de Windows desconocido.");

            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(user,
                FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));

            dir.SetAccessControl(security);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException
                                       or InvalidOperationException or PrivilegeNotHeldException)
        {
            return false;
        }
    }
}


/// <summary>HMAC-SHA256 de la boveda: Rust si la autoprueba lo valido, si no C#.</summary>
internal static class VaultHmac
{
    public static byte[] Hash(byte[] key, byte[] data)
    {
        if (RustCore.CryptoActive)
        {
            try { return RustCore.Hmac(key, data); }
            catch (RustCoreException ex) { Program.Log(ex); }
        }
        return HMACSHA256.HashData(key, data);
    }
}
