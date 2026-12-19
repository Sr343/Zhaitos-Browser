// Zhaitos Browser - Fase 2: puente con el nucleo Rust (zhaitos_core.dll, ABI v2).
// Modo por variable de entorno ZHAID_RUST_CORE:
//   off    (predeterminado) -> solo codigo C#; comportamiento identico a V145.
//   shadow -> calcula en C# y en Rust, usa C# y registra discrepancias (sin datos sensibles).
//   on     -> usa Rust para origen/politica; cripto solo si supera la autoprueba de compatibilidad.
// Si la DLL falta o es de otra version, se vuelve a C# automaticamente.
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ZhaidBrowser;

internal enum RustCoreMode { Off, Shadow, On }

internal enum RustStatus
{
    Ok = 0, NullPointer = 1, InvalidUtf8 = 2, InvalidArgument = 3, BufferTooSmall = 4, CryptoFailure = 5,
    Panic = 6, LockPoisoned = 7, LimitExceeded = 8, NotFound = 9, RandomFailure = 10,
    WrongThread = 11, EngineUnavailable = 12, NotInitialized = 13, EngineFailure = 14, Blocked = 15
}

internal sealed class RustCoreException : Exception
{
    public RustStatus Status { get; }
    public RustCoreException(string op, RustStatus status) : base($"zhaitos_core.{op}: {status}") => Status = status;
}

internal static class RustNative
{
    private const string Lib = "zhaitos_core";
    internal const uint ExpectedAbi = 10;

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint zh_abi_version();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_origin_normalize(byte[] url, nuint urlLen, byte[]? output, nuint cap,
        out nuint written, out int originError);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_policy_evaluate(byte[] page, nuint pageLen, byte[] action, nuint actionLen,
        byte hasAction, uint flags, out byte allowed, out int reason, out byte confirm, out int originError);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_vault_derive_keys(byte[] master, nuint masterLen, byte[] salt, nuint saltLen, byte[] out96);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_aead_seal(byte[] key, nuint keyLen, byte[] pt, nuint ptLen, byte[] aad, nuint aadLen,
        byte[] nonce12, byte[] tag16, byte[] ct, nuint ctLen);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_aead_open(byte[] key, nuint keyLen, byte[] nonce, nuint nonceLen, byte[] tag, nuint tagLen,
        byte[] ct, nuint ctLen, byte[] aad, nuint aadLen, byte[] pt, nuint ptLen);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_hmac_sha256(byte[] key, nuint keyLen, byte[] data, nuint dataLen, byte[] out32);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern RustSessionHandle zh_session_new();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void zh_session_free(IntPtr handle);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_session_open_tab(RustSessionHandle h, byte[] url, nuint urlLen, byte[] title, nuint titleLen, out ulong id);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_session_update(RustSessionHandle h, ulong id, byte[] url, nuint urlLen, byte[] title, nuint titleLen);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_session_set_flags(RustSessionHandle h, ulong id, uint flags);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_session_activate(RustSessionHandle h, ulong id);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_session_close(RustSessionHandle h, ulong id);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_session_count(RustSessionHandle h, out nuint count);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_session_export(RustSessionHandle h, byte[]? output, nuint cap, out nuint written);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_session_import(RustSessionHandle h, byte[] json, nuint len);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_net_build(byte[] lines, nuint linesLen, byte[] bad, nuint badLen, out RustNetHandle handle);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void zh_net_free(IntPtr handle);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_net_should_block(RustNetHandle h, byte[] url, nuint urlLen, byte[] pageHost, nuint pageLen,
        ushort type, out uint rule);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_net_page_flags(RustNetHandle h, byte[] url, nuint urlLen, byte[] pageHost, nuint pageLen, out byte flags);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_net_rule_redirect(RustNetHandle h, uint rule, byte[]? output, nuint cap, out nuint written);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_net_stats(RustNetHandle h, out nuint rules, out nuint skipped);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_file_name_risk(byte[] path, nuint len, out uint flags, out byte legacy);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_file_inspect(byte[] path, nuint len, byte[] sha32, out uint flags, out ulong size);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_text_clean(uint which, byte[] input, nuint len, byte[]? output, nuint cap, out nuint written);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_text_has_hresult(byte[] input, nuint len, out byte result);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_omnibox_rank(byte[] cands, nuint candsLen, byte[] query, nuint queryLen,
        uint[] outIdx, nuint cap, out nuint count);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_settings_sanitize(byte[] json, nuint len, byte[]? output, nuint cap, out nuint written, out uint fixes);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_store_write(byte[] path, nuint pathLen, byte[] data, nuint dataLen);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_cos_build(byte[] lines, nuint len, out RustCosHandle handle);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void zh_cos_free(IntPtr handle);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_cos_query(RustCosHandle h, uint kind, byte[] host, nuint hostLen, byte flags,
        byte[] extra, nuint extraLen, byte[] output, nuint cap, out nuint written);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_cos_has_scriptlets(RustCosHandle h, byte[] host, nuint hostLen, out byte result);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_cos_stats(RustCosHandle h, out uint cosmetic, out uint scriptlets, out uint procedural);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_import_parse(uint kind, byte[] data, nuint len, byte[] output, nuint cap, out nuint written);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_import_chromium_decrypt(byte[] blob, nuint blobLen, byte[] key, nuint keyLen,
        byte[] output, nuint cap, out nuint written, out uint result);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_history_merge(byte[] existing, nuint existingLen, byte[] incoming, nuint incomingLen,
        uint maxItems, uint[] outIdx, nuint cap, out nuint count, out nuint added);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_dns_build_query(byte[] host, nuint hostLen, ushort qtype, byte[] output, nuint cap, out nuint written);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_dns_parse(byte[] resp, nuint respLen, byte[] host, nuint hostLen, ushort qtype,
        byte[] output, nuint cap, out nuint written);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_net_validate(uint kind, byte[] value, nuint len, out byte ok);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_net_normalize_sites(byte[] lines, nuint len, byte[] output, nuint cap, out nuint written);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_sync_validate_project(byte[] url, nuint urlLen, byte[] key, nuint keyLen, byte[] output, nuint cap, out nuint written);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_sync_parse_session(byte[] json, nuint len, long nowUnix, byte[] prev, nuint prevLen,
        byte[] output, nuint cap, out nuint written);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_sync_extract_error(byte[] body, nuint len, byte[] fallback, nuint fbLen, byte[] output, nuint cap, out nuint written);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int zh_sync_merge_favorites(byte[] local, nuint localLen, byte[] rows, nuint rowsLen,
        byte[] output, nuint cap, out nuint written);

