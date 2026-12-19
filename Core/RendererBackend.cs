// Punto de desacoplamiento inicial del renderizador. La UI no necesita conocer el motor para navegar.
using Microsoft.Web.WebView2.WinForms;
namespace ZhaidBrowser;
internal interface IRendererBackend
{
    string Name { get; }
    void Navigate(WebView2 view, string address);
    void Stop(WebView2 view);
}
internal sealed class WebView2RendererBackend : IRendererBackend
{
    public string Name => "WebView2";
    public void Navigate(WebView2 view, string address)
    {
        if (view.CoreWebView2 is null) throw new InvalidOperationException("Motor no inicializado");
        view.CoreWebView2.Navigate(address);
    }
    public void Stop(WebView2 view) => view.CoreWebView2?.Stop();
}
internal static class RendererBackend
{
    // WebView2 es el unico motor web; la interfaz queda para aislar la UI del motor.
    internal static IRendererBackend Current { get; } = new WebView2RendererBackend();
}
