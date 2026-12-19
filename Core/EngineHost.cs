// Zhaid Browser - Motor compartido: un solo entorno WebView2 para todas las pestañas y ventanas.
using Microsoft.Web.WebView2.Core;

namespace ZhaidBrowser;

internal static class EngineHost
{
    private static Task<CoreWebView2Environment>? _env;

    /// <summary>Debe llamarse desde el hilo de la interfaz (STA).</summary>
    public static Task<CoreWebView2Environment> GetAsync() => _env ??= CreateAsync();

    private static Task<CoreWebView2Environment> CreateAsync()
    {
        var options = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments = Net.EngineArgs,
            AreBrowserExtensionsEnabled = true
        };
        return CoreWebView2Environment.CreateAsync(null, Paths.WebData, options);
    }
}