    internal static void Check(string op, int status)
    {
        if (status != 0) throw new RustCoreException(op, (RustStatus)status);
    }
}

/// <summary>Handle de sesion Rust; se libera una sola vez aunque haya excepciones.</summary>
internal sealed class RustSessionHandle : SafeHandle
{
    public RustSessionHandle() : base(IntPtr.Zero, ownsHandle: true) { }
    public override bool IsInvalid => handle == IntPtr.Zero;
    protected override bool ReleaseHandle() { RustNative.zh_session_free(handle); return true; }
}

internal static class RustCore
{
    public static RustCoreMode Mode { get; } = ReadMode();
    private static readonly Lazy<bool> _available = new(Probe, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<bool> _cryptoOk = new(CryptoSelfTest, LazyThreadSafetyMode.ExecutionAndPublication);
    private static int _mismatches;

    public static bool Available => Mode != RustCoreMode.Off && _available.Value;
    public static bool Active => Mode == RustCoreMode.On && Available;
    public static bool CryptoActive => Active && _cryptoOk.Value;
    public static int Mismatches => Volatile.Read(ref _mismatches);

    /// <summary>Variable de entorno ZHAID_RUST_CORE o, si no existe, el archivo
    /// %LOCALAPPDATA%\ZhaidBrowser\rust-core.txt (util al abrir el navegador desde un acceso directo).</summary>
    private static RustCoreMode ReadMode()
    {
        // Fase 12: la prueba de rendimiento necesita los dos motores a la vez.
        if (Environment.GetCommandLineArgs().Contains("--rust-bench")) return RustCoreMode.Shadow;
        string? v = Environment.GetEnvironmentVariable("ZHAID_RUST_CORE");
        if (string.IsNullOrWhiteSpace(v))
        {
            try
            {
                string f = Path.Combine(Paths.Data, "rust-core.txt");
                if (File.Exists(f) && new FileInfo(f).Length < 64) v = File.ReadAllText(f);
            }
            catch { }
        }
        return ParseMode(v);
    }

    private static RustCoreMode ParseMode(string? v) =>
        (v ?? "").Trim().ToLowerInvariant() switch
        {
            "on" or "1" or "true" => RustCoreMode.On,
            "shadow" => RustCoreMode.Shadow,
            _ => RustCoreMode.Off
        };

    private static bool Probe()
    {
        try
        {
            uint abi = RustNative.zh_abi_version();
            if (abi == RustNative.ExpectedAbi) return true;
            Program.Log(new InvalidOperationException($"zhaitos_core ABI {abi}, se esperaba {RustNative.ExpectedAbi}. Se usa C#."));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Program.Log(new InvalidOperationException("zhaitos_core no disponible; se usa C#.", ex));
        }
        return false;
    }

    /// <summary>Solo se registran areas y codigos, nunca URLs, usuarios ni claves.</summary>
    public static void ReportMismatch(string area, string detail)
    {
        if (Interlocked.Increment(ref _mismatches) <= 50)
            Program.Log(new InvalidOperationException($"RustCore discrepancia [{area}] {detail}"));
    }

    private static void Fail(string op, Exception ex)
    {
        if (Interlocked.Increment(ref _mismatches) <= 50)
            Program.Log(new InvalidOperationException($"RustCore fallo [{op}]; se usa C#.", ex));
    }

    // ───────────── Origen ─────────────

    /// <summary>false = Rust no disponible o fallo interno (usar C#). originError 0 = valido.</summary>
    public static bool TryOrigin(string? url, out string origin, out int originError)
    {
        origin = ""; originError = 0;
        if (!Available) return false;
        try
        {
            byte[] u = Encoding.UTF8.GetBytes(url ?? "");
            byte[] buf = new byte[256];
            int st = RustNative.zh_origin_normalize(u, (nuint)u.Length, buf, (nuint)buf.Length, out var w, out originError);
            if (st == (int)RustStatus.BufferTooSmall)
            {
                buf = new byte[checked((int)w)];
                st = RustNative.zh_origin_normalize(u, (nuint)u.Length, buf, (nuint)buf.Length, out w, out originError);
            }
            RustNative.Check("origin", st);
            if (originError == 0) origin = Encoding.UTF8.GetString(buf, 0, checked((int)w));
            return true;
        }
        catch (Exception ex) { Fail("origin", ex); return false; }
    }

    public static string OriginMessage(int code) => code switch
    {
        2 => "Solo se admiten sitios HTTPS.",
        3 => "La URL contiene credenciales incrustadas.",
        4 => "Tipo de host no admitido.",
        5 => "Host vacío.",
        _ => "URL no válida."
    };

    // ───────────── Politica ─────────────

    public static bool TryPolicy(string page, string? action, bool isPrivate, bool topLevel, bool certValid,
        bool flaggedUnsafe, out bool allowed, out int reason, out bool confirm, out int originError)
    {
        allowed = false; reason = 0; confirm = false; originError = 0;
        if (!Available) return false;
        try
        {
            byte[] p = Encoding.UTF8.GetBytes(page ?? "");
            byte[] a = Encoding.UTF8.GetBytes(action ?? "");
            uint flags = (isPrivate ? 1u : 0) | (topLevel ? 2u : 0) | (certValid ? 4u : 0) | (flaggedUnsafe ? 8u : 0);
            RustNative.Check("policy", RustNative.zh_policy_evaluate(p, (nuint)p.Length, a, (nuint)a.Length,
                (byte)(action is null ? 0 : 1), flags, out byte al, out reason, out byte cf, out originError));
            allowed = al != 0; confirm = cf != 0;
            return true;
        }
        catch (Exception ex) { Fail("policy", ex); return false; }
    }

    public static string PolicyMessage(int reason, int originError) => reason switch
    {
        1 => "En ventanas privadas no se guardan credenciales.",
        2 => "El formulario está dentro de un iframe.",
        3 => "El certificado del sitio no es válido.",
        4 => "El sitio fue marcado como peligroso.",
        5 => OriginMessage(originError),
        6 => "El formulario envía los datos a un destino que no es HTTPS.",
        7 => "El formulario envía la contraseña a otro sitio.",
        _ => "Origen no válido."
    };

    // ───────────── Criptografia (formato de boveda v1, compatible con C#) ─────────────

    public static (byte[] Enc, byte[] Index, byte[] Integrity) DeriveKeys(byte[] master, byte[] salt)
    {
        byte[] all = new byte[96];
        try
        {
            RustNative.Check("derive", RustNative.zh_vault_derive_keys(master, (nuint)master.Length, salt, (nuint)salt.Length, all));
            return (all[..32], all[32..64], all[64..]);
        }
        finally { CryptographicOperations.ZeroMemory(all); }
    }

    public static (byte[] Nonce, byte[] Tag, byte[] Ciphertext) Seal(ReadOnlySpan<byte> plaintext, byte[] key, ReadOnlySpan<byte> aad)
    {
        byte[] pt = plaintext.ToArray();
        byte[] ad = aad.ToArray();
        try
        {
            byte[] nonce = new byte[12], tag = new byte[16], ct = new byte[pt.Length];
            RustNative.Check("seal", RustNative.zh_aead_seal(key, (nuint)key.Length, pt, (nuint)pt.Length, ad, (nuint)ad.Length,
                nonce, tag, ct, (nuint)ct.Length));
            return (nonce, tag, ct);
        }
        finally { CryptographicOperations.ZeroMemory(pt); }
    }

    /// <summary>Lanza RustCoreException(CryptoFailure) si el registro fue alterado o la clave es incorrecta.</summary>
    public static byte[] Open(byte[] nonce, byte[] tag, byte[] ciphertext, byte[] key, ReadOnlySpan<byte> aad)
    {
        byte[] ad = aad.ToArray();
        byte[] pt = new byte[ciphertext.Length];
        int st = RustNative.zh_aead_open(key, (nuint)key.Length, nonce, (nuint)nonce.Length, tag, (nuint)tag.Length,
            ciphertext, (nuint)ciphertext.Length, ad, (nuint)ad.Length, pt, (nuint)pt.Length);
        if (st != 0) { CryptographicOperations.ZeroMemory(pt); RustNative.Check("open", st); }
        return pt;
    }

    public static byte[] Hmac(byte[] key, byte[] data)
    {
        byte[] mac = new byte[32];
        RustNative.Check("hmac", RustNative.zh_hmac_sha256(key, (nuint)key.Length, data, (nuint)data.Length, mac));
        return mac;
    }

    /// <summary>Verifica compatibilidad cruzada C# ↔ Rust antes de confiar la boveda a Rust.</summary>
    private static bool CryptoSelfTest()
    {
        byte[] master = RandomNumberGenerator.GetBytes(32), salt = RandomNumberGenerator.GetBytes(16);
        byte[] data = RandomNumberGenerator.GetBytes(97), aad = Encoding.UTF8.GetBytes("ZhaidVault|selftest");
        try
        {
            byte[] mEnc = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, salt, Encoding.UTF8.GetBytes("ZhaidBrowser.Vault.v1.encryption"));
            byte[] mIdx = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, salt, Encoding.UTF8.GetBytes("ZhaidBrowser.Vault.v1.index"));
            byte[] mInt = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, salt, Encoding.UTF8.GetBytes("ZhaidBrowser.Vault.v1.integrity"));
            var r = DeriveKeys(master, salt);
            bool ok = mEnc.AsSpan().SequenceEqual(r.Enc) && mIdx.AsSpan().SequenceEqual(r.Index) && mInt.AsSpan().SequenceEqual(r.Integrity);

