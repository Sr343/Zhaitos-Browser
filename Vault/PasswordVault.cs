// Zhaid Browser - Bóveda de contraseñas (API pública)
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace ZhaidBrowser.Security.Vault;

[SupportedOSPlatform("windows")]
public sealed class PasswordVault : IDisposable
{
    public const int CurrentVersion = 1;
    public const int MaxCredentials = 10_000;
    public const int MaxUsernameLength = 512;
    public const int MaxPasswordLength = 4096;

    private readonly VaultPaths _paths;
    private readonly VaultFileStore _store;
    private readonly IUserPresenceVerifier _verifier;
    private readonly TimeSpan _idleTimeout;
    private readonly System.Threading.Timer _idleTimer;
    private readonly object _gate = new();

    private VaultKeys? _keys;
    private VaultDocument? _doc;
    private DateTime _lastActivityUtc = DateTime.UtcNow;
    private bool _disposed;

    public event EventHandler? Locked;

    public bool RecoveredFromBackup { get; private set; }

    public bool IsUnlocked
    {
        get { lock (_gate) return _keys is not null; }
    }

    public PasswordVault(
        VaultPaths? paths = null,
        IUserPresenceVerifier? verifier = null,
        TimeSpan? idleTimeout = null)
    {
        _paths = paths ?? new VaultPaths();
        _store = new VaultFileStore(_paths);
        _verifier = verifier ?? new NoUserPresenceVerifier();
        _idleTimeout = idleTimeout ?? TimeSpan.FromMinutes(5);

        _idleTimer = new System.Threading.Timer(_ => CheckIdle(), null,
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    public async Task UnlockAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (IsUnlocked)
        {
            Touch();
            return;
        }

        await RequirePresenceAsync("Desbloquear la bóveda de Zhaid Browser", cancellationToken)
            .ConfigureAwait(false);

        lock (_gate)
        {
            if (_keys is not null) return;

            Directory.CreateDirectory(_paths.DirectoryPath);
            VaultAcl.TryHarden(_paths.DirectoryPath);

            using var fileLock = _store.AcquireLock();

            bool mainExists = File.Exists(_paths.VaultFile);
            bool backupExists = File.Exists(_paths.BackupFile);
            byte[] master = LoadOrCreateMasterKey(mainExists || backupExists);

            try
            {
                RecoveredFromBackup = false;
                VaultDocument? main = mainExists ? _store.TryRead(_paths.VaultFile) : null;

                if (TryOpen(main, master, out var keys))
                {
                    _keys = keys;
                    _doc = main;
                }
                else
                {
                    VaultDocument? backup = backupExists ? _store.TryRead(_paths.BackupFile) : null;

                    if (TryOpen(backup, master, out keys))
                    {
                        _store.Quarantine(_paths.VaultFile);
                        _store.Write(backup!);
                        _keys = keys;
                        _doc = backup;
                        RecoveredFromBackup = true;
                    }
                    else if (!mainExists && !backupExists)
                    {
                        var doc = new VaultDocument
                        {
                            Version = CurrentVersion,
                            KdfSalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                        };
                        var newKeys = VaultKeys.Derive(master, Convert.FromBase64String(doc.KdfSalt));
                        Sign(doc, newKeys);
                        _store.Write(doc);
                        _keys = newKeys;
                        _doc = doc;
                    }
                    else
                    {
                        throw new VaultCorruptedException(
                            "La bóveda y su copia de seguridad están dañadas o fueron alteradas. " +
                            "No se sobrescribirán para permitir su recuperación manual.");
                    }
                }

                Touch();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(master);
            }
        }
    }

    public void Lock()
    {
        bool wasUnlocked;
        lock (_gate)
        {
            wasUnlocked = _keys is not null;
            _keys?.Dispose();
            _keys = null;
            _doc = null;
        }

        if (wasUnlocked) Locked?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<CredentialSummary> FindForOrigin(string pageUrl)
    {
        string origin = OriginNormalizer.Normalize(pageUrl);

        lock (_gate)
        {
            var keys = RequireKeys();
            var doc = Refresh();
            string index = Index(origin, keys);

            var result = doc.Credentials
                .Where(c => c.OriginIndex == index)
                .Select(c => ToSummary(c, keys))
                .Where(s => string.Equals(s.Origin, origin, StringComparison.Ordinal))
                .OrderBy(s => s.Username, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Touch();
            return result;
        }
    }

    public IReadOnlyList<CredentialSummary> ListAll()
    {
        lock (_gate)
        {
            var keys = RequireKeys();
            var result = Refresh().Credentials
                .Select(c => ToSummary(c, keys))
                .OrderBy(s => s.Origin, StringComparer.Ordinal)
                .ThenBy(s => s.Username, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Touch();
            return result;
        }
    }

    public async Task<char[]> GetPasswordForAutofillAsync(
        Guid id, string pageUrl, bool requireUserPresence = false,
        CancellationToken cancellationToken = default)
    {
        string origin = OriginNormalizer.Normalize(pageUrl);
        if (requireUserPresence)
            await RequirePresenceAsync("Autorrellenar contraseña", cancellationToken).ConfigureAwait(false);

        return DecryptPassword(id, origin);
    }

    public async Task<char[]> RevealPasswordAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await RequirePresenceAsync("Mostrar contraseña guardada", cancellationToken).ConfigureAwait(false);
        return DecryptPassword(id, requiredOrigin: null);
    }

    public Guid SaveCredential(string pageUrl, string username, ReadOnlySpan<char> password)
    {
        string origin = OriginNormalizer.Normalize(pageUrl);
        ValidateUsername(username);
        if (password.IsEmpty || password.Length > MaxPasswordLength)
            throw new VaultPolicyException("Longitud de contraseña no válida.");

        byte[] passwordBytes = new byte[Encoding.UTF8.GetByteCount(password)];
        Encoding.UTF8.GetBytes(password, passwordBytes);

        try
        {
            return Mutate((doc, keys) =>
            {
                string index = Index(origin, keys);
                if (doc.NeverSaveIndexes.Contains(index))
                    throw new VaultPolicyException("Este sitio está marcado como \"Nunca guardar\".");

                DateTime now = DateTime.UtcNow;

                foreach (var existing in doc.Credentials.Where(c => c.OriginIndex == index))
                {
                    var meta = OpenMetadata(existing, keys);
                    if (string.Equals(meta.Username, username, StringComparison.Ordinal))
                    {
                        existing.Secret = AeadCipher.Seal(passwordBytes, keys.EncryptionKey,
                            Aad("secret", existing.Id, index));
                        existing.UpdatedUtc = now;
                        return existing.Id;
                    }
                }

                if (doc.Credentials.Count >= MaxCredentials)
                    throw new VaultPolicyException("Se alcanzó el número máximo de credenciales.");

                Guid id = Guid.NewGuid();
                doc.Credentials.Add(new StoredCredential
                {
                    Id = id,
                    OriginIndex = index,
                    Metadata = SealMetadata(new CredentialMetadata { Origin = origin, Username = username },
                        id, index, keys),
                    Secret = AeadCipher.Seal(passwordBytes, keys.EncryptionKey, Aad("secret", id, index)),
                    CreatedUtc = now,
                    UpdatedUtc = now
                });
                return id;
            });
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    /// <summary>Importa muchas credenciales en una sola escritura cifrada.</summary>
    public (int Added, int Updated, int Skipped) ImportCredentials(IEnumerable<(string Url, string User, char[] Password)> items)
    {
        var prepared = new List<(string Origin, string User, byte[] Pwd)>();
        int skipped = 0;
        try
        {
            foreach (var it in items)
            {
                if (!OriginNormalizer.TryNormalize(it.Url, out var origin, out _) ||
                    it.Password.Length == 0 || it.Password.Length > MaxPasswordLength)
                {
                    skipped++;
                    continue;
                }
                string user = string.IsNullOrWhiteSpace(it.User) ? "(sin usuario)" : it.User.Trim();
                if (user.Length > MaxUsernameLength)
                {
                    skipped++;
                    continue;
                }
                byte[] b = new byte[Encoding.UTF8.GetByteCount(it.Password)];
                Encoding.UTF8.GetBytes(it.Password, b);
                prepared.Add((origin, user, b));
            }

            if (prepared.Count == 0) return (0, 0, skipped);

            int added = 0, updated = 0, rejected = 0;
            Mutate((doc, keys) =>
            {
                added = updated = rejected = 0;
                var users = new Dictionary<string, List<(StoredCredential Cred, string User)>>();
                DateTime now = DateTime.UtcNow;

                foreach (var (origin, user, pwd) in prepared)
                {
                    string index = Index(origin, keys);
                    if (doc.NeverSaveIndexes.Contains(index))
                    {
                        rejected++;
                        continue;
                    }

                    if (!users.TryGetValue(index, out var known))
                    {
                        known = doc.Credentials.Where(c => c.OriginIndex == index)
                            .Select(c => (c, OpenMetadata(c, keys).Username)).ToList();
                        users[index] = known;
                    }

                    var match = known.FirstOrDefault(k => string.Equals(k.User, user, StringComparison.Ordinal)).Cred;
                    if (match != null)
                    {
                        match.Secret = AeadCipher.Seal(pwd, keys.EncryptionKey, Aad("secret", match.Id, index));
                        match.UpdatedUtc = now;
                        updated++;
                        continue;
                    }

                    if (doc.Credentials.Count >= MaxCredentials)
                    {
                        rejected++;
                        continue;
                    }

                    Guid id = Guid.NewGuid();
                    var cred = new StoredCredential
                    {
                        Id = id,
                        OriginIndex = index,
                        Metadata = SealMetadata(new CredentialMetadata { Origin = origin, Username = user }, id, index, keys),
                        Secret = AeadCipher.Seal(pwd, keys.EncryptionKey, Aad("secret", id, index)),
                        CreatedUtc = now,
                        UpdatedUtc = now
                    };
                    doc.Credentials.Add(cred);
                    known.Add((cred, user));
                    added++;
                }
                return true;
            });

            return (added, updated, skipped + rejected);
        }
        finally
        {
            foreach (var p in prepared) CryptographicOperations.ZeroMemory(p.Pwd);
        }
    }

    public bool DeleteCredential(Guid id) =>
        Mutate((doc, _) => doc.Credentials.RemoveAll(c => c.Id == id) > 0);

    public void SetNeverSave(string pageUrl, bool neverSave)
    {
        string origin = OriginNormalizer.Normalize(pageUrl);
        Mutate((doc, keys) =>
        {
            string index = Index(origin, keys);
            doc.NeverSaveIndexes.Remove(index);
            if (neverSave) doc.NeverSaveIndexes.Add(index);
            return true;
        });
    }

    public bool IsNeverSave(string pageUrl)
    {
        if (!OriginNormalizer.TryNormalize(pageUrl, out var origin, out _)) return true;
        lock (_gate)
        {
            var keys = RequireKeys();
            return Refresh().NeverSaveIndexes.Contains(Index(origin, keys));
        }
    }

    // ───────────── Datos personales ─────────────

    public const int MaxIdentities = 500;
    public const int MaxFieldLength = 512;

    public IReadOnlyList<IdentityData> ListIdentities()
    {
        lock (_gate)
        {
            var keys = RequireKeys();
            var list = (Refresh().Identities ?? new List<StoredIdentity>())
                .Select(i => OpenIdentity(i, keys))
                .OrderBy(i => i.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();
            Touch();
            return list;
        }
    }

    public Guid SaveIdentity(IdentityData data)
    {
        foreach (var v in new[] { data.Label, data.Name, data.Email, data.Phone, data.Address, data.City, data.PostalCode, data.Country })
            if ((v ?? "").Length > MaxFieldLength)
                throw new VaultPolicyException("Uno de los campos es demasiado largo.");

        return Mutate((doc, keys) =>
        {
            doc.Identities ??= new List<StoredIdentity>();
            Guid id = data.Id == Guid.Empty ? Guid.NewGuid() : data.Id;
            data.Id = id;

            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(data);
            try
            {
                var box = AeadCipher.Seal(bytes, keys.EncryptionKey, Aad("identity", id, ""));
                var existing = doc.Identities.FirstOrDefault(x => x.Id == id);
                if (existing != null)
                {
                    existing.Data = box;
                    existing.UpdatedUtc = DateTime.UtcNow;
                }
                else
                {
                    if (doc.Identities.Count >= MaxIdentities)
                        throw new VaultPolicyException("Se alcanzó el número máximo de perfiles personales.");
                    doc.Identities.Add(new StoredIdentity { Id = id, Data = box, UpdatedUtc = DateTime.UtcNow });
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
            return id;
        });
    }

    public bool DeleteIdentity(Guid id) =>
        Mutate((doc, _) => (doc.Identities?.RemoveAll(x => x.Id == id) ?? 0) > 0);

    private static IdentityData OpenIdentity(StoredIdentity stored, VaultKeys keys)
    {
        byte[] bytes = AeadCipher.Open(stored.Data, keys.EncryptionKey, Aad("identity", stored.Id, ""));
        try
        {
            var data = JsonSerializer.Deserialize<IdentityData>(bytes)
                       ?? throw new VaultCorruptedException("Perfil personal vacío.");
            data.Id = stored.Id;
            return data;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private char[] DecryptPassword(Guid id, string? requiredOrigin)
    {
        lock (_gate)
        {
            var keys = RequireKeys();
            var credential = Refresh().Credentials.FirstOrDefault(c => c.Id == id)
                             ?? throw new VaultException("Credencial no encontrada.");

            var meta = OpenMetadata(credential, keys);
            if (requiredOrigin is not null &&
                !string.Equals(meta.Origin, requiredOrigin, StringComparison.Ordinal))
            {
                throw new VaultOriginException("La página actual no coincide con el sitio de la credencial.");
            }

            byte[] bytes = AeadCipher.Open(credential.Secret, keys.EncryptionKey,
                Aad("secret", credential.Id, credential.OriginIndex));
            try
            {
                Touch();
                return Encoding.UTF8.GetChars(bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
    }

    private T Mutate<T>(Func<VaultDocument, VaultKeys, T> change)
    {
        lock (_gate)
        {
            var keys = RequireKeys();
            using var fileLock = _store.AcquireLock();

            VaultDocument current = _doc!;
            VaultDocument? disk = _store.TryRead(_paths.VaultFile);
            if (disk is not null && disk.Revision > current.Revision)
            {
                if (disk.KdfSalt != current.KdfSalt || !VerifyMac(disk, keys))
                    throw new VaultCorruptedException("La bóveda en disco fue modificada de forma no válida.");
                current = disk;
            }

            VaultDocument working = VaultFileStore.Clone(current);
            T result = change(working, keys);
            working.Revision = current.Revision + 1;
            Sign(working, keys);
            _store.Write(working);

            _doc = working;
            Touch();
            return result;
        }
    }

    private VaultDocument Refresh()
    {
        var keys = RequireKeys();
        VaultDocument? disk = _store.TryRead(_paths.VaultFile);
        if (disk is not null && disk.Revision > _doc!.Revision &&
            disk.KdfSalt == _doc.KdfSalt && VerifyMac(disk, keys))
        {
            _doc = disk;
        }
        return _doc!;
    }

    private byte[] LoadOrCreateMasterKey(bool vaultDataExists)
    {
        if (File.Exists(_paths.MasterKeyFile))
        {
            byte[] master = DpapiKeyProtector.Unprotect(File.ReadAllBytes(_paths.MasterKeyFile));
            if (master.Length != 32)
            {
                CryptographicOperations.ZeroMemory(master);
                throw new VaultCorruptedException("La clave maestra tiene un tamaño inválido.");
            }
            return master;
        }

        if (vaultDataExists)
            throw new VaultCorruptedException(
                "Falta masterkey.dpapi pero existe una bóveda. No se generará otra clave para evitar pérdida de datos.");

        byte[] newMaster = RandomNumberGenerator.GetBytes(32);
        byte[] blob = DpapiKeyProtector.Protect(newMaster);
        using (var fs = new FileStream(_paths.MasterKeyFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            fs.Write(blob);
            fs.Flush(flushToDisk: true);
        }
        return newMaster;
    }

    private static bool TryOpen(VaultDocument? doc, byte[] master, out VaultKeys? keys)
    {
        keys = null;
        if (doc is null || doc.Version != CurrentVersion) return false;

        byte[] salt;
        try { salt = Convert.FromBase64String(doc.KdfSalt); }
        catch (FormatException) { return false; }
        if (salt.Length < 16) return false;

        var candidate = VaultKeys.Derive(master, salt);
        if (!VerifyMac(doc, candidate))
        {
            candidate.Dispose();
            return false;
        }

        keys = candidate;
        return true;
    }

    private static void Sign(VaultDocument doc, VaultKeys keys) =>
        doc.Mac = Convert.ToBase64String(
            VaultHmac.Hash(keys.IntegrityKey, VaultFileStore.Canonical(doc)));

    private static bool VerifyMac(VaultDocument doc, VaultKeys keys)
    {
        byte[] expected;
        try { expected = Convert.FromBase64String(doc.Mac); }
        catch (FormatException) { return false; }

        byte[] actual = VaultHmac.Hash(keys.IntegrityKey, VaultFileStore.Canonical(doc));
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string Index(string origin, VaultKeys keys) =>
        Convert.ToBase64String(VaultHmac.Hash(keys.IndexKey, Encoding.UTF8.GetBytes(origin)));

    private static byte[] Aad(string purpose, Guid id, string originIndex) =>
        Encoding.UTF8.GetBytes($"ZhaidVault|v{CurrentVersion}|{purpose}|{id:D}|{originIndex}");

    private static SealedBox SealMetadata(CredentialMetadata meta, Guid id, string index, VaultKeys keys)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(meta);
        try { return AeadCipher.Seal(bytes, keys.EncryptionKey, Aad("meta", id, index)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static CredentialMetadata OpenMetadata(StoredCredential credential, VaultKeys keys)
    {
        byte[] bytes = AeadCipher.Open(credential.Metadata, keys.EncryptionKey,
            Aad("meta", credential.Id, credential.OriginIndex));
        try
        {
            return JsonSerializer.Deserialize<CredentialMetadata>(bytes)
                   ?? throw new VaultCorruptedException("Metadatos de credencial vacíos.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static CredentialSummary ToSummary(StoredCredential c, VaultKeys keys)
    {
        var meta = OpenMetadata(c, keys);
        return new CredentialSummary(c.Id, meta.Origin, meta.Username, c.CreatedUtc, c.UpdatedUtc);
    }

    private static void ValidateUsername(string username)
    {
        if (string.IsNullOrWhiteSpace(username) || username.Length > MaxUsernameLength)
            throw new VaultPolicyException("Nombre de usuario no válido.");
    }

    private async Task RequirePresenceAsync(string reason, CancellationToken cancellationToken)
    {
        if (!await _verifier.VerifyAsync(reason, cancellationToken).ConfigureAwait(false))
            throw new VaultAuthenticationException("Verificación de usuario cancelada o fallida.");
    }

    private VaultKeys RequireKeys()
    {
        ThrowIfDisposed();
        return _keys ?? throw new VaultLockedException();
    }

    private void Touch() => _lastActivityUtc = DateTime.UtcNow;

    private void CheckIdle()
    {
        bool expired;
        lock (_gate)
            expired = _keys is not null && DateTime.UtcNow - _lastActivityUtc > _idleTimeout;

        if (expired) Lock();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock
            or SessionSwitchReason.ConsoleDisconnect
            or SessionSwitchReason.RemoteDisconnect
            or SessionSwitchReason.SessionLogoff)
        {
            Lock();
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) Lock();
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed) return;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _idleTimer.Dispose();
        Lock();
        _disposed = true;
    }
}
