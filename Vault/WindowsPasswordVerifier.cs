// Zhaid Browser - Verificación de presencia del usuario para la bóveda.
// 1) Windows Hello (PIN, huella o rostro), si está configurado: lo valida el propio Windows.
// 2) Si Hello no está disponible o se cancela: contraseña de la cuenta de Windows, validada con LogonUser.
//    Solo acepta la cuenta que tiene abierta la sesión (mismo SID). La contraseña nunca se guarda.
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;

namespace ZhaidBrowser.Security.Vault;

[SupportedOSPlatform("windows")]
public sealed class WindowsPasswordVerifier : IUserPresenceVerifier
{
    private const int CREDUIWIN_ENUMERATE_CURRENT_USER = 0x200;
    private const int CRED_PACK_PROTECTED_CREDENTIALS = 0x1;
    private const int LOGON32_LOGON_INTERACTIVE = 2;
    private const int LOGON32_PROVIDER_DEFAULT = 0;
    private const int ERROR_CANCELLED = 1223;
    private const int ERROR_LOGON_FAILURE = 1326;
    private const int ERROR_ACCOUNT_RESTRICTION = 1327;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDUI_INFO
    {
        public int cbSize;
        public IntPtr hwndParent;
        public string pszMessageText;
        public string pszCaptionText;
        public IntPtr hbmBanner;
    }

    [DllImport("credui.dll", CharSet = CharSet.Unicode)]
    private static extern int CredUIPromptForWindowsCredentials(
        ref CREDUI_INFO pUiInfo, int dwAuthError, ref uint pulAuthPackage,
        IntPtr pvInAuthBuffer, uint ulInAuthBufferSize,
        out IntPtr ppvOutAuthBuffer, out uint pulOutAuthBufferSize,
        ref bool pfSave, int dwFlags);

    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredUnPackAuthenticationBuffer(
        int dwFlags, IntPtr pAuthBuffer, uint cbAuthBuffer,
        StringBuilder pszUserName, ref int pcchMaxUserName,
        StringBuilder pszDomainName, ref int pcchMaxDomainName,
        IntPtr pszPassword, ref int pcchMaxPassword);

    [DllImport("advapi32.dll", EntryPoint = "LogonUserW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LogonUser(
        string lpszUsername, string? lpszDomain, IntPtr lpszPassword,
        int dwLogonType, int dwLogonProvider, out IntPtr phToken);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr ptr);

    private static readonly object Gate = new();
    private static int _failures;
    private static DateTime _blockedUntilUtc = DateTime.MinValue;

    /// <summary>Ventana propietaria del diálogo (para que aparezca delante del navegador).</summary>
    public Func<IntPtr>? OwnerProvider { get; init; }

    // Referencia directa: hace que Windows Hello (proyección WinRT) viaje dentro del ejecutable.
    private static readonly Type HelloAnchor = typeof(global::Windows.Security.Credentials.UI.UserConsentVerifier);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static bool _helloLogged;

    public async Task<bool> VerifyAsync(string reason, CancellationToken cancellationToken = default)
    {
        // El bloqueo por intentos fallidos de contraseña también frena el acceso con Hello hasta que pase.
        lock (Gate)
        {
            if (DateTime.UtcNow < _blockedUntilUtc)
            {
                int wait = (int)Math.Ceiling((_blockedUntilUtc - DateTime.UtcNow).TotalSeconds);
                throw new VaultAuthenticationException(
                    $"Demasiados intentos fallidos. Espera {wait} segundos antes de volver a intentarlo.");
            }
        }

        if (await TryHelloAsync(reason, cancellationToken).ConfigureAwait(false)) return true;
        return Verify(reason);
    }

    /// <summary>
    /// Pide Windows Hello. Devuelve true solo si Windows confirma al usuario. Si no hay Hello, está desactivado,
    /// se cancela o algo falla, devuelve false y se pasa a la contraseña. Se llama por reflexión para que, si la
    /// API no existiera en algún Windows, el resultado sea simplemente "usar contraseña" y no un fallo.
    /// </summary>
    private async Task<bool> TryHelloAsync(string message, CancellationToken ct)
    {
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return false;

            var type = HelloAnchor.Assembly.GetType("Windows.Security.Credentials.UI.UserConsentVerifierInterop", false);
            var method = type?.GetMethod("RequestVerificationForWindowAsync",
                BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(IntPtr), typeof(string) }, null);
            if (type == null || method == null)
            {
                if (!_helloLogged)
                {
                    _helloLogged = true;
                    Program.Log(new InvalidOperationException("Windows Hello: no se encontró UserConsentVerifierInterop; se usa la contraseña."));
                }
                return false;
            }

            IntPtr owner = OwnerProvider?.Invoke() ?? IntPtr.Zero;
            if (owner == IntPtr.Zero) owner = GetForegroundWindow();
            if (owner == IntPtr.Zero) return false;

            object? op = method.Invoke(null, new object[] { owner, message });
            if (op == null) return false;

            var opType = method.ReturnType;
            PropertyInfo? statusProp = null;
            MethodInfo? getResults = null;
            foreach (var it in new[] { opType }.Concat(opType.GetInterfaces()))
            {
                statusProp ??= it.GetProperty("Status");
                getResults ??= it.GetMethod("GetResults");
            }
            if (statusProp == null || getResults == null) return false;