            ok &= HMACSHA256.HashData(mInt, data).AsSpan().SequenceEqual(Hmac(mInt, data));

            // Rust cifra -> C# descifra
            var (n1, t1, c1) = Seal(data, mEnc, aad);
            byte[] p1 = new byte[c1.Length];
            using (var aes = new AesGcm(mEnc, 16)) aes.Decrypt(n1, c1, t1, p1, aad);
            ok &= p1.AsSpan().SequenceEqual(data);

            // C# cifra -> Rust descifra
            byte[] n2 = RandomNumberGenerator.GetBytes(12), t2 = new byte[16], c2 = new byte[data.Length];
            using (var aes = new AesGcm(mEnc, 16)) aes.Encrypt(n2, data, c2, t2, aad);
            ok &= Open(n2, t2, c2, mEnc, aad).AsSpan().SequenceEqual(data);

            // Un registro alterado debe rechazarse
            t2[0] ^= 0x01;
            try { Open(n2, t2, c2, mEnc, aad); ok = false; }
            catch (RustCoreException ex) when (ex.Status == RustStatus.CryptoFailure) { }

            foreach (var k in new[] { mEnc, mIdx, mInt, r.Enc, r.Index, r.Integrity }) CryptographicOperations.ZeroMemory(k);
            if (!ok) ReportMismatch("crypto", "autoprueba fallida; la boveda sigue en C#");
            return ok;
        }
        catch (Exception ex) { Fail("crypto-selftest", ex); return false; }
        finally { CryptographicOperations.ZeroMemory(master); }
    }
}

