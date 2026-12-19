// Zhaid Browser - Compatibilidad de sitios.
// La prevención de rastreo ESTRICTA de WebView2 (el motor de Edge) impide que algunos sitios funcionen;
// el caso conocido es el reproductor de Twitch ("Error #2000"). Esa opción es de todo el perfil, así que el navegador
// la baja a "equilibrada" solo mientras haya una pestaña abierta en uno de estos sitios y la vuelve a subir al cerrarla.
// El Escudo (listas de Brave, anti-huella, HTTPS, DNS cifrado) sigue activo igual en todos los sitios.
namespace ZhaidBrowser;

internal static class Compat
{
    private static readonly string[] Builtin = { "twitch.tv" };

    private static bool Match(string host, string d) =>
        host.Equals(d, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase);

    public static bool IsBuiltin(string? host) =>
        !string.IsNullOrEmpty(host) && Builtin.Any(d => Match(host, d));

    // V120: Twitch reparte autenticacion, integridad y API entre varios dominios oficiales.
    // Se omite el filtrado solo para recursos oficiales cargados desde una pagina de Twitch.
    // Los dominios publicitarios y de terceros siguen pasando por el Escudo.
    private static readonly string[] TwitchOfficial =
    {
        "twitch.tv", "twitchcdn.net", "jtvnw.net", "ttvnw.net"
    };

    public static bool IsOfficialTwitchRequest(string? pageHost, Uri target)
    {
        if (string.IsNullOrEmpty(pageHost) || !IsBuiltin(pageHost)) return false;
        string host = target.Host;
        return TwitchOfficial.Any(d => Match(host, d));
    }

    public static bool NeedsRelaxedTracking(string? host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        if (IsBuiltin(host)) return true;
        foreach (string d in Shared.Settings.CompatSites)
            if (!string.IsNullOrEmpty(d) && Match(host, d)) return true;
        return false;
    }
}
