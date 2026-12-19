// Zhaitos Browser V96 - integración oficial con Aplicaciones predeterminadas de Windows.
using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ZhaidBrowser;

internal static class DefaultBrowser
{
    internal const string RegisteredName = "Zhaitos Browser";
    internal const string ProgId = "ZhaitosBrowserHTML";

    [ComImport, Guid("4E530B0A-E611-4C77-A3AC-9031D022281B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationAssociationRegistration
    {
        void QueryCurrentDefault([MarshalAs(UnmanagedType.LPWStr)] string query, AssociationType at, AssociationLevel al,
            [MarshalAs(UnmanagedType.LPWStr)] out string association);
    }
    private enum AssociationType { FileExtension = 0, UrlProtocol = 1, StartMenuClient = 2, MimeType = 3 }
    private enum AssociationLevel { Machine = 0, Effective = 1, User = 2 }

    internal static bool IsDefault()
    {
        try
        {
            var t = Type.GetTypeFromCLSID(new Guid("591209C7-767B-42B2-9FBA-44EE4615F2C7"));
            if (t == null) return false;
            var reg = (IApplicationAssociationRegistration)Activator.CreateInstance(t)!;
            try
            {
                reg.QueryCurrentDefault("http", AssociationType.UrlProtocol, AssociationLevel.Effective, out string http);
                reg.QueryCurrentDefault("https", AssociationType.UrlProtocol, AssociationLevel.Effective, out string https);
                return http.Equals(ProgId, StringComparison.OrdinalIgnoreCase) && https.Equals(ProgId, StringComparison.OrdinalIgnoreCase);
            }
            finally { if (Marshal.IsComObject(reg)) Marshal.ReleaseComObject(reg); }
        }
        catch { return false; }
    }

    internal static bool IsRegistered()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\RegisteredApplications");
            return string.Equals(k?.GetValue(RegisteredName)?.ToString(), @"Software\Clients\StartMenuInternet\ZhaitosBrowser\Capabilities", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    internal static void OpenSettings()
    {
        // Microsoft documenta registeredAppMachine para apps registradas en HKLM\Software\RegisteredApplications.
        string uri = "ms-settings:defaultapps?registeredAppMachine=" + Uri.EscapeDataString(RegisteredName);
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch { Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); }
    }
}