/// <summary>Estado de sesion (pestanas) gestionado en Rust. Disponible para la Fase 3; aun no reemplaza al de BrowserForm.</summary>
internal sealed class RustSession : IDisposable
{
    public const uint Pinned = 1, Muted = 2, Discarded = 4;
    private readonly RustSessionHandle _h;

    public RustSession()
    {
        _h = RustNative.zh_session_new();
        if (_h.IsInvalid) throw new RustCoreException("session_new", RustStatus.Panic);
    }

    private static byte[] U(string? s) => Encoding.UTF8.GetBytes(s ?? "");

    public ulong OpenTab(string url, string title)
    {
        byte[] u = U(url), t = U(title);
        RustNative.Check("open_tab", RustNative.zh_session_open_tab(_h, u, (nuint)u.Length, t, (nuint)t.Length, out ulong id));
        return id;
    }

    public void Update(ulong id, string url, string title)
    {
        byte[] u = U(url), t = U(title);
        RustNative.Check("update", RustNative.zh_session_update(_h, id, u, (nuint)u.Length, t, (nuint)t.Length));
    }

    public void SetFlags(ulong id, uint flags) => RustNative.Check("set_flags", RustNative.zh_session_set_flags(_h, id, flags));
    public void Activate(ulong id) => RustNative.Check("activate", RustNative.zh_session_activate(_h, id));
    public void Close(ulong id) => RustNative.Check("close", RustNative.zh_session_close(_h, id));

    public int Count
    {
        get { RustNative.Check("count", RustNative.zh_session_count(_h, out nuint n)); return checked((int)n); }
    }

    public string ExportJson()
    {
        int st = RustNative.zh_session_export(_h, null, 0, out nuint need);
        if (st != (int)RustStatus.BufferTooSmall) RustNative.Check("export", st);
        byte[] buf = new byte[checked((int)need)];
        RustNative.Check("export", RustNative.zh_session_export(_h, buf, (nuint)buf.Length, out nuint w));
        return Encoding.UTF8.GetString(buf, 0, checked((int)w));
    }

    public void ImportJson(string json)
    {
        byte[] b = U(json);
        RustNative.Check("import", RustNative.zh_session_import(_h, b, (nuint)b.Length));
    }

    public void Dispose() => _h.Dispose();
}

/// <summary>Handle del motor de red Rust. El SafeHandle impide liberarlo mientras haya consultas en curso.</summary>
internal sealed class RustNetHandle : SafeHandle
{
    public RustNetHandle() : base(IntPtr.Zero, ownsHandle: true) { }
    public override bool IsInvalid => handle == IntPtr.Zero;
    protected override bool ReleaseHandle() { RustNative.zh_net_free(handle); return true; }
}

/// <summary>Fase 4 · Motor de bloqueo de red en Rust (inmutable, seguro entre hilos).</summary>
internal sealed class RustNetFilter
{
    private const uint NoRule = uint.MaxValue;
    private readonly RustNetHandle _h;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, NetRule> _rules = new();
    public int RuleCount { get; }
    public int SkippedCount { get; }

    private RustNetFilter(RustNetHandle h)
    {
        _h = h;
        if (RustNative.zh_net_stats(h, out nuint rules, out nuint skipped) == 0)
        {
            RuleCount = (int)Math.Min(rules, (nuint)int.MaxValue);
            SkippedCount = (int)Math.Min(skipped, (nuint)int.MaxValue);
        }
    }

    public static RustNetFilter? TryBuild(string lines, IEnumerable<string> bad)
    {
        if (!RustCore.Available) return null;
        try
        {
            byte[] l = Encoding.UTF8.GetBytes(lines), b = Encoding.UTF8.GetBytes(string.Join("\n", bad));
            int st = RustNative.zh_net_build(l, (nuint)l.Length, b, (nuint)b.Length, out var h);
            if (st != 0 || h.IsInvalid) { h.Dispose(); RustNative.Check("net_build", st == 0 ? (int)RustStatus.Panic : st); }
            return new RustNetFilter(h);
        }
        catch (Exception ex) { Program.Log(new InvalidOperationException("Motor de red Rust no disponible; se usa C#.", ex)); return null; }
    }

    /// <summary>false = error interno (registrado). rule = null si la peticion puede pasar.</summary>
    public bool TryShouldBlock(string url, string pageHost, ushort type, out NetRule? rule)
    {
        rule = null;
        try
        {
            byte[] u = Encoding.UTF8.GetBytes(url ?? ""), p = Encoding.UTF8.GetBytes(pageHost ?? "");
            RustNative.Check("net_should_block", RustNative.zh_net_should_block(_h, u, (nuint)u.Length, p, (nuint)p.Length, type, out uint id));
            if (id != NoRule) rule = _rules.GetOrAdd(id, Describe);
            return true;
        }
        catch (Exception ex) { RustCore.ReportMismatch("netfilter-error", ex.Message); return false; }
    }

    public bool TryPageFlags(string url, string pageHost, out PageFlags flags)
    {
        flags = PageFlags.None;
        try
        {
            byte[] u = Encoding.UTF8.GetBytes(url ?? ""), p = Encoding.UTF8.GetBytes(pageHost ?? "");
            RustNative.Check("net_page_flags", RustNative.zh_net_page_flags(_h, u, (nuint)u.Length, p, (nuint)p.Length, out byte f));
            flags = (PageFlags)f;
            return true;
        }
        catch (Exception ex) { RustCore.ReportMismatch("pageflags-error", ex.Message); return false; }
    }

    /// <summary>Solo se necesita $redirect: es lo unico que BrowserForm lee de la regla.</summary>
    private NetRule Describe(uint id)
    {
        int st = RustNative.zh_net_rule_redirect(_h, id, null, 0, out nuint need);
        if (st != (int)RustStatus.BufferTooSmall || need == 0) return new NetRule();
        byte[] buf = new byte[checked((int)need)];
        if (RustNative.zh_net_rule_redirect(_h, id, buf, (nuint)buf.Length, out nuint w) != 0) return new NetRule();
        return new NetRule { Redirect = Encoding.UTF8.GetString(buf, 0, checked((int)w)) };
    }
}

