// Zhaid Browser - Red: DNS cifrado con respaldo automático, ECH y túnel selectivo (SOCKS5 o SSH propio)
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ZhaidBrowser.Security.Vault;

namespace ZhaidBrowser;

internal sealed record DohProvider(string Id, string Name, string Template);

internal static class Net
{
    /// <summary>Orden de preferencia. Si uno está bloqueado se usa el siguiente que responda.</summary>
    public static readonly DohProvider[] Providers =
    {
        new("quad9", "Quad9", "https://dns.quad9.net/dns-query"),
        new("mullvad", "Mullvad", "https://dns.mullvad.net/dns-query"),
        new("adguard", "AdGuard (sin filtros)", "https://unfiltered.adguard-dns.com/dns-query"),
        new("controld", "Control D", "https://freedns.controld.com/p0"),
        new("cloudflare", "Cloudflare", "https://cloudflare-dns.com/dns-query"),
        new("google", "Google", "https://dns.google/dns-query")
    };

    public static readonly string[] DefaultTunnelSites =
    {
        "chatgpt.com", "openai.com", "oaistatic.com", "oaiusercontent.com",
        "claude.ai", "anthropic.com", "x.com", "twitter.com", "twimg.com"
    };

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(4)
    });

    private static HashSet<string> _tunnelSites = new(StringComparer.OrdinalIgnoreCase);

    public static string EngineArgs { get; private set; } = BrowserForm.BaseEngineArgs;
    public static DohProvider? ActiveDns { get; private set; }
    public static string DnsStatus { get; private set; } = "sin comprobar";
    public static bool TunnelActive { get; private set; }
    public static string? ActiveEndpoint { get; private set; }
    public static string StartupFingerprint { get; private set; } = "";

    // ───────────── Arranque: elegir DNS y construir los argumentos del motor ─────────────

    public static void Initialize()
    {
        var s = Shared.Settings;
        try
        {
            ActiveDns = Task.Run(() => SelectDnsAsync()).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            ActiveDns = null;
            DnsStatus = "error al comprobar (se usa el DNS del sistema)";
        }

        var sb = new StringBuilder(BrowserForm.BaseEngineArgs);
        var features = new List<string> { "EncryptedClientHello" };
        if (ActiveDns != null)
        {
            // Modo automático: usa DoH y, solo si el servidor deja de responder, vuelve al DNS del sistema.
            features.Add("DnsOverHttps<DoHTrial");
            sb.Append(" --force-fieldtrials=DoHTrial/Group1");
            sb.Append(" --force-fieldtrial-params=DoHTrial.Group1:Fallback/true/Templates/" +
                      Uri.EscapeDataString(ActiveDns.Template));
        }
        sb.Append(" --enable-features=").Append(string.Join(",", features));

        // V129: el túnel selectivo heredado queda retirado del motor. VPN pasa a extensiones (Proton/Zhaitos Add-ons).
        TunnelActive = false;
        ActiveEndpoint = null;
        _tunnelSites.Clear();

        EngineArgs = sb.ToString();
        StartupFingerprint = Fingerprint(s);
    }

    /// <summary>Lo que exige reiniciar el motor si cambia.</summary>
    public static string Fingerprint(AppSettings s) =>
        $"{s.DnsMode}|{s.TunnelMode}|{ProxyEndpoint(s)}|{string.Join(",", NormalizeSites(s.TunnelSites, out _).OrderBy(x => x))}";

    public static string SshFingerprint(AppSettings s) =>
        $"{s.TunnelMode}|{s.TunnelHost}|{s.TunnelSshPort}|{s.TunnelUser}|{s.TunnelLocalPort}";

    public static string? ProxyEndpoint(AppSettings s) => s.TunnelMode switch
    {
        "socks" when ValidHost(s.TunnelHost) && s.TunnelPort is > 0 and <= 65535 => $"{s.TunnelHost}:{s.TunnelPort}",
        "ssh" when ValidHost(s.TunnelHost) && ValidUser(s.TunnelUser) && s.TunnelLocalPort is >= 1024 and <= 65535
            => $"127.0.0.1:{s.TunnelLocalPort}",
        _ => null
    };

    public static bool IsTunneled(string? host)
    {
        if (!TunnelActive || string.IsNullOrEmpty(host)) return false;
        string h = host.TrimEnd('.').ToLowerInvariant();
        while (true)
        {
            if (_tunnelSites.Contains(h)) return true;
            int dot = h.IndexOf('.');
            if (dot < 0) return false;
            h = h[(dot + 1)..];
        }
    }

    private static string BuildPac(IEnumerable<string> sites, string endpoint) =>
        "function FindProxyForURL(url, host) {\n" +
        "  host = host.toLowerCase();\n" +
        "  var list = " + JsonSerializer.Serialize(sites) + ";\n" +
        "  for (var i = 0; i < list.length; i++) {\n" +
        "    if (host === list[i] || dnsDomainIs(host, '.' + list[i])) return 'SOCKS5 " + endpoint + "';\n" +
        "  }\n" +
        "  return 'DIRECT';\n" +
        "}\n";

    // ───────────── Validación ─────────────

    public static bool ValidHost(string? h) => Pick("valid-host", ValidHostManaged(h), RustNet.Validate(0, h));
    public static bool ValidUser(string? u) => Pick("valid-user", ValidUserManaged(u), RustNet.Validate(1, u));

    /// <summary>Fase 9: shadow compara, on usa el resultado de Rust.</summary>
    private static bool Pick(string area, bool managed, bool? rust)
    {
        if (rust is not bool r) return managed;
        if (r != managed) RustCore.ReportMismatch(area, $"csharp={managed} rust={r}");
        return RustCore.Active ? r : managed;
    }

    private static bool ValidHostManaged(string? h) =>
        !string.IsNullOrWhiteSpace(h) && h.Length <= 253 &&
        Regex.IsMatch(h, "^[A-Za-z0-9](?:[A-Za-z0-9.-]*[A-Za-z0-9])?$");

    private static bool ValidUserManaged(string? u) =>
        !string.IsNullOrWhiteSpace(u) && Regex.IsMatch(u, "^[A-Za-z_][A-Za-z0-9._-]{0,31}$");

    public static List<string> NormalizeSites(IEnumerable<string>? lines, out List<string> bad)
    {
        var list = lines?.ToList();
        var managed = NormalizeSitesManaged(list, out bad);
        if (list == null || RustNet.NormalizeSites(list) is not { } r) return managed;
        if (!r.Ok.SequenceEqual(managed) || !r.Bad.SequenceEqual(bad))
            RustCore.ReportMismatch("tunnel-sites", $"csharp={managed.Count}/{bad.Count} rust={r.Ok.Count}/{r.Bad.Count}");
        if (!RustCore.Active) return managed;
        bad = r.Bad;
        return r.Ok;
    }

    private static List<string> NormalizeSitesManaged(IEnumerable<string>? lines, out List<string> bad)
    {
        bad = new List<string>();
        var result = new List<string>();
        if (lines == null) return result;

        foreach (var raw in lines)
        {
            string t = (raw ?? "").Trim().ToLowerInvariant();
            if (t.Length == 0 || t.StartsWith('#')) continue;
            int scheme = t.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) t = t[(scheme + 3)..];
            int cut = t.IndexOfAny(new[] { '/', '?', '#', ':' });
            if (cut >= 0) t = t[..cut];
            t = t.TrimStart('*').TrimStart('.').TrimEnd('.');

            if (Regex.IsMatch(t, "^[a-z0-9-]+(\\.[a-z0-9-]+)+$"))
            {
                if (!result.Contains(t)) result.Add(t);
            }
            else
            {
                bad.Add(raw!.Trim());
            }
        }
        return result;
    }

    // ───────────── DNS cifrado (DoH) ─────────────

    private static readonly string Query = BuildQuery("example.com");

    private static string BuildQuery(string name)
    {
        var b = new List<byte> { 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in name.Split('.'))
        {
            b.Add((byte)label.Length);
            b.AddRange(Encoding.ASCII.GetBytes(label));
        }
        b.AddRange(new byte[] { 0, 0, 1, 0, 1 });
        return Convert.ToBase64String(b.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Devuelve los milisegundos de respuesta, o -1 si está bloqueado o no responde.</summary>
    public static async Task<int> ProbeAsync(DohProvider p, int timeoutMs)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        var sw = Stopwatch.StartNew();
        try
        {
            string url = p.Template + (p.Template.Contains('?') ? "&" : "?") + "dns=" + Query;
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Accept.ParseAdd("application/dns-message");
            using var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return -1;
            byte[] body = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
            bool valid = body.Length >= 12 && (body[2] & 0x80) != 0 && (body[3] & 0x0F) == 0 && (body[6] | body[7]) != 0;
            return valid ? (int)sw.ElapsedMilliseconds : -1;
        }
        catch
        {
            return -1;
        }
    }

    public static async Task<List<(DohProvider Provider, int Ms)>> ProbeAllAsync(int timeoutMs)
    {
        var tasks = Providers.Select(async p => (p, await ProbeAsync(p, timeoutMs).ConfigureAwait(false))).ToList();
        return (await Task.WhenAll(tasks).ConfigureAwait(false)).ToList();
    }

    // ───────────── Resolución de nombres con el DNS cifrado activo (la usa la Biblioteca) ─────────────

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (IPAddress[] Ips, DateTime Expires)> DnsCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct = default)
    {
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal)) return new[] { literal };

        var provider = ActiveDns;
        if (provider == null || Shield.IsLocal(host))
            return await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);

        if (DnsCache.TryGetValue(host, out var hit) && hit.Expires > DateTime.UtcNow) return hit.Ips;

        try
        {
            var ips = await DohLookupAsync(provider, host, 1, ct).ConfigureAwait(false);
            if (ips.Count == 0) ips = await DohLookupAsync(provider, host, 28, ct).ConfigureAwait(false);
            if (ips.Count > 0)
            {
                var arr = ips.ToArray();
                DnsCache[host] = (arr, DateTime.UtcNow.AddMinutes(5));
                return arr;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Si el servidor DoH falla, se usa el DNS del sistema para no dejar la Biblioteca sin conexión.
        }

        return await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
    }

    private static async Task<List<IPAddress>> DohLookupAsync(DohProvider p, string host, int qtype, CancellationToken ct)
    {
        var q = new List<byte> { 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in host.TrimEnd('.').Split('.'))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            if (bytes.Length == 0 || bytes.Length > 63) throw new ArgumentException("Nombre de host no válido.");
            q.Add((byte)bytes.Length);
            q.AddRange(bytes);
        }
        q.AddRange(new byte[] { 0, 0, (byte)qtype, 0, 1 });

        string dns = Convert.ToBase64String(q.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        // Fase 9: en modo "on" la consulta la construye Rust (punycode para dominios con acentos).
        if (RustCore.Active && RustNet.DohQuery(host, qtype) is { } rq) dns = rq;
        string url = p.Template + (p.Template.Contains('?') ? "&" : "?") + "dns=" + dns;

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.ParseAdd("application/dns-message");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        byte[] b = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);

        // Fase 9: la respuesta llega de la red; Rust la valida estrictamente (ID, QR, RCODE, pregunta, limites).
        var fromRust = RustNet.ParseDoh(b, host, qtype);
        if (fromRust != null && RustCore.Active) return fromRust;

        var result = new List<IPAddress>();
        if (b.Length < 12 || (b[3] & 0x0F) != 0) { CompareDoh(fromRust, result); return result; }

        int qd = (b[4] << 8) | b[5];
        int an = (b[6] << 8) | b[7];
        int pos = 12;
        for (int i = 0; i < qd; i++)
        {
            pos = SkipName(b, pos);
            pos += 4;
        }
        for (int i = 0; i < an && pos < b.Length; i++)
        {
            pos = SkipName(b, pos);
            if (pos + 10 > b.Length) break;
            int type = (b[pos] << 8) | b[pos + 1];
            int rdlen = (b[pos + 8] << 8) | b[pos + 9];
            pos += 10;
            if (pos + rdlen > b.Length) break;
            if (type == 1 && rdlen == 4) result.Add(new IPAddress(new ReadOnlySpan<byte>(b, pos, 4)));
            else if (type == 28 && rdlen == 16) result.Add(new IPAddress(new ReadOnlySpan<byte>(b, pos, 16)));
            pos += rdlen;
        }
        CompareDoh(fromRust, result);
        return result;
    }

    private static void CompareDoh(List<IPAddress>? rust, List<IPAddress> managed)
    {
        if (rust != null && !rust.SequenceEqual(managed))
            RustCore.ReportMismatch("doh", $"csharp={managed.Count} rust={rust.Count}");
    }

    private static int SkipName(byte[] b, int pos)
    {
        while (pos < b.Length)
        {
            int len = b[pos];
            if (len == 0) return pos + 1;
            if ((len & 0xC0) == 0xC0) return pos + 2;
            pos += len + 1;
        }
        return pos;
    }

    private static async Task<DohProvider?> SelectDnsAsync()
    {
        var s = Shared.Settings;
        if (s.DnsMode == "off")
        {
            DnsStatus = "desactivado (DNS del sistema)";
            return null;
        }

        var fixedProvider = Providers.FirstOrDefault(p => p.Id == s.DnsMode);
        if (fixedProvider != null)
        {
            int ms = await ProbeAsync(fixedProvider, 3000).ConfigureAwait(false);
            DnsStatus = ms >= 0
                ? $"{fixedProvider.Name} ({ms} ms)"
                : $"{fixedProvider.Name} (no respondió al comprobarlo)";
            return fixedProvider;
        }

        // Automático: el primero que responda gana; Google solo si no queda otro.
        var tasks = Providers.Select(p => (p, t: ProbeAsync(p, 2500))).ToList();
        var pending = tasks.Select(x => x.t).ToList();
        (DohProvider P, int Ms)? google = null;
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(done);
            var item = tasks.First(x => x.t == done);
            int ms = await done.ConfigureAwait(false);
            if (ms < 0) continue;
            if (item.p.Id == "google")
            {
                google = (item.p, ms);
                continue;
            }
            DnsStatus = $"{item.p.Name} (automático, {ms} ms)";
            return item.p;
        }

        if (google is { } g)
        {
            DnsStatus = $"{g.P.Name} (automático, {g.Ms} ms; los demás no respondieron)";
            return g.P;
        }

        DnsStatus = "ningún servidor respondió (se usa el DNS del sistema)";
        return null;
    }
}

