using System.Windows;
using eWeb.Core;

namespace eWeb.UI.Controls;

/// <summary>
/// Hosts sized web popups (such as Google / OAuth sign-in dialogs) in their own top-level HWND.
/// Keeping them out of the main BrowserWindow guarantees that window.close() only closes the popup
/// and never propagates WM_CLOSE to the browser window, while preserving window.opener and sessionStorage.
/// </summary>
internal sealed class PagePopupWindow : Window
{
    private readonly IBrowserView _page;
    private bool _closing;

    public PagePopupWindow(IBrowserView page, Uri? initialAddress, Window owner)
    {
        _page = page;
        Owner = owner;
        Title = initialAddress?.Host is { Length: > 0 } host ? host : "Sign in";
        Width = 520;
        Height = 680;
        MinWidth = 360;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "BackgroundBrush");
        Content = (UIElement)page.Element;

        page.StateChanged += OnStateChanged;
        page.CloseRequested += OnCloseRequested;
        Closing += (_, _) => { _closing = true; Owner = null; };
        Closed += (_, _) =>
        {
            page.StateChanged -= OnStateChanged;
            page.CloseRequested -= OnCloseRequested;
            Content = null;
            page.Dispose();
        };
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (!_closing && _page.Title.Length > 0) Title = _page.Title;
    }

    private void OnCloseRequested(object? sender, EventArgs e)
    {
        if (_closing) return;
        _closing = true;
        Owner = null;
        Close();
    }
}