/// <summary>Fase 5 · Escudo de descargas en Rust. Todos los metodos devuelven null si Rust no esta disponible.</summary>
internal static class RustFiles
{
    [Flags]
    public enum Risk : uint
    {
        None = 0, Extension = 1, DoubleExtension = 2, BidiSpoof = 4, TrailingDots = 8, AltStream = 16, ContentExecutable = 32
    }

    public static (Risk Flags, bool Legacy)? NameRisk(string? path)
    {
        if (!RustCore.Available) return null;
        try
        {
            byte[] b = Encoding.UTF8.GetBytes(path ?? "");
            RustNative.Check("file_name_risk", RustNative.zh_file_name_risk(b, (nuint)b.Length, out uint f, out byte legacy));
            return ((Risk)f, legacy != 0);
        }
        catch (Exception ex) { RustCore.ReportMismatch("file-name-error", ex.Message); return null; }
    }

    /// <summary>SHA-256 en hexadecimal + riesgo por nombre y contenido, leyendo el archivo una vez.</summary>
    public static (string Sha256, Risk Flags)? Inspect(string path)
    {
        if (!RustCore.Active) return null;
        try
        {
            byte[] b = Encoding.UTF8.GetBytes(path), sha = new byte[32];
            RustNative.Check("file_inspect", RustNative.zh_file_inspect(b, (nuint)b.Length, sha, out uint f, out _));
            return (Convert.ToHexString(sha).ToLowerInvariant(), (Risk)f);
        }
        catch (Exception ex) { RustCore.ReportMismatch("file-inspect-error", ex.Message); return null; }
    }

    private static string? Clean(uint which, string input)
    {
        if (!RustCore.Active) return null;
        try
        {
            byte[] b = Encoding.UTF8.GetBytes(input ?? "");
            int st = RustNative.zh_text_clean(which, b, (nuint)b.Length, null, 0, out nuint need);
            if (st == 0) return "";
            if (st != (int)RustStatus.BufferTooSmall) RustNative.Check("text_clean", st);
            byte[] o = new byte[checked((int)need)];
            RustNative.Check("text_clean", RustNative.zh_text_clean(which, b, (nuint)b.Length, o, (nuint)o.Length, out nuint w));
            return Encoding.UTF8.GetString(o, 0, checked((int)w));
        }
        catch (Exception ex) { RustCore.ReportMismatch("text-clean-error", ex.Message); return null; }
    }

    public static string? SafeName(string name) => Clean(0, name);
    public static string? CleanLogUrl(string url) => Clean(1, url);

    public static bool? HasHresult(string text)
    {
        if (!RustCore.Active) return null;
        try
        {
            byte[] b = Encoding.UTF8.GetBytes(text ?? "");
            RustNative.Check("has_hresult", RustNative.zh_text_has_hresult(b, (nuint)b.Length, out byte r));
            return r != 0;
        }
        catch (Exception ex) { RustCore.ReportMismatch("hresult-error", ex.Message); return null; }
    }

    public static string Describe(Risk r)
    {
        var parts = new List<string>();
        if (r.HasFlag(Risk.DoubleExtension)) parts.Add("doble extensión (p. ej. .pdf.exe)");
        if (r.HasFlag(Risk.BidiSpoof)) parts.Add("caracteres invisibles que invierten el nombre");
        if (r.HasFlag(Risk.TrailingDots)) parts.Add("puntos o espacios al final que ocultan la extensión");
        if (r.HasFlag(Risk.AltStream)) parts.Add("flujo de datos oculto (:) en el nombre");
        if (r.HasFlag(Risk.ContentExecutable)) parts.Add("el contenido es un programa aunque la extensión parezca inofensiva");
        return string.Join("; ", parts);
    }
}

/// <summary>Fase 6 · Datos: ranking del omnibox, validacion de ajustes y escritura duradera.</summary>
internal static class RustData
{
    /// <summary>Indices de <paramref name="cands"/> en orden de aparicion; null si Rust no esta disponible.</summary>
    public static int[]? RankOmnibox(IReadOnlyList<OmniboxSuggestion> cands, string query, int limit)
    {
        if (!RustCore.Available) return null;
        try
        {
            byte[] json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(cands.Select(c => new { t = c.Title, u = c.Url, s = c.Score }));
            byte[] q = Encoding.UTF8.GetBytes(query);
            uint[] idx = new uint[limit];
            RustNative.Check("omnibox", RustNative.zh_omnibox_rank(json, (nuint)json.Length, q, (nuint)q.Length, idx, (nuint)idx.Length, out nuint n));
            int count = (int)Math.Min(n, (nuint)limit);
            var result = new int[count];
            for (int i = 0; i < count; i++)
            {
                if (idx[i] >= cands.Count) throw new RustCoreException("omnibox", RustStatus.InvalidArgument);
                result[i] = (int)idx[i];
            }
            return result;
        }
        catch (Exception ex) { RustCore.ReportMismatch("omnibox-error", ex.Message); return null; }
    }

    /// <summary>Corrige ajustes peligrosos o imposibles. Devuelve el objeto (corregido solo en modo "on").</summary>
    public static AppSettings Sanitize(AppSettings settings, out int fixes)
    {
        fixes = 0;
        if (!RustCore.Available) return settings;
        try
        {
            byte[] json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(settings);
            int st = RustNative.zh_settings_sanitize(json, (nuint)json.Length, null, 0, out nuint need, out uint f);
            if (st != (int)RustStatus.BufferTooSmall) RustNative.Check("settings", st);
            byte[] buf = new byte[checked((int)need)];
            RustNative.Check("settings", RustNative.zh_settings_sanitize(json, (nuint)json.Length, buf, (nuint)buf.Length, out nuint w, out f));
            fixes = (int)f;
            if (fixes == 0) return settings;
            if (!RustCore.Active)
            {
                RustCore.ReportMismatch("settings", $"{fixes} valor(es) se corregirian en modo on");
                return settings;
            }
            Program.Log(new InvalidOperationException($"settings.json: {fixes} valor(es) no válidos corregidos."));
            return System.Text.Json.JsonSerializer.Deserialize<AppSettings>(new ReadOnlySpan<byte>(buf, 0, checked((int)w))) ?? settings;
        }
        catch (Exception ex) { RustCore.ReportMismatch("settings-error", ex.Message); fixes = 0; return settings; }
    }