            int status = 0;                                   // 0 = en curso, 1 = completada
            for (int i = 0; i < 1800; i++)                    // hasta 3 minutos
            {
                ct.ThrowIfCancellationRequested();
                status = Convert.ToInt32(statusProp.GetValue(op));
                if (status != 0) break;
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            if (status != 1) return false;

            object? result = getResults.Invoke(op, null);    // 0 = Verified; el resto cae a la contraseña
            return result != null && Convert.ToInt32(result) == 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            return false;
        }
    }

    private bool Verify(string reason)
    {
        lock (Gate)
        {
            if (DateTime.UtcNow < _blockedUntilUtc)
            {
                int wait = (int)Math.Ceiling((_blockedUntilUtc - DateTime.UtcNow).TotalSeconds);
                throw new VaultAuthenticationException(
                    $"Demasiados intentos fallidos. Espera {wait} segundos antes de volver a intentarlo.");
            }
        }

        using var current = WindowsIdentity.GetCurrent();
        SecurityIdentifier? expectedSid = current.User;
        int authError = 0;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            var info = new CREDUI_INFO
            {
                cbSize = Marshal.SizeOf<CREDUI_INFO>(),
                hwndParent = OwnerProvider?.Invoke() ?? IntPtr.Zero,
                pszCaptionText = "Zhaid Browser · Bóveda cifrada",
                pszMessageText = reason + "\n\nEscribe la CONTRASEÑA de tu cuenta de Windows (" + current.Name +
                                 "), no el PIN. Si ves el teclado del PIN, pulsa «Más opciones» y elige la contraseña."
            };

            uint package = 0;
            bool save = false;
            int rc = CredUIPromptForWindowsCredentials(ref info, authError, ref package, IntPtr.Zero, 0,
                out IntPtr outBuffer, out uint outSize, ref save, CREDUIWIN_ENUMERATE_CURRENT_USER);

            if (rc == ERROR_CANCELLED) return false;
            if (rc != 0)
                throw new VaultAuthenticationException($"No se pudo mostrar el diálogo de Windows (código {rc}).");

            bool ok;
            try
            {
                ok = Check(outBuffer, outSize, expectedSid, out authError);
            }
            finally
            {
                if (outBuffer != IntPtr.Zero)
                {
                    Marshal.Copy(new byte[outSize], 0, outBuffer, (int)outSize);
                    CoTaskMemFree(outBuffer);
                }
            }

            lock (Gate)
            {
                if (ok)
                {
                    _failures = 0;
                    return true;
                }

                if (authError == ERROR_ACCOUNT_RESTRICTION)
                    throw new VaultAuthenticationException(
                        "Tu cuenta de Windows no tiene contraseña, así que no puede proteger la bóveda.\n\n" +
                        "Crea una en Configuración > Cuentas > Opciones de inicio de sesión > Contraseña.");

                _failures++;
                if (_failures >= 5)
                {
                    int seconds = 30 * (1 << Math.Min(_failures - 5, 5));
                    _blockedUntilUtc = DateTime.UtcNow.AddSeconds(seconds);
                    throw new VaultAuthenticationException(
                        $"Demasiados intentos fallidos. La bóveda queda bloqueada {seconds} segundos.");
                }
            }

            authError = ERROR_LOGON_FAILURE;
        }

        return false;
    }

    private static bool Check(IntPtr buffer, uint size, SecurityIdentifier? expectedSid, out int error)
    {
        error = ERROR_LOGON_FAILURE;
        int userLen = 514, domainLen = 514, passLen = 1024;
        int passBytes = passLen * 2;
        var user = new StringBuilder(userLen);
        var domain = new StringBuilder(domainLen);
        IntPtr pass = Marshal.AllocHGlobal(passBytes);

        try
        {
            Marshal.Copy(new byte[passBytes], 0, pass, passBytes);
            if (!CredUnPackAuthenticationBuffer(CRED_PACK_PROTECTED_CREDENTIALS, buffer, size,
                    user, ref userLen, domain, ref domainLen, pass, ref passLen))
                return false;

            string u = user.ToString();
            string? d = domain.Length > 0 ? domain.ToString() : null;
            if (d == null)
            {
                int slash = u.IndexOf('\\');
                if (slash > 0)
                {
                    d = u[..slash];
                    u = u[(slash + 1)..];
                }
            }

            var candidates = new List<(string User, string? Domain)> { (u, d) };
            if (d != null && d.Equals("MicrosoftAccount", StringComparison.OrdinalIgnoreCase)) candidates.Add((u, null));
            if (d == null) candidates.Add((u, "."));

            foreach (var (cu, cd) in candidates)
            {
                if (LogonUser(cu, cd, pass, LOGON32_LOGON_INTERACTIVE, LOGON32_PROVIDER_DEFAULT, out IntPtr token))
                {
                    try
                    {
                        using var identity = new WindowsIdentity(token);
                        // Solo vale la cuenta que tiene la sesión abierta.
                        if (expectedSid != null && identity.User == expectedSid) return true;
                        error = ERROR_LOGON_FAILURE;
                        return false;
                    }
                    finally
                    {
                        CloseHandle(token);
                    }
                }

                int last = Marshal.GetLastWin32Error();
                error = last == 0 ? ERROR_LOGON_FAILURE : last;
                if (last == ERROR_ACCOUNT_RESTRICTION) return false;
            }

            return false;
        }
        finally
        {
            Marshal.Copy(new byte[passBytes], 0, pass, passBytes);
            Marshal.FreeHGlobal(pass);
        }
    }
}
