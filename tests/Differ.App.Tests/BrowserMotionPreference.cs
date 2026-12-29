using System.Text.Json;
using Microsoft.Web.WebView2.Wpf;

namespace Differ.App.Tests;

internal static class BrowserMotionPreference
{
    // Scope emulation to the test page. Neither the operating system nor the app's
    // media-query handlers are changed. Disposing the fixture destroys this page.
    public static async Task SetAsync(WebView2 browser, bool reduced)
    {
        var features = new[]
        {
            new { name = "prefers-reduced-motion", value = reduced ? "reduce" : "no-preference" }
        };
        await browser.CoreWebView2.CallDevToolsProtocolMethodAsync(
            "Emulation.setEmulatedMedia", JsonSerializer.Serialize(new { features }));

        // Deliver any pending MediaQueryList change event before preparing a transition.
        var sample = await browser.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            JsonSerializer.Serialize(new
            {
                expression = """
                    new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() =>
                        resolve([document.hidden, matchMedia('(prefers-reduced-motion: reduce)').matches,
                            matchMedia('(forced-colors: active)').matches]))))
                    """,
                awaitPromise = true,
                returnByValue = true
            })).WaitAsync(TimeSpan.FromSeconds(10));
        using var result = JsonDocument.Parse(sample);
        var state = result.RootElement.GetProperty("result").GetProperty("value");
        Assert.False(state[0].GetBoolean(), "The WebView2 page must be visible.");
        Assert.Equal(reduced, state[1].GetBoolean());
        Assert.False(state[2].GetBoolean(), "Palette interpolation requires normal contrast.");
    }
}