    /// <summary>true si Rust escribio el archivo; false = usar el metodo de C#.</summary>
    public static bool TryWrite(string path, byte[] data)
    {
        if (!RustCore.Active) return false;
        try
        {
            byte[] p = Encoding.UTF8.GetBytes(path);
            RustNative.Check("store_write", RustNative.zh_store_write(p, (nuint)p.Length, data, (nuint)data.Length));
            return true;
        }
        catch (Exception ex) { RustCore.ReportMismatch("store-error", ex.Message); return false; }
    }
}

internal sealed class RustCosHandle : SafeHandle
{
    public RustCosHandle() : base(IntPtr.Zero, ownsHandle: true) { }
    public override bool IsInvalid => handle == IntPtr.Zero;
    protected override bool ReleaseHandle() { RustNative.zh_cos_free(handle); return true; }
}

/// <summary>Fase 7 · Filtros cosmeticos, procedurales y scriptlets en Rust (inmutable, seguro entre hilos).</summary>
internal sealed class RustCosFilter
{
    internal sealed record ScriptletUse(string host, string name, string[] args);

    private readonly RustCosHandle _h;
    private static readonly byte[] Empty = Array.Empty<byte>();

    private RustCosFilter(RustCosHandle h) => _h = h;

    public static RustCosFilter? TryBuild(string lines)
    {
        if (!RustCore.Available) return null;
        try
        {
            byte[] l = Encoding.UTF8.GetBytes(lines);
            int st = RustNative.zh_cos_build(l, (nuint)l.Length, out var h);
            if (st != 0 || h.IsInvalid) { h.Dispose(); RustNative.Check("cos_build", st == 0 ? (int)RustStatus.Panic : st); }
            return new RustCosFilter(h);
        }
        catch (Exception ex) { Program.Log(new InvalidOperationException("Filtros cosméticos Rust no disponibles; se usa C#.", ex)); return null; }
    }

    private string? Raw(uint kind, string host, PageFlags flags, byte[] extra)
    {
        try
        {
            byte[] hb = Encoding.UTF8.GetBytes(host ?? "");
            byte[] buf = new byte[64 * 1024];
            for (int attempt = 0; attempt < 2; attempt++)
            {
                int st = RustNative.zh_cos_query(_h, kind, hb, (nuint)hb.Length, (byte)flags, extra, (nuint)extra.Length, buf, (nuint)buf.Length, out nuint w);
                if (st == 0) return Encoding.UTF8.GetString(buf, 0, checked((int)w));
                if (st != (int)RustStatus.BufferTooSmall || attempt == 1) RustNative.Check("cos_query", st);
                buf = new byte[checked((int)w)];
            }
            return null;
        }
        catch (Exception ex) { RustCore.ReportMismatch("cosmetic-error", ex.Message); return null; }
    }

    public List<string>? Query(uint kind, string host, PageFlags flags) =>
        Raw(kind, host, flags, Empty) is { } j ? System.Text.Json.JsonSerializer.Deserialize<List<string>>(j) : null;

    public List<string>? QueryClassIds(string host, IList<string> classes, IList<string> ids, PageFlags flags)
    {
        byte[] extra = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { c = classes, i = ids });
        return Raw(1, host, flags, extra) is { } j ? System.Text.Json.JsonSerializer.Deserialize<List<string>>(j) : null;
    }

    public List<ScriptletUse>? Scriptlets(string host) =>
        Raw(3, host, PageFlags.None, Empty) is { } j ? System.Text.Json.JsonSerializer.Deserialize<List<ScriptletUse>>(j) : null;

    public bool? HasScriptlets(string host)
    {
        try
        {
            byte[] hb = Encoding.UTF8.GetBytes(host ?? "");
            RustNative.Check("cos_has", RustNative.zh_cos_has_scriptlets(_h, hb, (nuint)hb.Length, out byte r));
            return r != 0;
        }
        catch (Exception ex) { RustCore.ReportMismatch("cosmetic-error", ex.Message); return null; }
    }
}

/// <summary>Fase 8 · Importacion desde otros navegadores y fusion del historial en Rust.</summary>
internal static class RustImport
{
    private sealed record BookmarkDto(string title, string url);
    private sealed record LoginDto(string url, string user, string password);

    /// <summary>Llama a zh_import_parse ampliando el bufer si hace falta. El bufer se borra al terminar.</summary>
    private static (int Status, byte[] Buf, int Len) Parse(uint kind, byte[] data)
    {
        byte[] buf = new byte[Math.Max(64 * 1024, data.Length * 2 + 1024)];
        int st = RustNative.zh_import_parse(kind, data, (nuint)data.Length, buf, (nuint)buf.Length, out nuint w);
        if (st == (int)RustStatus.BufferTooSmall)
        {
            CryptographicOperations.ZeroMemory(buf);
            buf = new byte[checked((int)w)];
            st = RustNative.zh_import_parse(kind, data, (nuint)data.Length, buf, (nuint)buf.Length, out w);
        }
        return (st, buf, (int)Math.Min(w, (nuint)buf.Length));
    }

    /// <summary>kind 0 = Bookmarks de Chromium (JSON), 1 = HTML de marcadores.</summary>
    public static List<Item>? Bookmarks(uint kind, string text)
    {
        if (!RustCore.Available) return null;
        try
        {
            var (st, buf, len) = Parse(kind, Encoding.UTF8.GetBytes(text));
            RustNative.Check("import_bookmarks", st);
            var list = System.Text.Json.JsonSerializer.Deserialize<List<BookmarkDto>>(new ReadOnlySpan<byte>(buf, 0, len)) ?? new();
            return list.Select(b => new Item { Title = b.title, Url = b.url }).ToList();
        }
        catch (Exception ex) { RustCore.ReportMismatch("import-error", ex.Message); return null; }
    }

