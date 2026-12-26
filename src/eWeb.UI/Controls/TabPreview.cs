using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>The card that appears when the pointer rests on a tab.</summary>
internal sealed class TabPreview
{
    private const double CardWidth = 280;

    private readonly Popup _popup = new() { AllowsTransparency = true, Focusable = false, IsHitTestVisible = false };
    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(550) };
    private readonly Image _picture = new() { Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Top };
    private readonly Border _pictureFrame = new() { Height = 158, ClipToBounds = true, Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxHeight = 38, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _address = new() { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };
    private readonly ItemsControl _facts = new() { Focusable = false, Margin = new Thickness(0, 4, 0, 0) };
    private FrameworkElement? _container;
    private TabViewModel? _tab;
    private BrowserWindowViewModel? _window;

    public TabPreview()
    {
        _delay.Tick += (_, _) => _ = ShowAsync();
        _address.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        _address.SetResourceReference(TextBlock.FontSizeProperty, "Font12");
        _pictureFrame.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
        _pictureFrame.Child = _picture;
        var line = new FrameworkElementFactory(typeof(TextBlock));
        line.SetBinding(TextBlock.TextProperty, new Binding());
        line.SetResourceReference(TextBlock.FontSizeProperty, "Font12");
        line.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        line.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 3, 0, 0));
        line.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        _facts.ItemTemplate = new DataTemplate { VisualTree = line };

        var card = new Border { Padding = new Thickness(12), Width = CardWidth, Child = new StackPanel { Children = { _pictureFrame, _title, _address, _facts } } };
        card.SetResourceReference(FrameworkElement.StyleProperty, "FloatingPanel");
        card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextBrush");
        _popup.Child = card;
    }

    public bool IsOpen => _popup.IsOpen;
    public IEnumerable<string> Facts => _facts.Items.Cast<string>();

    /// <summary>Shows the card unless the pointer moves on first.</summary>
    public void Expect(FrameworkElement container, TabViewModel tab, Orientation orientation, BrowserWindowViewModel window)
    {
        Hide();
        (_container, _tab, _window) = (container, tab, window);
        _popup.PlacementTarget = container;
        _popup.Placement = orientation == Orientation.Horizontal ? PlacementMode.Bottom : PlacementMode.Right;
        _delay.Start();
    }

    public void Hide()
    {
        _delay.Stop();
        _popup.IsOpen = false;
        if (_tab is not null) _tab.PropertyChanged -= OnTabChanged;
        _tab = null;
    }

    private async Task ShowAsync()
    {
        _delay.Stop();
        if (_tab is not { } tab || _window is not { } window || _container is not { IsVisible: true }) return;
        _title.Text = tab.Title;
        _address.Text = AddressDisplay.From(tab.Address, showFull: false) is var d ? d.Prefix + d.Host + d.Suffix : "";
        _address.Visibility = _address.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var hasPictures = window.Context.Settings.Get(BrowserSettings.TabPreviews);
        ShowPicture(hasPictures ? tab.Picture : null);
        _facts.ItemsSource = TabDetails.Describe(window, tab, []);
        _popup.IsOpen = true;
        Motion.FadeIn(_popup.Child, 120);
        tab.PropertyChanged += OnTabChanged;
        // A visible page has probably changed since its last picture.
        if (hasPictures && tab.IsShown) _ = tab.CaptureAsync();
        var processes = await window.Context.Engine.GetProcessesAsync();
        if (_tab == tab && _popup.IsOpen) _facts.ItemsSource = TabDetails.Describe(window, tab, processes);
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TabViewModel.Picture) && _tab is { } tab) ShowPicture(tab.Picture);
        else if (e.PropertyName == nameof(TabViewModel.Title)) _title.Text = _tab?.Title;
    }

    private void ShowPicture(ImageSource? picture)
    {
        _picture.Source = picture;
        _pictureFrame.Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
