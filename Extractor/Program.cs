using Microsoft.AspNetCore.Components.WebView.WindowsForms;
using Microsoft.Extensions.DependencyInjection;

namespace Extractor;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddBlazorWebView();
        serviceCollection.AddWindowsFormsBlazorWebView();
        using var services = serviceCollection.BuildServiceProvider();
        using var window = new Form
        {
            Text = "DCS Data Miner - Connection setup",
            Width = 900,
            Height = 780,
            MinimumSize = new Size(650, 520),
            StartPosition = FormStartPosition.CenterScreen
        };
        var webView = new BlazorWebView
        {
            Dock = DockStyle.Fill,
            HostPage = @"wwwroot\index.html",
            Services = services
        };
        webView.RootComponents.Add<App>("#app");
        window.Controls.Add(webView);
        Application.Run(window);
    }
}