    /// <summary>null = Rust no disponible (usar C#). Lanza InvalidDataException con el mismo mensaje que C# si el CSV no sirve.</summary>
    public static List<ImportedLogin>? PasswordCsv(string text)
    {
        if (!RustCore.Available) return null;
        byte[] data = Encoding.UTF8.GetBytes(text);
        byte[]? buf = null;
        try
        {
            var (st, b, len) = Parse(2, data);
            buf = b;
            if (st == (int)RustStatus.InvalidArgument && len > 0)
                throw new InvalidDataException(Encoding.UTF8.GetString(buf, 0, len));
            RustNative.Check("import_csv", st);
            var list = System.Text.Json.JsonSerializer.Deserialize<List<LoginDto>>(new ReadOnlySpan<byte>(buf, 0, len)) ?? new();
            return list.Select(l => new ImportedLogin { Url = l.url, User = l.user, Password = l.password.ToCharArray() }).ToList();
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) { RustCore.ReportMismatch("import-error", ex.Message); return null; }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
            if (buf != null) CryptographicOperations.ZeroMemory(buf);
        }
    }

    /// <summary>Result: 0 descifrada, 1 App-Bound, 2 no descifrable, 3 DPAPI antiguo (lo hace C#).</summary>
    public static (uint Result, char[]? Plain)? DecryptChromium(byte[] blob, byte[]? key)
    {
        if (!RustCore.Available) return null;
        byte[] buf = new byte[Math.Max(16, blob.Length)];
        try
        {
            byte[] k = key ?? Array.Empty<byte>();
            RustNative.Check("import_decrypt", RustNative.zh_import_chromium_decrypt(blob, (nuint)blob.Length, k, (nuint)k.Length,
                buf, (nuint)buf.Length, out nuint w, out uint result));
            return (result, result == 0 ? Encoding.UTF8.GetChars(buf, 0, checked((int)w)) : null);
        }
        catch (Exception ex) { RustCore.ReportMismatch("import-error", ex.Message); return null; }
        finally { CryptographicOperations.ZeroMemory(buf); }
    }

    /// <summary>Order: indices sobre existing ++ incoming. Mismo criterio que BrowserForm.MergeHistory.</summary>
    public static (int[] Order, int Added)? MergeHistory(IReadOnlyList<Item> existing, IReadOnlyList<Item> incoming, int max)
    {
        if (!RustCore.Available) return null;
        try
        {
            byte[] ex = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(existing.Select(x => new object[] { x.Url, x.Time.Ticks }));
            byte[] inc = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(incoming.Select(x => new object[] { x.Url, x.Time.Ticks }));
            uint[] idx = new uint[Math.Max(1, Math.Min(max, existing.Count + incoming.Count))];
            RustNative.Check("history_merge", RustNative.zh_history_merge(ex, (nuint)ex.Length, inc, (nuint)inc.Length, (uint)max,
                idx, (nuint)idx.Length, out nuint count, out nuint added));
            int total = existing.Count + incoming.Count;
            var order = new int[(int)count];
            for (int i = 0; i < order.Length; i++)
            {
                if (idx[i] >= total) throw new RustCoreException("history_merge", RustStatus.InvalidArgument);
                order[i] = (int)idx[i];
            }
            return (order, (int)added);
        }
        catch (Exception ex) { RustCore.ReportMismatch("history-error", ex.Message); return null; }
    }
}

/// <summary>Fase 9 · DNS cifrado (construccion y analisis de mensajes DoH) y validaciones del tunel en Rust.</summary>
internal static class RustNet
{
    /// <summary>Valor del parametro dns= ; null si Rust no esta disponible o el nombre no es valido.</summary>
    public static string? DohQuery(string host, int qtype)
    {
        if (!RustCore.Available) return null;
        try
        {
            byte[] h = Encoding.UTF8.GetBytes(host), buf = new byte[1024];
            int st = RustNative.zh_dns_build_query(h, (nuint)h.Length, (ushort)qtype, buf, (nuint)buf.Length, out nuint w);
            if (st == (int)RustStatus.InvalidArgument) return null;
            RustNative.Check("dns_query", st);
            return Encoding.ASCII.GetString(buf, 0, checked((int)w));
        }
        catch (Exception ex) { RustCore.ReportMismatch("dns-error", ex.Message); return null; }
    }

    public static List<System.Net.IPAddress>? ParseDoh(byte[] resp, string host, int qtype)
    {
        if (!RustCore.Available) return null;
        try
        {
            byte[] h = Encoding.UTF8.GetBytes(host), buf = new byte[64 * 17];
            RustNative.Check("dns_parse", RustNative.zh_dns_parse(resp, (nuint)resp.Length, h, (nuint)h.Length, (ushort)qtype,
                buf, (nuint)buf.Length, out nuint w));
            var list = new List<System.Net.IPAddress>();
            int n = checked((int)w);
            for (int p = 0; p < n;)
            {
                int len = buf[p];
                if ((len != 4 && len != 16) || p + 1 + len > n) break;
                list.Add(new System.Net.IPAddress(new ReadOnlySpan<byte>(buf, p + 1, len)));
                p += 1 + len;
            }
            return list;
        }
        catch (Exception ex) { RustCore.ReportMismatch("dns-error", ex.Message); return null; }
    }

    public static bool? Validate(uint kind, string? value)
    {
        if (!RustCore.Available || value == null) return null;
        try
        {
            byte[] v = Encoding.UTF8.GetBytes(value);
            RustNative.Check("net_validate", RustNative.zh_net_validate(kind, v, (nuint)v.Length, out byte ok));
            return ok != 0;
        }
        catch (Exception ex) { RustCore.ReportMismatch("net-error", ex.Message); return null; }
    }

