using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace ZhaidBrowser;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Fase 12: prueba de rendimiento C# vs Rust (no abre ventanas del navegador ni usa la instancia unica).
        if (args.Contains("--rust-bench"))
        {
            ApplicationConfiguration.Initialize();
            RustBench.Run();
            return;
        }
        WaitForPrevious(args);

        // Enlace o archivo .html que Windows pasa al navegador predeterminado ("%1").
        string? openUrl = UrlFromArgs(args);

        // Una sola instancia: si Zhaitos ya está abierto, se le entrega el enlace y esta copia termina.
        _instance = new Mutex(true, MutexName, out bool first);
        if (!first && SendToRunning(openUrl ?? "")) return;

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) => Log(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            if (e.ExceptionObject is Exception ex) Log(ex);
        };

        StartPage.MigrateSettings();
        StartPage.EnsureFiles();
        Shield.LoadCached();
        Net.Initialize();
        Tunnel.Start();
        _ = Task.Run(AdLists.StartAsync);
        Application.ApplicationExit += (s, e) =>
        {
            ExtensionRuntime.ShutdownProfile();
            Tunnel.Stop();
        };

        // La aplicación sigue abierta mientras quede alguna ventana (las pestañas se pueden separar).
        new BrowserForm(isPrivate: false, initialUrl: openUrl).Show();

        // Control invisible para pasar al hilo de la interfaz los enlaces que llegan por la tubería.
        _marshal = new Control();
        _ = _marshal.Handle;
        StartPipeServer();

        Application.Run();
    }

    // ───────────── Instancia única y apertura de enlaces desde Windows ─────────────

    private static readonly string MutexName = @"Local\ZhaitosBrowser.SingleInstance";
    private static readonly string PipeName = "ZhaitosBrowser.Open." + Environment.UserName + "." + Process.GetCurrentProcess().SessionId;
    private static Mutex? _instance;
    private static Control? _marshal;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>Devuelve una dirección http/https o un archivo .htm/.html local; cualquier otra cosa se ignora.</summary>
    internal static string? SafeTarget(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        raw = raw.Trim().Trim('"');
        if (raw.Length == 0 || raw.Length > 8192) return null;
        if (Uri.TryCreate(raw, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
            return u.AbsoluteUri;
        try
        {
            if (File.Exists(raw))
            {
                string ext = Path.GetExtension(raw);
                if (ext.Equals(".htm", StringComparison.OrdinalIgnoreCase) || ext.Equals(".html", StringComparison.OrdinalIgnoreCase))
                    return new Uri(Path.GetFullPath(raw)).AbsoluteUri;
            }
        }
        catch
        {
        }
        return null;
    }

    private static string? UrlFromArgs(string[] args)
    {
        foreach (var a in args)
        {
            if (string.IsNullOrWhiteSpace(a) || a.StartsWith("--", StringComparison.Ordinal)) continue;
            return SafeTarget(a);
        }
        return null;
    }

    private static bool SendToRunning(string url)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(6000);
            AllowSetForegroundWindow(-1);
            using var w = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
            w.WriteLine(url);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void StartPipeServer()
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None);
                    server.WaitForConnection();
                    using var reader = new StreamReader(server, new UTF8Encoding(false));
                    string? target = SafeTarget(reader.ReadLine());
                    _marshal?.BeginInvoke(new Action(() =>
                    {
                        try { BrowserForm.OpenExternal(target); }
                        catch (Exception ex) { Log(ex); }
                    }));
                }
                catch (Exception ex)
                {
                    Log(ex);
                    Thread.Sleep(500);
                }
            }
        }) { IsBackground = true, Name = "ZhaitosOpenPipe" };
        t.Start();
    }

    /// <summary>Reinicia el navegador: la nueva instancia espera a que esta se cierre del todo.</summary>
    internal static void Restart()
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            psi.ArgumentList.Add($"--wait-pid={Environment.ProcessId}");
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            Log(ex);
            return;
        }
        Application.Exit();
    }

    private static void WaitForPrevious(string[] args)
    {
        var arg = args.FirstOrDefault(a => a.StartsWith("--wait-pid=", StringComparison.Ordinal));
        if (arg == null || !int.TryParse(arg["--wait-pid=".Length..], out int pid)) return;
        try
        {
            using var p = Process.GetProcessById(pid);
            p.WaitForExit(10000);
        }
        catch
        {
        }
        Thread.Sleep(1500);
    }

    internal static void Observe(Task task, string context)
    {
        _ = task.ContinueWith(t => Log(new InvalidOperationException(context, t.Exception?.GetBaseException())),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    private static readonly object LogGate = new();
    private static readonly Dictionary<string, DateTime> RecentLogs = new(StringComparer.Ordinal);

    internal static void Log(Exception ex)
    {
        try
        {
            string key = ex.GetType().FullName + "|" + ex.Message;
            lock (LogGate)
            {
                if (RecentLogs.TryGetValue(key, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(2)) return;
                RecentLogs[key] = DateTime.UtcNow;
                if (RecentLogs.Count > 200)
                    foreach (var oldKey in RecentLogs.Where(x => DateTime.UtcNow - x.Value > TimeSpan.FromHours(1)).Select(x => x.Key).ToList()) RecentLogs.Remove(oldKey);
            }
            Directory.CreateDirectory(Paths.Data);
            string path = Path.Combine(Paths.Data, "errores.log");
            if (File.Exists(path) && new FileInfo(path).Length > 2 * 1024 * 1024)
            {
                for (int i = 3; i >= 1; i--)
                {
                    string from = i == 1 ? path : path + "." + (i - 1);
                    string to = path + "." + i;
                    if (File.Exists(from)) File.Move(from, to, true);
                }
            }
            string version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "?";
            bool expectedNetwork = ex is TaskCanceledException || ex is TimeoutException ||
                ex.Message.Contains("Failed to fetch", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("ConnectTimeout", StringComparison.OrdinalIgnoreCase);
            string detail = expectedNetwork ? ex.GetType().Name + ": " + ex.Message : ex.ToString();
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Zhaitos {version} | Windows {Environment.OSVersion.Version} | {detail}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }
}
