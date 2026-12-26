using System.Runtime.InteropServices;
using System.Text.Json;
using eWeb.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace eWeb.Chromium;

/// <summary>Shows a page of one add-on and nothing else.</summary>
internal sealed class AddonView : IAddonView
{
    private readonly WebView2 _control = new();
    private readonly Uri _address;
    private readonly ILogger _logger;
    private readonly Task _starting;
    private readonly Action<AddonView, Task> _closed;
    private bool _isDisposed;

    /// <param name="closed">Told once, with a task that completes when the page has let go of Chromium.</param>
    public AddonView(CoreWebView2Environment environment, Uri address, ILogger logger, Action<AddonView, Task> closed)
    {
        if (address.Scheme != "chrome-extension") throw new ArgumentException("Only pages of add-ons can be shown here.", nameof(address));
        (_address, _logger, _closed) = (address, logger, closed);
        _starting = StartAsync(environment);
    }

    public object Element => _control;
    public event EventHandler<Uri>? LinkOpened;
    public event EventHandler? CloseRequested;
    public event EventHandler<(double Width, double Height)>? Measured;

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        var isIdle = _starting.IsCompleted || _control.Handle == 0;
        _closed(this, isIdle ? Task.CompletedTask : _starting);
        if (isIdle) _control.Dispose();
    }

    private async Task StartAsync(CoreWebView2Environment environment)
    {
        try
        {
            await _control.EnsureCoreWebView2Async(environment, environment.CreateCoreWebView2ControllerOptions());
            if (_isDisposed) return;
            var core = _control.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NavigationStarting += (_, e) =>
            {
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) && target.Scheme == _address.Scheme && target.Host == _address.Host) return;
                e.Cancel = true;
                OpenLink(e.Uri);
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                OpenLink(e.Uri);
            };
            core.WindowCloseRequested += (_, _) => _control.Dispatcher.BeginInvoke(() => CloseRequested?.Invoke(this, EventArgs.Empty));
            core.PermissionRequested += (_, e) => (e.State, e.SavesInProfile) = (CoreWebView2PermissionState.Deny, false);
            core.DownloadStarting += (_, e) => (e.Cancel, e.Handled) = (true, true);
            core.NavigationCompleted += async (_, _) =>
            {
                // Pages often fill themselves a moment after they have loaded.
                foreach (var wait in new[] { 0, 150, 500 })
                {
                    await Task.Delay(wait);
                    if (!await MeasureAsync()) return;
                }
            };
            core.Navigate(_address.AbsoluteUri);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            if (!_isDisposed) _logger.LogWarning("A page of an add-on could not be shown: {Reason}", ex.Message);
        }
        finally
        {
            if (_isDisposed) _control.Dispose();
        }
    }

    private void OpenLink(string address)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out var target) && target.Scheme is "http" or "https") _control.Dispatcher.BeginInvoke(() => { if (!_isDisposed) LinkOpened?.Invoke(this, target); });
    }

    private async Task<bool> MeasureAsync()
    {
        if (_isDisposed) return false;
        try
        {
            // The body is asked for its own size, because the document is never smaller than the window.
            var json = await _control.ExecuteScriptAsync("(() => { const b = document.body, s = getComputedStyle(b), m = n => parseFloat(s[n]) || 0; return [b.scrollWidth > innerWidth ? b.scrollWidth : b.offsetWidth + m('marginLeft') + m('marginRight'), b.offsetHeight + m('marginTop') + m('marginBottom')]; })()");
            if (_isDisposed) return false;
            if (JsonSerializer.Deserialize<double[]>(json) is [var width, var height]) Measured?.Invoke(this, (width, height));
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or JsonException or ObjectDisposedException) { return false; }
    }
}
