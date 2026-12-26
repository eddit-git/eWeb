using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <param name="Number">Empty for the rest of a line that was too long to be drawn at once.</param>
public sealed record SourceLine(string Number, string Text);

/// <summary>eweb://source: the HTML of a page as the server sent it. It is only text here, so nothing in it can run.</summary>
public sealed partial class SourceViewModel(TabViewModel tab) : ObservableObject
{
    private const int LongestLine = 400;

    private string _source = "";

    [ObservableProperty] public partial string Title { get; private set; } = "Page source";
    [ObservableProperty] public partial string Detail { get; private set; } = "Open a website and press Ctrl+U to see its HTML here.";
    [ObservableProperty] public partial IReadOnlyList<SourceLine> Lines { get; private set; } = [];
    [ObservableProperty] public partial SourceLine? Selected { get; set; }
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string Found { get; private set; } = "";
    [ObservableProperty] public partial bool HasSource { get; private set; }

    public void Show(Uri address, string source)
    {
        _source = source;
        (Title, HasSource) = (address.Host, true);
        Lines = Split(source);
        Detail = $"{address}  ·  {Lines.Count(l => l.Number.Length > 0):N0} lines, {SiteDataRow.FormatSize(System.Text.Encoding.UTF8.GetByteCount(source))}, as the server sent it";
        Query = "";
    }

    internal static IReadOnlyList<SourceLine> Split(string source)
    {
        var lines = new List<SourceLine>();
        var number = 0;
        foreach (var line in source.ReplaceLineEndings("\n").Split('\n'))
        {
            number++;
            lines.Add(new(number.ToString(System.Globalization.CultureInfo.InvariantCulture), line.Length > LongestLine ? line[..LongestLine] : line));
            for (var i = LongestLine; i < line.Length; i += LongestLine) lines.Add(new("", line.Substring(i, Math.Min(LongestLine, line.Length - i))));
        }
        return lines;
    }

    [RelayCommand] private void Next() => Move(1);

    [RelayCommand] private void Previous() => Move(-1);

    [RelayCommand]
    private void Copy()
    {
        try { Clipboard.SetText(_source); }
        catch (System.Runtime.InteropServices.ExternalException) { Found = "Another program is using the clipboard."; }
    }

    [RelayCommand]
    private void Save()
    {
        if (tab.Owner?.Shell.Dialogs is not { } dialogs || dialogs.SaveFile("Save the source", $"{Title}.html", "HTML files|*.html|Text files|*.txt") is not { } path) return;
        try { AtomicFile.WriteAllText(path, _source); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { dialogs.Inform("The file could not be saved", ex.Message); }
    }

    partial void OnQueryChanged(string value)
    {
        Selected = null;
        Move(1);
    }

    private void Move(int direction)
    {
        if (Query.Length == 0) { Found = ""; return; }
        var matches = Lines.Index().Where(l => l.Item.Text.Contains(Query, StringComparison.OrdinalIgnoreCase)).Select(l => l.Index).ToList();
        if (matches.Count == 0) { Found = "Not found"; return; }
        var current = Selected is { } line ? Lines.Index().First(l => ReferenceEquals(l.Item, line)).Index : direction > 0 ? -1 : Lines.Count;
        var next = direction > 0 ? matches.FirstOrDefault(m => m > current, matches[0]) : matches.LastOrDefault(m => m < current, matches[^1]);
        Selected = Lines[next];
        Found = $"{matches.IndexOf(next) + 1} of {matches.Count}";
    }
}