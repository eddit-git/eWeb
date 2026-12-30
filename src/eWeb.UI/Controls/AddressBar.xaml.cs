using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

public sealed partial class AddressBar : UserControl, IToolbarPart
{
    private bool _isUpdating;
    private bool _allowCompletion;
    private string _typedSnapshot = "";

    public AddressBar()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is BrowserWindowViewModel old)
            {
                old.Omnibox.PropertyChanged -= OnOmniboxChanged;
                old.Star.Opened -= OnStarOpened;
                old.Star.Closed -= OnStarClosed;
                old.Share.Opened -= OnShareOpened;
                old.Share.Closed -= OnShareClosed;
            }
            if (e.NewValue is BrowserWindowViewModel window)
            {
                window.Omnibox.PropertyChanged += OnOmniboxChanged;
                window.Star.Opened += OnStarOpened;
                window.Star.Closed += OnStarClosed;
                window.Share.Opened += OnShareOpened;
                window.Share.Closed += OnShareClosed;
            }
            UpdateState();
        };
        Loaded += (_, _) => UpdateState();
    }

    private BrowserWindowViewModel Window => (BrowserWindowViewModel)DataContext;
    private OmniboxViewModel Omnibox => Window.Omnibox;

    public void FocusText()
    {
        Box.Focus();
        Box.SelectAll();
    }

    public void OpenTo(System.Windows.Controls.Primitives.PlacementMode side) => SuggestionPopup.Placement = StarPopup.Placement = SharePopup.Placement = SitePopup.Placement = side;

    /// <summary>Popups are separate windows and do not follow the browser window by themselves.</summary>
    public void ClosePopups()
    {
        SuggestionPopup.IsOpen = false;
        SitePopup.IsOpen = false;
        StarPopup.IsOpen = false;
        SharePopup.IsOpen = false;
    }

    private void OnShareOpened(object? sender, EventArgs e)
    {
        SharePopup.IsOpen = true;
        Motion.SlideIn(SharePanel, 0, -8, 150);
        Dispatcher.BeginInvoke(() => ShareCopy.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnShareClosed(object? sender, EventArgs e) => SharePopup.IsOpen = false;

    private void OnShareKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        SharePopup.IsOpen = false;
        Window.FocusPage();
    }

    private void OnStarOpened(object? sender, EventArgs e)
    {
        StarPopup.IsOpen = true;
        Motion.SlideIn(StarPanel, 0, -8, 150);
        Dispatcher.BeginInvoke(StarForm.FocusFirst, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnStarClosed(object? sender, EventArgs e) => StarPopup.IsOpen = false;

    private void OnStarKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) StarPopup.IsOpen = false;
        // Enter starts a new line in the description.
        else if (e.Key == Key.Enter && e.OriginalSource is TextBox { AcceptsReturn: false }) Window.Star.DoneCommand.Execute(null);
        else return;
        e.Handled = true;
        if (!StarPopup.IsOpen) StarButton.Focus();
    }

    private void OnOmniboxChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OmniboxViewModel.Suggestions))
        {
            SuggestionPopup.IsOpen = Omnibox.Suggestions.Count > 0 && Box.IsKeyboardFocused;
            if (SuggestionPopup.IsOpen) CompleteInline();
        }
        else UpdateState();
    }

    private void UpdateState()
    {
        if (DataContext is not BrowserWindowViewModel window) return;
        var editing = window.Omnibox.IsEditing;
        Box.Opacity = editing ? 1 : 0;
        Shown.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        Hint.Visibility = (editing ? Box.Text.Length == 0 : window.Omnibox.Display == AddressDisplay.Empty) ? Visibility.Visible : Visibility.Collapsed;
        ZoomButton.Visibility = window.ActiveTab is { Zoom: not 1 } ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBoxFocused(object sender, KeyboardFocusChangedEventArgs e)
    {
        Omnibox.BeginEditing();
        FocusGlow.Opacity = 1;
        Box.SelectAll();
    }

    private void OnBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // The box's own context menu borrows the focus without ending the edit.
        if (e.NewFocus is MenuItem || e.NewFocus is System.Windows.Controls.ContextMenu) return;
        FocusGlow.Opacity = 0;
        SuggestionPopup.IsOpen = false;
        Omnibox.ShowAddress();
    }

    private void OnBoxMouseDown(object sender, MouseButtonEventArgs e)
    {
        // The first click selects everything, later ones place the caret.
        if (Box.IsKeyboardFocused) return;
        FocusText();
        e.Handled = true;
    }

    private void OnBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateState();
        // The address also changes by itself when the page moves on.
        if (_isUpdating || !Omnibox.IsEditing || !Box.IsKeyboardFocused) return;
        _typedSnapshot = Box.Text;
        _allowCompletion = e.Changes.Any(c => c.AddedLength > 0);
        _ = Omnibox.SuggestAsync(_typedSnapshot);
    }

    private void CompleteInline()
    {
        // Only while typing at the end, and only if the user has not typed further since the suggestion started.
        if (!_allowCompletion || Box.CaretIndex != Box.Text.Length || Box.SelectionLength > 0 || Box.Text != _typedSnapshot) return;
        _allowCompletion = false;
        var typed = Box.Text;
        if (Omnibox.Complete(typed) is not { } completed) return;
        SetText(completed);
        Box.Select(typed.Length, completed.Length - typed.Length);
    }

    private void SetText(string text)
    {
        _isUpdating = true;
        Box.Text = text;
        _isUpdating = false;
    }

    private void OnBoxKeyDown(object sender, KeyEventArgs e)
    {
        // Typing again after an address was opened, without having left the box.
        if (!Omnibox.IsEditing && e.Key is not (Key.Enter or Key.Escape)) Omnibox.BeginEditing();
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        PlayTypingSound(key);
        switch (key)
        {
            case Key.Enter:
                // Always submit the exact current text in the box so fast typing never races with binding/completion.
                if (List.SelectedItem is null) Omnibox.Text = Box.Text;
                Omnibox.Submit(List.SelectedItem as Suggestion, inNewTab: Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));
                break;
            case Key.Escape when SuggestionPopup.IsOpen:
                Omnibox.Cancel();
                break;
            case Key.Escape:
                Window.FocusPage();
                break;
            case Key.Down or Key.Up when SuggestionPopup.IsOpen:
                MoveSelection(key == Key.Down ? 1 : -1);
                break;
            case Key.Tab when SuggestionPopup.IsOpen && Box.Text.StartsWith('@') && Omnibox.Suggestions is [{ Fill: { } fill }, ..]:
                Box.Text = fill;
                Box.CaretIndex = fill.Length;
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void PlayTypingSound(Key key)
    {
        if (DataContext is not BrowserWindowViewModel window) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;
        var isTypingKey = key is Key.Space or Key.Back or Key.Delete or Key.Enter or Key.Return
            or (>= Key.A and <= Key.Z) or (>= Key.D0 and <= Key.D9) or (>= Key.NumPad0 and <= Key.NumPad9)
            or (>= Key.Oem1 and <= Key.Oem102) or Key.Multiply or Key.Add or Key.Subtract or Key.Decimal or Key.Divide;
        if (!isTypingKey) return;
        var settings = window.Context.Settings;
        TypingSounds.Play(settings.Get(BrowserSettings.TypingSound), settings.Get(BrowserSettings.TypingSoundVolume), key);
    }

    private void MoveSelection(int step)
    {
        var count = List.Items.Count;
        List.SelectedIndex = List.SelectedIndex < 0 ? (step > 0 ? 0 : count - 1) : (List.SelectedIndex + step + count) % count;
        List.ScrollIntoView(List.SelectedItem);
        if (List.SelectedItem is Suggestion { Fill: { } fill })
        {
            SetText(fill);
            Box.CaretIndex = fill.Length;
        }
    }

    private void OnSuggestionPressed(object sender, MouseButtonEventArgs e)
    {
        var suggestion = (Suggestion)((FrameworkElement)sender).DataContext;
        e.Handled = true;
        if (suggestion.Fill?.StartsWith('@') == true)
        {
            Box.Text = suggestion.Fill;
            Box.CaretIndex = Box.Text.Length;
            return;
        }
        Omnibox.Submit(suggestion, inNewTab: Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }

    private void OnBoxMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = Box };
        Menus.Add(menu, "Cut", "\uE8C6", Box.Cut, "Ctrl+X", Box.SelectionLength > 0);
        Menus.Add(menu, "Copy", "\uE8C8", Box.Copy, "Ctrl+C", Box.SelectionLength > 0);
        Menus.Add(menu, "Paste", "\uE77F", Box.Paste, "Ctrl+V", Clipboard.ContainsText());
        var isAddress = Clipboard.ContainsText() && AddressParser.Parse(Clipboard.GetText()) is not null;
        Menus.Add(menu, isAddress ? "Paste and go" : "Paste and search", "\uE72A", Omnibox.PasteAndGo, "", Clipboard.ContainsText());
        Menus.Add(menu, "Select all", "", Box.SelectAll, "Ctrl+A");
        menu.IsOpen = true;
    }

    private void OnSiteClick(object sender, RoutedEventArgs e)
    {
        var tab = Window.ActiveTab;
        SiteSummary.Text = tab.Content switch
        {
            TabContent.Internal => "This is a page built into eWeb. Websites cannot open or read it.",
            TabContent.Problem => tab.ProblemMessage,
            _ when Omnibox.Display.IsSuspicious => "This address uses letters that look like those of another alphabet. It may be imitating a different site.",
            _ => tab.Security.Level switch
            {
                SecurityLevel.Secure => "The connection is encrypted and the site proved its identity with a valid certificate. That does not mean the site itself is trustworthy.",
                SecurityLevel.NotSecure => "The connection is not fully encrypted. Others on the network may read or change what you send here.",
                _ => "There is no connection information for this page.",
            },
        };
        Window.Site.Refresh();
        SitePopup.IsOpen = true;
        Motion.SlideIn(SitePanel, 0, -8, 150);
    }

    private void OnSiteLeave(object sender, RoutedEventArgs e) => SitePopup.IsOpen = false;
}

/// <summary>The opposite of ShowWhen.</summary>
public sealed class HideWhen : IValueConverter
{
    public static HideWhen Instance { get; } = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class HideWhenPresent : IValueConverter
{
    public static HideWhenPresent Instance { get; } = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is null or "" ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class ShowWhenPresent : IValueConverter
{
    public static ShowWhenPresent Instance { get; } = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is null or "" or 0 ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
