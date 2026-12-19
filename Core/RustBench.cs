// Zhaitos Browser - Fase 12: rendimiento y fidelidad C# frente a Rust con TUS listas reales.
// Uso: cerrar el navegador y ejecutar   ZhaidBrowser.exe --rust-bench
// Necesita zhaitos_core.dll; activa el modo sombra solo para esta ejecucion. Escribe el informe en el Escritorio.
using System.Diagnostics;
using System.Text;

namespace ZhaidBrowser;

internal static class RustBench
{
    private static readonly ReqType[] Types = { ReqType.Script, ReqType.Image, ReqType.Xhr, ReqType.Subdocument, ReqType.Stylesheet };

    public static void Run()
    {
        var sb = new StringBuilder();
        void W(string s) { sb.AppendLine(s); Console.WriteLine(s); }
        string report = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "ZhaitosRustBench.txt");
        try
        {
            W($"Zhaitos · Rendimiento C# vs Rust · {DateTime.Now:yyyy-MM-dd HH:mm}");
            W($"Modo Rust: {RustCore.Mode} · disponible: {RustCore.Available}");
            if (!RustCore.Available) { W("No se encontró zhaitos_core.dll (ABI " + RustNative.ExpectedAbi + "). Nada que medir."); return; }

            var texts = AdLists.ReadCachedTexts();
            W($"Listas en caché: {texts.Count} archivo(s), {texts.Sum(t => t.Length) / 1048576.0:0.0} MB de texto");
            if (texts.Count == 0) { W("Abre el navegador una vez para que descargue las listas y vuelve a ejecutar."); return; }

            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            long gc0 = GC.GetTotalMemory(true);
            long native0 = Process.GetCurrentProcess().PrivateMemorySize64;
            var sw = Stopwatch.StartNew();
            var engine = AdEngine.Build(texts);
            sw.Stop();
            long gc1 = GC.GetTotalMemory(true);
            long native1 = Process.GetCurrentProcess().PrivateMemorySize64;
            W($"Construcción (C# + Rust a la vez): {sw.Elapsed.TotalSeconds:0.00} s");
            W($"Reglas de red: C# {engine.NetCount:N0} · Rust {engine.BenchRustRules:N0}");
            W($"Memoria .NET del motor (C#): {(gc1 - gc0) / 1048576.0:0.0} MB · memoria privada total añadida (C# + Rust): {(native1 - native0) / 1048576.0:0.0} MB");
            if (!engine.BenchHasRust) { W("El motor Rust no se construyó; revisa el registro."); return; }

            var urls = SampleUrls();
            W($"Peticiones de prueba: {urls.Count:N0}");

            // Calentamiento
            foreach (var (u, p, t) in urls.Take(2000)) { engine.BenchManaged(u, p, t); engine.BenchRust(u, p, t); }

            var csTimes = new List<double>(urls.Count);
            var rsTimes = new List<double>(urls.Count);
            int csBlocked = 0, rsBlocked = 0, mismatches = 0, errors = 0;
            var examples = new List<string>();
            double tick = 1_000_000.0 / Stopwatch.Frequency; // µs por tick
            foreach (var (u, p, t) in urls)
            {
                long a = Stopwatch.GetTimestamp();
                var m = engine.BenchManaged(u, p, t);
                long b = Stopwatch.GetTimestamp();
                var (ok, r) = engine.BenchRust(u, p, t);
                long c = Stopwatch.GetTimestamp();
                csTimes.Add((b - a) * tick);
                rsTimes.Add((c - b) * tick);
                if (m != null) csBlocked++;
                if (!ok) { errors++; continue; }
                if (r != null) rsBlocked++;
                if ((m == null) != (r == null) || (m != null && m.Redirect != r!.Redirect))
                {
                    mismatches++;
                    if (examples.Count < 15) examples.Add($"  {t,-12} csharp={(m != null ? "bloquea" : "pasa")} rust={(r != null ? "bloquea" : "pasa")}  {Trim(u)}");
                }
            }

            W("");
            W("                 media      p50       p99       máx   (µs por petición, incluye el paso C#→Rust)");
            W(Row("C#", csTimes));
            W(Row("Rust", rsTimes));
            W("");
            W($"Bloqueadas: C# {csBlocked:N0} · Rust {rsBlocked:N0}");
            W($"FIDELIDAD: {urls.Count - mismatches - errors:N0} iguales · {mismatches:N0} diferentes · {errors:N0} errores");
            if (examples.Count > 0) { W("Ejemplos de diferencias (sin parámetros):"); examples.ForEach(W); }
            W(mismatches == 0 && errors == 0
                ? "Resultado: Rust decide igual que C# en todas las peticiones probadas."
                : "Resultado: hay diferencias. Envía este informe para revisarlas antes de usar el modo on.");
        }
        catch (Exception ex)
        {
            W("Error durante la prueba: " + ex);
        }
        finally
        {
            try { File.WriteAllText(report, sb.ToString()); } catch { }
            MessageBox.Show("Prueba terminada. Informe guardado en:\n" + report, "Zhaitos · Rendimiento Rust");
        }
    }

    private static string Trim(string url)
    {
        int q = url.IndexOfAny(new[] { '?', '#' });
        string s = q >= 0 ? url[..q] : url;
        return s.Length > 110 ? s[..110] + "…" : s;
    }

    private static string Row(string name, List<double> t)
    {
        var s = t.OrderBy(x => x).ToList();
        double P(double q) => s[Math.Min(s.Count - 1, (int)(s.Count * q))];
        return $"{name,-6}  {s.Average(),9:0.00} {P(0.5),9:0.00} {P(0.99),9:0.00} {s[^1],9:0.00}";
    }

    /// <summary>Direcciones reales del historial (sin enviarse a ningun sitio) + direcciones tipicas de anuncios.</summary>
    private static List<(string Url, string Page, ReqType Type)> SampleUrls()
    {
        var hosts = new List<string>();
        var list = new List<(string, string, ReqType)>();
        var rnd = new Random(12345);
        foreach (var h in Shared.History.Take(3000))
            if (Uri.TryCreate(h.Url, UriKind.Absolute, out var u) && u.Scheme.StartsWith("http"))
            {
                hosts.Add(u.Host.ToLowerInvariant());
                list.Add((u.AbsoluteUri, u.Host.ToLowerInvariant(), ReqType.Subdocument));
            }
        if (hosts.Count == 0) hosts.AddRange(new[] { "youtube.com", "www.google.com", "es.wikipedia.org", "www.twitch.tv", "x.com" });
        string[] third =
        {
            "https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js", "https://www.googletagmanager.com/gtm.js?id=GTM-X",
            "https://securepubads.g.doubleclick.net/tag/js/gpt.js", "https://connect.facebook.net/en_US/fbevents.js",
            "https://static.doubleclick.net/instream/ad_status.js", "https://www.google-analytics.com/analytics.js",
            "https://cdn.jsdelivr.net/npm/jquery@3/dist/jquery.min.js", "https://fonts.googleapis.com/css2?family=Roboto",
            "https://i.ytimg.com/vi/abc/hqdefault.jpg", "https://ads.pubmatic.com/AdServer/js/pwt.js",
            "https://c.amazon-adsystem.com/aax2/apstag.js", "https://sb.scorecardresearch.com/beacon.js",
            "https://cdn.taboola.com/libtrc/loader.js", "https://www.youtube.com/api/stats/ads?ver=2",
            "https://static.cloudflareinsights.com/beacon.min.js", "https://upload.wikimedia.org/wikipedia/commons/a/a9/x.png"
        };
        for (int i = 0; i < 30000; i++)
        {
            string page = hosts[rnd.Next(hosts.Count)];
            string url = rnd.Next(3) == 0
                ? third[rnd.Next(third.Length)] + (rnd.Next(2) == 0 ? "" : "&r=" + rnd.Next())
                : $"https://{page}/{(rnd.Next(4) == 0 ? "ads" : "static")}/{rnd.Next(10000)}.js";
            list.Add((url, page, Types[rnd.Next(Types.Length)]));
        }
        return list;
    }
}
