using CommunityToolkit.Mvvm.ComponentModel;
using eWeb.Core;
using eWeb.UI.Pages;

namespace eWeb.UI.Shell;

/// <summary>One thin line of facts about the active page, all taken from its requests.</summary>
public sealed partial class DeveloperBarViewModel(BrowserWindowViewModel window) : ObservableObject
{
    private NetworkLog? _log;
    private bool _isWaiting;

    internal Func<Task> Pause { get; set; } = () => Task.Delay(300);

    [ObservableProperty] public partial string Answer { get; private set; } = "";
    [ObservableProperty] public partial string Traffic { get; private set; } = "";

    internal void Follow()
    {
        var log = window.ShowDeveloperBar ? window.ActiveTab?.View?.Network : null;
        if (log != _log)
        {
            if (_log is not null) _log.Changed -= OnChanged;
            _log = log;
            if (log is not null) log.Changed += OnChanged;
        }
        Refresh();
    }

    private async void OnChanged(object? sender, EventArgs e)
    {
        if (_isWaiting) return;
        _isWaiting = true;
        await Pause();
        _isWaiting = false;
        Refresh();
    }

    private void Refresh()
    {
        if (_log is not { Entries.Count: > 0 } log)
        {
            (Answer, Traffic) = ("No requests recorded for this page", "");
            return;
        }
        var entries = log.Entries;
        var document = entries.LastOrDefault(e => e.Kind == ResourceKind.Document);
        Answer = document is null ? "" : string.Join("   ", new[]
        {
            document.Error.Length > 0 ? document.Error : document.Status > 0 ? $"Status {document.Status}" : "Waiting for an answer", document.Protocol, document.MimeType, document.RemoteAddress,
            document.Duration is { } duration ? $"document in {duration.TotalMilliseconds:N0} ms" : "",
        }.Where(t => t.Length > 0));
        var failed = entries.Count(e => e.Error.Length > 0 || e.Status >= 400);
        var last = entries.Where(e => e.Duration is not null).Select(e => e.Started + e.Duration!.Value).DefaultIfEmpty(entries[0].Started).Max();
        Traffic = string.Join("   ", new[]
        {
            entries.Count == 1 ? "1 request" : $"{entries.Count:N0} requests", failed > 0 ? $"{failed:N0} failed" : "", $"{SiteDataRow.FormatSize(entries.Sum(e => e.Bytes))} received", $"last answer after {(last - entries[0].Started).TotalSeconds:N1} s",
        }.Where(t => t.Length > 0));
    }
}