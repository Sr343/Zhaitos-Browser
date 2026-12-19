// Zhaid Browser - Escudo: anuncios, rastreadores, telemetría, parámetros de seguimiento, descargas y esquemas
using System.Net;

namespace ZhaidBrowser;

public static class Shield
{
    public static readonly string[] Domains =
    {
        "doubleclick.net", "googlesyndication.com", "googleadservices.com", "googletagservices.com",
        "adservice.google.com", "amazon-adsystem.com", "adnxs.com", "criteo.com", "criteo.net",
        "taboola.com", "outbrain.com", "pubmatic.com", "rubiconproject.com", "openx.net",
        "casalemedia.com", "adsrvr.org", "moatads.com", "doubleverify.com", "adsafeprotected.com",
        "media.net", "smartadserver.com", "teads.tv", "3lift.com", "sharethrough.com", "adform.net",
        "yieldmo.com", "zedo.com",
        "google-analytics.com", "googletagmanager.com", "scorecardresearch.com", "quantserve.com",
        "hotjar.com", "hotjar.io", "mouseflow.com", "fullstory.com", "clarity.ms", "chartbeat.com",
        "nr-data.net", "cdn.segment.com", "api.segment.io", "mixpanel.com", "api.amplitude.com",
        "mc.yandex.ru", "top-fwz1.mail.ru",
        "connect.facebook.net", "pixel.facebook.com", "ads-twitter.com", "analytics.twitter.com",
        "px.ads.linkedin.com", "snap.licdn.com", "analytics.tiktok.com", "ads.tiktok.com", "bat.bing.com",
        "bluekai.com", "krxd.net", "demdex.net", "omtrdc.net", "everesttech.net", "agkn.com",
        "crwdcntrl.net", "exelator.com", "tapad.com", "rlcdn.com",
        // Más publicidad
        "adcolony.com", "applovin.com", "unityads.unity3d.com", "advertising.com", "ads.yahoo.com",
        "adtechus.com", "serving-sys.com", "sizmek.com", "revcontent.com", "mgid.com", "propellerads.com",
        "popads.net", "popcash.net", "adsterra.com", "exoclick.com", "juicyads.com", "trafficjunky.net",
        "bidswitch.net", "contextweb.com", "lijit.com", "sovrn.com", "indexww.com", "gumgum.com",
        "spotxchange.com", "spotx.tv", "springserve.com", "33across.com", "undertone.com", "zemanta.com",
        "yieldlab.net", "adition.com", "360yield.com",
        // Telemetría y analítica
        "app-measurement.com", "firebaselogging-pa.googleapis.com", "stats.g.doubleclick.net",
        "browser.events.data.msn.com", "vortex.data.microsoft.com", "mobile.events.data.microsoft.com",
        "watson.telemetry.microsoft.com", "browser-intake-datadoghq.com", "ingest.sentry.io",
        "sessions.bugsnag.com", "lr-ingest.io", "heapanalytics.com", "kissmetrics.com", "crazyegg.com",
        "inspectlet.com", "luckyorange.com", "smartlook.com", "quantummetric.com", "contentsquare.net",
        "statcounter.com", "histats.com", "woopra.com", "app.adjust.com", "appsflyer.com", "kochava.com",
        "sc-static.net", "tr.snapchat.com", "ct.pinterest.com", "events.redditmedia.com",
        "alb.reddit.com", "static.ads-twitter.com", "ads.linkedin.com", "insight.adsrvr.org",
        "2mdn.net", "s0.2mdn.net", "adservice.google.es", "adservice.google.com.ve", "pagead2.googleadservices.com",
        // Redes de ventanas emergentes (pop-under) y redirecciones publicitarias
        "popunder.net", "onclickads.net", "onclkds.com", "clickadu.com", "hilltopads.net", "hilltopads.com",
        "a-ads.com", "adsco.re", "adcash.com", "admaven.com", "ad-maven.com", "monetag.com", "galaksion.com",
        "richads.com", "clickaine.com", "popmyads.com", "pushground.com", "evadav.com", "adxpansion.com",
        "trafficstars.com", "tsyndicate.com", "bidvertiser.com", "zeropark.com", "plugrush.com",
        "highperformanceformat.com", "highcpmgate.com", "profitablegatecpm.com", "effectiveratecpm.com",
        "displayvertising.com", "dolohen.com", "bestfy.com", "bestfy.tv"
    };

    // ───────────── Lista ampliada descargable (formato hosts) ─────────────
    public const string ListSource = "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts";
    private static HashSet<string> _extra = new(StringComparer.OrdinalIgnoreCase);

    public static string ListFile => Path.Combine(Paths.Data, "blocklist.txt");
    public static int BuiltInCount => Domains.Length;
    public static int ExtraCount => _extra.Count;
    public static DateTime? ListDate => File.Exists(ListFile) ? File.GetLastWriteTime(ListFile) : null;

