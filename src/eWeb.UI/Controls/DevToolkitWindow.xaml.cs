using System.IO;
using System.Text.Json;
using System.Windows;
using eWeb.Core;
using eWeb.UI.Shell;
using Microsoft.Win32;

namespace eWeb.UI.Controls;

/// <summary>Web developer and security audit toolkit for the active tab.</summary>
public sealed partial class DevToolkitWindow : Window
{
    private readonly BrowserWindowViewModel _window;

    public DevToolkitWindow(BrowserWindowViewModel window)
    {
        InitializeComponent();
        _window = window;
        UpdateTarget();
        Loaded += (_, _) => _ = RunAuditAsync();
    }

    private IBrowserView? ActiveView => _window.ActiveTab.View;

    private void UpdateTarget() => TargetUrl.Text = _window.ActiveTab.Address?.AbsoluteUri ?? "No web page active";

    private async Task<string?> EvalStringAsync(string js)
    {
        UpdateTarget();
        if (ActiveView is not { } view) return null;
        var raw = await view.RunScriptAsync(js);
        if (string.IsNullOrEmpty(raw) || raw == "null") return null;
        try { return JsonSerializer.Deserialize<string>(raw); }
        catch { return raw; }
    }

    private async Task RunAuditAsync()
    {
        const string script = """
(() => {
    const scripts = [...document.scripts].map(s => s.src || '[inline ' + s.textContent.length + ' chars]');
    const links = [...document.querySelectorAll('a[href]')].slice(0, 100).map(a => a.href);
    const forms = [...document.forms].map(f => ({ action: f.action || '(self)', method: f.method || 'GET', inputs: [...f.elements].map(e => (e.name || e.id || e.type)) }));
    const iframes = [...document.querySelectorAll('iframe')].map(i => i.src || '[inline]');
    const metas = [...document.querySelectorAll('meta')].map(m => (m.name || m.getAttribute('property') || m.httpEquiv || 'meta') + ': ' + (m.content || ''));
    const mixed = location.protocol === 'https:' ? [...document.querySelectorAll('img[src^="http:"],script[src^="http:"],iframe[src^="http:"]')].map(e => e.src) : [];
    return JSON.stringify({
        url: location.href,
        title: document.title,
        https: location.protocol === 'https:',
        mixedContent: mixed,
        counts: { scripts: document.scripts.length, stylesheets: document.styleSheets.length, forms: document.forms.length, links: document.links.length, iframes: iframes.length },
        forms,
        iframes,
        scripts: scripts.slice(0, 50),
        metas: metas.slice(0, 30),
        sampleLinks: links.slice(0, 30)
    }, null, 2);
})()
""";
        AuditBox.Text = await EvalStringAsync(script) ?? "Open a web page first to run the audit.";
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = RunAuditAsync();
    private void OnRunAudit(object sender, RoutedEventArgs e) => _ = RunAuditAsync();
    private void OnCopyAudit(object sender, RoutedEventArgs e) { if (AuditBox.Text.Length > 0) Clipboard.SetText(AuditBox.Text); }

    private async void OnFetchDom(object sender, RoutedEventArgs e) =>
        DomBox.Text = await EvalStringAsync("document.documentElement ? document.documentElement.outerHTML : ''") ?? "No web page active.";

    private void OnCopyDom(object sender, RoutedEventArgs e) { if (DomBox.Text.Length > 0) Clipboard.SetText(DomBox.Text); }

    private void OnSaveDom(object sender, RoutedEventArgs e)
    {
        if (DomBox.Text.Length == 0) return;
        var dlg = new SaveFileDialog { Filter = "HTML file|*.html", FileName = "snapshot.html" };
        if (dlg.ShowDialog(this) == true) File.WriteAllText(dlg.FileName, DomBox.Text);
    }

    private async void OnInspectStorage(object sender, RoutedEventArgs e)
    {
        const string script = """
(() => {
    const read = (s) => { const o = {}; try { for (let i = 0; i < s.length; i++) { const k = s.key(i); o[k] = s.getItem(k); } } catch {} return o; };
    return JSON.stringify({
        origin: location.origin,
        cookies: document.cookie ? document.cookie.split('; ').map(c => c.trim()) : [],
        localStorage: read(localStorage),
        sessionStorage: read(sessionStorage)
    }, null, 2);
})()
""";
        StorageBox.Text = await EvalStringAsync(script) ?? "No web page active.";
    }

    private void OnCopyStorage(object sender, RoutedEventArgs e) { if (StorageBox.Text.Length > 0) Clipboard.SetText(StorageBox.Text); }

    private async void OnApplyCss(object sender, RoutedEventArgs e)
    {
        var css = JsonSerializer.Serialize(CodeBox.Text);
        var res = await EvalStringAsync($"(() => {{ let s = document.getElementById('eweb-toolkit-css'); if (!s) {{ s = document.createElement('style'); s.id = 'eweb-toolkit-css'; (document.head || document.documentElement).appendChild(s); }} s.textContent = {css}; return 'CSS applied (' + s.textContent.length + ' chars)'; }})()");
        OutputBox.Text = res ?? "No web page active.";
    }

    private async void OnClearCss(object sender, RoutedEventArgs e)
    {
        var res = await EvalStringAsync("(() => { const s = document.getElementById('eweb-toolkit-css'); if (s) s.remove(); return 'Custom CSS cleared.'; })()");
        OutputBox.Text = res ?? "No web page active.";
    }

    private async void OnRunJs(object sender, RoutedEventArgs e)
    {
        if (ActiveView is not { } view) { OutputBox.Text = "No web page active."; return; }
        OutputBox.Text = await view.RunScriptAsync(CodeBox.Text) ?? "null";
    }
}