// ═════════════════════════ Túnel: SOCKS5 externo o SSH a un servidor propio ═════════════════════════

internal static class Tunnel
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimit
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong A, B, C, D, E, F;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimit
    {
        public BasicLimit Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimit info, int length);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    private static readonly object Gate = new();
    private static IntPtr _job;
    private static Process? _ssh;
    private static System.Threading.Timer? _health;
    private static int _restarts;
    private static volatile bool _stopping;
    private static string _lastError = "";

    public static bool IsUp { get; private set; }
    public static string Status { get; private set; } = "desactivado";

    public static string KeyDir => Path.Combine(Paths.Data, "Tunnel");
    public static string KeyFile => Path.Combine(KeyDir, "id_ed25519");

    private static string Tool(string exe)
    {
        string path = Path.Combine(Environment.SystemDirectory, "OpenSSH", exe);
        return File.Exists(path) ? path : exe;
    }

    public static void Start()
    {
        _stopping = false;
        _health ??= new System.Threading.Timer(_ => CheckHealth(), null, 1000, 15000);
        if (!Net.TunnelActive)
        {
            Status = "desactivado";
            return;
        }
        if (Shared.Settings.TunnelMode == "ssh") StartSsh();
    }

    public static void Stop()
    {
        _stopping = true;
        lock (Gate)
        {
            try
            {
                if (_ssh is { HasExited: false }) _ssh.Kill(true);
            }
            catch
            {
            }
            _ssh?.Dispose();
            _ssh = null;
        }
        IsUp = false;
    }

    public static void Restart()
    {
        Stop();
        _restarts = 0;
        Start();
    }

    private static void StartSsh()
    {
        var s = Shared.Settings;
        lock (Gate)
        {
            if (_stopping || _ssh is { HasExited: false }) return;
            if (!Net.ValidHost(s.TunnelHost) || !Net.ValidUser(s.TunnelUser))
            {
                Status = "SSH sin configurar (RED)";
                return;
            }
            if (!File.Exists(KeyFile))
            {
                Status = "SSH: falta la clave (RED → Clave SSH)";
                return;
            }

            var psi = new ProcessStartInfo(Tool("ssh.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true
            };
            foreach (var a in new[]
                     {
                         "-N", "-D", $"127.0.0.1:{s.TunnelLocalPort}", "-p", s.TunnelSshPort.ToString(), "-i", KeyFile,
                         "-o", "ExitOnForwardFailure=yes", "-o", "ServerAliveInterval=20", "-o", "ServerAliveCountMax=3",
                         "-o", "BatchMode=yes", "-o", "ConnectTimeout=10", "-o", "IdentitiesOnly=yes",
                         "-o", "StrictHostKeyChecking=accept-new",
                         "-o", $"UserKnownHostsFile=\"{Path.Combine(KeyDir, "known_hosts")}\"",
                         $"{s.TunnelUser}@{s.TunnelHost}"
                     })
                psi.ArgumentList.Add(a);

            try
            {
                var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
                p.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                        _lastError = e.Data.Length > 120 ? e.Data[..120] : e.Data;
                };
                p.OutputDataReceived += (_, _) => { };
                p.Exited += (_, _) => OnExited();
                p.Start();
                p.BeginErrorReadLine();
                p.BeginOutputReadLine();
                AttachToJob(p);
                _ssh = p;
                Status = "SSH · conectando...";
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Status = "SSH: no se encontró ssh.exe (instala «Cliente OpenSSH» en Características opcionales)";
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                Status = "SSH: no se pudo iniciar";
            }
        }
    }

    private static void OnExited()
    {
        IsUp = false;
        if (_stopping) return;
        int delay = Math.Min(60, 5 * (1 << Math.Min(_restarts, 4)));
        _restarts++;
        Status = $"SSH · desconectado ({_lastError}) · reintento en {delay} s";
        Task.Delay(TimeSpan.FromSeconds(delay)).ContinueWith(_ =>
        {
            if (_stopping) return;
            lock (Gate)
            {
                _ssh?.Dispose();
                _ssh = null;
            }
            StartSsh();
        });
    }

    /// <summary>Si el navegador se cierra o falla, Windows termina también el proceso ssh.</summary>
    private static void AttachToJob(Process p)
    {
        try
        {
            if (_job == IntPtr.Zero)
            {
                _job = CreateJobObject(IntPtr.Zero, null);
                var info = new ExtendedLimit { Basic = new BasicLimit { LimitFlags = 0x2000 } };
                SetInformationJobObject(_job, 9, ref info, Marshal.SizeOf<ExtendedLimit>());
            }
            AssignProcessToJobObject(_job, p.Handle);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    private static void CheckHealth()
    {
        string? endpoint = Net.ActiveEndpoint;
        if (!Net.TunnelActive || endpoint == null)
        {
            IsUp = false;
            return;
        }

        int colon = endpoint.LastIndexOf(':');
        string host = endpoint[..colon];
        int port = int.Parse(endpoint[(colon + 1)..]);
        bool up;
        try
        {
            using var c = new TcpClient();
            up = c.ConnectAsync(host, port).Wait(2500) && c.Connected;
        }
        catch
        {
            up = false;
        }
        IsUp = up;

        if (Shared.Settings.TunnelMode == "socks")
        {
            Status = up ? $"SOCKS5 {endpoint} · conectado" : $"SOCKS5 {endpoint} · sin respuesta";
        }
        else if (up)
        {
            _restarts = 0;
            Status = "SSH · conectado";
        }
        else if (_ssh is { HasExited: false })
        {
            Status = "SSH · conectando...";
        }
    }

    // ───────────── Pruebas, claves y servidor ─────────────

    /// <summary>Conecta a través del túnel y devuelve la IP y el país de salida.</summary>
    public static async Task<string> TestAsync(string endpoint)
    {
        var handler = new SocketsHttpHandler
        {
            Proxy = new WebProxy("socks5://" + endpoint), UseProxy = true, ConnectTimeout = TimeSpan.FromSeconds(10)
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        var sw = Stopwatch.StartNew();
        string text = await http.GetStringAsync("https://www.cloudflare.com/cdn-cgi/trace");
        long ms = sw.ElapsedMilliseconds;
        string Field(string key) =>
            text.Split('\n').FirstOrDefault(l => l.StartsWith(key + "="))?[(key.Length + 1)..].Trim() ?? "?";
        return $"El túnel funciona.\n\nIP de salida:  {Field("ip")}\nPaís:          {Field("loc")}\nTiempo:        {ms} ms";
    }

    public static async Task<string> GenerateKeyAsync()
    {
        Directory.CreateDirectory(KeyDir);
        VaultAcl.TryHarden(KeyDir);

        if (!File.Exists(KeyFile))
        {
            var psi = new ProcessStartInfo(Tool("ssh-keygen.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
            };
            foreach (var a in new[] { "-t", "ed25519", "-N", "", "-C", "zhaid-browser", "-q", "-f", KeyFile })
                psi.ArgumentList.Add(a);

            Process p;
            try
            {
                p = Process.Start(psi)!;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                throw new InvalidOperationException(
                    "No se encontró ssh-keygen. Instala «Cliente OpenSSH» en Configuración > Sistema > Características opcionales.");
            }
            using (p)
            {
                string err = await p.StandardError.ReadToEndAsync();
                await p.WaitForExitAsync();
                if (p.ExitCode != 0 || !File.Exists(KeyFile))
                    throw new InvalidOperationException("No se pudo generar la clave SSH: " + err.Trim());
            }
        }

        return (await File.ReadAllTextAsync(KeyFile + ".pub")).Trim();
    }

    /// <summary>Script para un VPS Ubuntu/Debian: usuario que solo puede hacer túnel, con la clave pública incluida.</summary>
    public static string ServerScript(string publicKey) => (@"#!/usr/bin/env bash
# Zhaid Browser - servidor de túnel SSH (Ubuntu 20.04+ / Debian 11+)
# Uso en el VPS, como root:   bash zhaid-servidor.sh
set -euo pipefail
U=zhaid
KEY='" + publicKey + @"'

if ! id -u ""$U"" >/dev/null 2>&1; then
  useradd -m -s /usr/sbin/nologin ""$U""
fi
install -d -m 700 -o ""$U"" -g ""$U"" ""/home/$U/.ssh""
printf 'restrict,port-forwarding %s\n' ""$KEY"" > ""/home/$U/.ssh/authorized_keys""
chown ""$U:$U"" ""/home/$U/.ssh/authorized_keys""
chmod 600 ""/home/$U/.ssh/authorized_keys""

if ! grep -q '# zhaid-browser' /etc/ssh/sshd_config; then
cat >> /etc/ssh/sshd_config <<'EOF'

# zhaid-browser: este usuario solo puede crear el tunel
Match User zhaid
    AllowTcpForwarding yes
    PasswordAuthentication no
    PermitTTY no
    X11Forwarding no
    AllowAgentForwarding no
EOF
fi

# Mas velocidad: control de congestion BBR
cat > /etc/sysctl.d/90-zhaid.conf <<'EOF'
net.core.default_qdisc=fq
net.ipv4.tcp_congestion_control=bbr
EOF
sysctl --system >/dev/null 2>&1 || true

sshd -t
systemctl reload ssh 2>/dev/null || systemctl reload sshd
IP=$(curl -s --max-time 5 https://api.ipify.org || hostname -I | awk '{print $1}')
echo
echo ""Listo. En Zhaid Browser > RED pon:  Servidor = $IP   Usuario = $U   Puerto = 22""
").Replace("\r\n", "\n");
}

// ═════════════════════════ Ventana RED ═════════════════════════

internal static class NetworkDialog
{
    public static void Show(BrowserForm owner)
    {
        var settings = Shared.Settings;
        using var f = Ui.DarkForm("Red · DNS y Proton VPN", Ui.S(700), Ui.S(500));
        f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MaximizeBox = false;

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg, Padding = new Padding(Ui.S(18)) };
        var dnsCard = new Panel { Dock = DockStyle.Top, Height = Ui.S(175), BackColor = Ui.Cell, Padding = new Padding(Ui.S(14)) };
        var dnsTitle = new Label { Dock = DockStyle.Top, Height = Ui.S(28), Text = "DNS PROTEGIDO", ForeColor = Ui.Accent, Font = Ui.Type(10, FontStyle.Bold) };
        var dnsStatus = new Label { Dock = DockStyle.Top, Height = Ui.S(42), Text = "Estado: " + Net.DnsStatus, ForeColor = Ui.Fg2, Font = Ui.Mono(8.5f), AutoEllipsis = true };
        var dns = new ComboBox { Dock = DockStyle.Top, Height = Ui.S(30), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Ui.Cell, ForeColor = Ui.Fg, FlatStyle = FlatStyle.Flat, Font = Ui.Mono(9) };
        var ids = new List<string> { "auto" }; ids.AddRange(Net.Providers.Select(x => x.Id)); ids.Add("off");
        dns.Items.Add("Automático"); foreach (var x in Net.Providers) dns.Items.Add(x.Name); dns.Items.Add("DNS del sistema");
        dns.SelectedIndex = Math.Max(0, ids.FindIndex(x => x.Equals(settings.DnsMode, StringComparison.OrdinalIgnoreCase)));
        var dnsNote = new Label { Dock = DockStyle.Fill, Text = "Los cambios de DNS se aplican al reiniciar el motor WebView2.", ForeColor = Ui.Dim, Font = Ui.Type(8), TextAlign = ContentAlignment.BottomLeft };
        dnsCard.Controls.Add(dnsNote); dnsCard.Controls.Add(dns); dnsCard.Controls.Add(dnsStatus); dnsCard.Controls.Add(dnsTitle);

        var spacer = new Panel { Dock = DockStyle.Top, Height = Ui.S(12), BackColor = Ui.Bg };
        var proton = new Panel { Dock = DockStyle.Top, Height = Ui.S(170), BackColor = Ui.Cell, Padding = new Padding(Ui.S(14)) };
        var protonTitle = new Label { Dock = DockStyle.Top, Height = Ui.S(28), Text = "PROTON VPN", ForeColor = Ui.Accent, Font = Ui.Type(10, FontStyle.Bold) };
        var protonState = new Label { Dock = DockStyle.Top, Height = Ui.S(42), ForeColor = Ui.Fg2, Font = Ui.Mono(8.5f), Text = ProtonStatusText() };
        var protonInfo = new Label { Dock = DockStyle.Fill, Text = "Proton se administra como extensión de Zhaitos. La conexión nunca se activa automáticamente.", ForeColor = Ui.Dim, Font = Ui.Type(8) };
        var protonButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Ui.S(42), BackColor = Ui.Cell, FlowDirection = FlowDirection.LeftToRight };
        protonButtons.Controls.Add(Ui.DialogButton("Abrir Proton", () => new ExtensionManagerForm(true).ShowDialog(owner), primary: true));
        protonButtons.Controls.Add(Ui.DialogButton("Add-ons", () => new ExtensionManagerForm().ShowDialog(owner)));
        proton.Controls.Add(protonInfo); proton.Controls.Add(protonButtons); proton.Controls.Add(protonState); proton.Controls.Add(protonTitle);

        var buttons = Ui.ButtonRow(rightToLeft: true);
        buttons.Controls.Add(Ui.DialogButton("Guardar", () =>
        {
            string before = settings.DnsMode; settings.DnsMode = ids[dns.SelectedIndex];
            // V129: el túnel heredado deja de formar parte de la configuración visible y queda desactivado.
            settings.TunnelMode = "off"; settings.TunnelSites = new List<string>();
            Store.Save("settings.json", settings);
            if (!string.Equals(before, settings.DnsMode, StringComparison.OrdinalIgnoreCase))
            {
                int r = owner.Ask("DNS actualizado", "El cambio de DNS requiere reiniciar Zhaitos para aplicarse al motor.\n\n¿Reiniciar ahora?", "Reiniciar", "Más tarde");
                if (r == 0) { f.Close(); Program.Restart(); return; }
            }
            f.Close();
        }, primary: true));
        buttons.Controls.Add(Ui.DialogButton("Cerrar", f.Close));

        body.Controls.Add(proton); body.Controls.Add(spacer); body.Controls.Add(dnsCard);
        f.Controls.Add(body); f.Controls.Add(Ui.DialogHeader("Red · DNS + Proton VPN")); f.Controls.Add(buttons);
        f.ShowDialog(owner);
    }

    private static string ProtonStatusText()
    {
        string managed = Path.Combine(AppContext.BaseDirectory, "ManagedExtensions", "ProtonVPN", "manifest.json");
        return File.Exists(managed)
            ? "Estado: instalada · abre Proton para iniciar sesión o conectar"
            : "Estado: pendiente · distribución Chromium todavía no incluida";
    }
}
