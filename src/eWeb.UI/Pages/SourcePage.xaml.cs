using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace eWeb.UI.Pages;

public sealed partial class SourcePage : UserControl
{
    public SourcePage()
    {
        InitializeComponent();
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => CopySelection(), (_, e) => e.CanExecute = Text.SelectedItems.Count > 0));
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e) { if (Text.SelectedItem is { } line) Text.ScrollIntoView(line); }

    private void OnQueryKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var model = (SourceViewModel)DataContext;
        (Keyboard.Modifiers == ModifierKeys.Shift ? model.PreviousCommand : model.NextCommand).Execute(null);
        e.Handled = true;
    }

    private void CopySelection()
    {
        // In the order of the page, not in that of the clicks. A line without a number continues the one before.
        var chosen = Text.SelectedItems.Cast<SourceLine>().ToHashSet(ReferenceEqualityComparer.Instance);
        var text = string.Concat(((SourceViewModel)DataContext).Lines.Where(chosen.Contains).Select(l => (l.Number.Length > 0 ? "\r\n" : "") + l.Text)).TrimStart('\r', '\n');
        try { Clipboard.SetText(text); }
        // Another program holds the clipboard, and the user can press the keys again.
        catch (System.Runtime.InteropServices.ExternalException) { System.Media.SystemSounds.Beep.Play(); }
    }
}