    public static void LoadCached()
    {
        try
        {
            if (!File.Exists(ListFile)) return;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in File.ReadLines(ListFile))
            {
                string d = line.Trim();
                if (d.Length > 0 && d[0] != '#') set.Add(d);
            }
            _extra = set;
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    /// <summary>Descarga la lista (una vez por semana o al forzarlo). Es la única conexión propia del navegador.</summary>
    public static async Task<bool> UpdateAsync(bool force)
    {
        if (!force && ListDate is DateTime last && DateTime.Now - last < TimeSpan.FromDays(7)) return false;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ZhaidBrowser");
        string text = await http.GetStringAsync(ListSource).ConfigureAwait(false);

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = new StringReader(text))
        {
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line[..hash];
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || (parts[0] != "0.0.0.0" && parts[0] != "127.0.0.1")) continue;
                for (int i = 1; i < parts.Length; i++)
                {
                    string d = parts[i].Trim().TrimEnd('.').ToLowerInvariant();
                    if (!d.Contains('.') || d.EndsWith(".localdomain") || IPAddress.TryParse(d, out _)) continue;
                    set.Add(d);
                }
            }
        }

        if (set.Count < 1000) throw new InvalidDataException("La lista descargada está incompleta.");

        Directory.CreateDirectory(Paths.Data);
        string tmp = ListFile + ".tmp";
        await File.WriteAllLinesAsync(tmp, set).ConfigureAwait(false);
        File.Move(tmp, ListFile, overwrite: true);
        _extra = set;
        return true;
    }

    /// <summary>Hosts locales o direcciones IP: no se fuerzan a HTTPS.</summary>
    public static bool IsLocal(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || !host.Contains('.') ||
        host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(host.Trim('[', ']'), out _);


    private static readonly HashSet<string> DomainSet = new(Domains, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> TrackingParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "dclid", "gbraid", "wbraid", "msclkid", "mc_eid", "mc_cid", "igshid",
        "yclid", "twclid", "ttclid", "_hsenc", "_hsmi", "mkt_tok", "oly_anon_id", "oly_enc_id",
        "vero_id", "srsltid", "_ga", "_gl"
    };

    private static readonly HashSet<string> RiskyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".appx", ".bat", ".cmd", ".ps1", ".psm1", ".scr", ".js", ".jse",
        ".vbs", ".vbe", ".wsf", ".jar", ".hta", ".lnk", ".com", ".pif", ".reg", ".dll", ".cpl",
        ".iso", ".img", ".vhd", ".vhdx"
    };

    public static bool IsTracker(string host)
    {
        string h = host.TrimEnd('.');
        var extra = _extra;
        while (true)
        {
            if (DomainSet.Contains(h) || extra.Contains(h)) return true;
            int dot = h.IndexOf('.');
            if (dot < 0) return false;
            h = h[(dot + 1)..];
        }
    }

    public static bool SameSite(string a, string b) =>
        string.Equals(BaseDomain(a), BaseDomain(b), StringComparison.OrdinalIgnoreCase);

    private static string BaseDomain(string host)
    {
        var parts = host.TrimEnd('.').Split('.');
        return parts.Length >= 2 ? parts[^2] + "." + parts[^1] : host;
    }

    public static bool TryStripTracking(string url, out string cleaned)
    {
        cleaned = url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Query)) return false;

        var parts = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        var keep = parts.Where(p =>
        {
            string key = Uri.UnescapeDataString(p.Split('=')[0]);
            return !(key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) || TrackingParams.Contains(key));
        }).ToArray();

        if (keep.Length == parts.Length) return false;

        var builder = new UriBuilder(uri) { Query = string.Join("&", keep) };
        cleaned = builder.Uri.AbsoluteUri;
        return !string.Equals(cleaned, url, StringComparison.Ordinal);
    }

    /// <summary>Fase 5: en modo "on" usa Rust, que ademas detecta doble extension, caracteres bidi,
    /// puntos finales y flujos NTFS ocultos. En "shadow" compara la regla antigua.</summary>
    public static bool IsRiskyFile(string path)
    {
        bool managed = RiskyExtensions.Contains(Path.GetExtension(path ?? ""));
        var r = RustFiles.NameRisk(path);
        if (r is null) return managed;
        if (r.Value.Legacy != managed) RustCore.ReportMismatch("download-name", $"csharp={managed} rust={r.Value.Legacy}");
        return RustCore.Active ? r.Value.Flags != RustFiles.Risk.None : managed;
    }

    /// <summary>Motivo adicional (solo Rust) para mostrar al usuario; vacio si no hay trucos en el nombre.</summary>
    public static string RiskDetail(string path) =>
        RustCore.Active && RustFiles.NameRisk(path) is { } r ? RustFiles.Describe(r.Flags) : "";

    public static bool AllowedScheme(string url)
    {
        if (string.IsNullOrEmpty(url)) return false;
        if (url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return true;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) &&
               (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp || IsSafeLocalHtml(u));
    }

    private static bool IsSafeLocalHtml(Uri u)
    {
        if (!u.IsFile) return false;
        try
        {
            string path = Path.GetFullPath(u.LocalPath);
            string ext = Path.GetExtension(path);
            return File.Exists(path) && (ext.Equals(".html", StringComparison.OrdinalIgnoreCase) || ext.Equals(".htm", StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }
}
