using System.Windows;
using System.Windows.Input;
using eWeb.Core;

namespace eWeb.UI.Controls;

/// <summary>Shows the popup or the options of an add-on. It is a window, because Chromium cannot draw inside a transparent popup.</summary>
public sealed partial class AddonWindow : Window
{
    // The limits Chrome has for popups.
    private const double MinSide = 25, MaxPopupWidth = 800, MaxPopupHeight = 600;

    private readonly IAddonView _view;
    private readonly bool _isOptions;
    private readonly Point _corner;
    private bool _isClosing;

    /// <param name="corner">Where the right upper corner of a popup belongs on the screen, in device-independent pixels.</param>
    public AddonWindow(IAddonView view, string name, bool isOptions, Window owner, Point corner)
    {
        InitializeComponent();
        (_view, _isOptions, _corner) = (view, isOptions, corner);
        Owner = owner;
        Title = Caption.Text = name;
        Host.Children.Add((UIElement)view.Element);
        (Width, Height) = isOptions ? (760, 620) : (340, 120);
        if (isOptions) WindowStartupLocation = WindowStartupLocation.CenterOwner;
        else
        {
            Header.Visibility = Visibility.Collapsed;
            Place();
            view.Measured += OnMeasured;
        }
        view.CloseRequested += (_, _) => Leave();
        Closing += (_, _) => _isClosing = true;
        Closed += (_, _) => view.Dispose();
    }

    /// <summary>A website the add-on wants to open.</summary>
    public event EventHandler<Uri>? LinkOpened { add => _view.LinkOpened += value; remove => _view.LinkOpened -= value; }

    /// <summary>A popup disappears as soon as something else is used.</summary>
    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!_isOptions) Dispatcher.BeginInvoke(Leave);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Leave();
    }

    private void Leave()
    {
        if (_isClosing) return;
        _isClosing = true;
        Owner = null;
        Close();
    }

    private void OnMeasured(object? sender, (double Width, double Height) size)
    {
        // Two more for the frame.
        Width = Math.Clamp(size.Width, MinSide, MaxPopupWidth) + 2;
        Height = Math.Clamp(size.Height, MinSide, MaxPopupHeight) + 2;
        Place();
    }

    private void Place() => (Left, Top) = (_corner.X - Width, _corner.Y);

    private void OnClose(object sender, RoutedEventArgs e) => Leave();

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