    private sealed record SitesDto(List<string> ok, List<string> bad);

    public static (List<string> Ok, List<string> Bad)? NormalizeSites(IEnumerable<string> lines)
    {
        if (!RustCore.Available) return null;
        try
        {
            byte[] l = Encoding.UTF8.GetBytes(string.Join("\n", lines.Select(x => (x ?? "").Replace('\n', ' ').Replace('\r', ' '))));
            byte[] buf = new byte[Math.Max(4096, l.Length * 2 + 64)];
            RustNative.Check("normalize_sites", RustNative.zh_net_normalize_sites(l, (nuint)l.Length, buf, (nuint)buf.Length, out nuint w));
            var dto = System.Text.Json.JsonSerializer.Deserialize<SitesDto>(new ReadOnlySpan<byte>(buf, 0, checked((int)w)));
            return dto == null ? null : (dto.ok, dto.bad);
        }
        catch (Exception ex) { RustCore.ReportMismatch("net-error", ex.Message); return null; }
    }
}

/// <summary>Fase 10 · Logica de sincronizacion con Supabase en Rust (las peticiones HTTP siguen en C#).</summary>
internal static class RustSync
{
    internal sealed record SessionDto(string access, string refresh, long expires_at, string user_id, string email);
    internal sealed record FavDto(string u, string t, long? k, string? saved_at);
    internal sealed record FavMergeDto(List<FavDto> list, bool changed, int count, List<string> deleted);

    /// <summary>Llama con bufer creciente; devuelve (estado, texto UTF-8). Borra el bufer (puede contener tokens).</summary>
    private static (int St, string Text) Call(Func<byte[], (int St, nuint W)> f, int initial)
    {
        byte[] buf = new byte[initial];
        try
        {
            var (st, w) = f(buf);
            if (st == (int)RustStatus.BufferTooSmall)
            {
                CryptographicOperations.ZeroMemory(buf);
                buf = new byte[checked((int)w)];
                (st, w) = f(buf);
            }
            int n = (int)Math.Min(w, (nuint)buf.Length);
            return (st, Encoding.UTF8.GetString(buf, 0, n));
        }
        finally { CryptographicOperations.ZeroMemory(buf); }
    }

    /// <summary>null = Rust no disponible. Lanza ArgumentException con el mensaje de error si no es valida.</summary>
    public static (string Url, string Key)? ValidateProject(string url, string key)
    {
        if (!RustCore.Active) return null;
        byte[] u = Encoding.UTF8.GetBytes(url ?? ""), k = Encoding.UTF8.GetBytes(key ?? "");
        (int st, string text) r;
        try { r = Call(b => (RustNative.zh_sync_validate_project(u, (nuint)u.Length, k, (nuint)k.Length, b, (nuint)b.Length, out nuint w), w), 4096); }
        catch (Exception ex) { RustCore.ReportMismatch("sync-error", ex.Message); return null; }
        if (r.st == (int)RustStatus.InvalidArgument && r.text.Length > 0) throw new ArgumentException(r.text);
        if (r.st != 0) return null;
        var pair = System.Text.Json.JsonSerializer.Deserialize<string[]>(r.text);
        return pair is { Length: 2 } ? (pair[0], pair[1]) : null;
    }

    /// <summary>Result null = Rust no disponible; Valid=false = sesion rechazada.</summary>
    public static (bool Valid, SessionDto? Session)? ParseSession(string json, string prevRefresh, string prevUser, string prevEmail)
    {
        if (!RustCore.Active) return null;
        byte[] j = Encoding.UTF8.GetBytes(json ?? "");
        byte[] prev = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[] { prevRefresh ?? "", prevUser ?? "", prevEmail ?? "" });
        try
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var r = Call(b => (RustNative.zh_sync_parse_session(j, (nuint)j.Length, now, prev, (nuint)prev.Length, b, (nuint)b.Length, out nuint w), w), 16 * 1024);
            if (r.St == (int)RustStatus.NotFound) return (false, null);
            RustNative.Check("sync_session", r.St);
            return (true, System.Text.Json.JsonSerializer.Deserialize<SessionDto>(r.Text));
        }
        catch (Exception ex) { RustCore.ReportMismatch("sync-error", ex.Message); return null; }
        finally { CryptographicOperations.ZeroMemory(j); CryptographicOperations.ZeroMemory(prev); }
    }

    public static string? ExtractError(string body, string fallback)
    {
        if (!RustCore.Available) return null;
        try
        {
            byte[] b = Encoding.UTF8.GetBytes(body ?? ""), f = Encoding.UTF8.GetBytes(fallback ?? "");
            var r = Call(o => (RustNative.zh_sync_extract_error(b, (nuint)b.Length, f, (nuint)f.Length, o, (nuint)o.Length, out nuint w), w), 2048);
            RustNative.Check("sync_error", r.St);
            return r.Text;
        }
        catch (Exception ex) { RustCore.ReportMismatch("sync-error", ex.Message); return null; }
    }

    public static FavMergeDto? MergeFavorites(IEnumerable<Item> local, string rowsJson)
    {
        if (!RustCore.Active) return null;
        try
        {
            byte[] l = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(local.Select(x => new { u = x.Url ?? "", t = x.Title ?? "", k = x.Time.Ticks }));
            byte[] rows = Encoding.UTF8.GetBytes(rowsJson ?? "[]");
            var r = Call(o => (RustNative.zh_sync_merge_favorites(l, (nuint)l.Length, rows, (nuint)rows.Length, o, (nuint)o.Length, out nuint w), w),
                Math.Max(64 * 1024, l.Length + rows.Length + 1024));
            RustNative.Check("sync_favorites", r.St);
            return System.Text.Json.JsonSerializer.Deserialize<FavMergeDto>(r.Text);
        }
        catch (Exception ex) { RustCore.ReportMismatch("sync-error", ex.Message); return null; }
    }
}
