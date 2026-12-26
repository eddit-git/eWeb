using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>Shows saved accounts and addresses below a field of the page. The page cannot see or move it.</summary>
public sealed partial class FillPopup : Popup
{
    /// <summary>A page could slide its field under a click that is already on its way.</summary>
    private static readonly TimeSpan Settling = TimeSpan.FromMilliseconds(350);

    private FillViewModel? _fill;
    private DateTime _openedAt;

    public FillPopup()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as FillViewModel);
    }

    /// <summary>The area in which pages are shown.</summary>
    public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(nameof(Target), typeof(FrameworkElement), typeof(FillPopup),
        new PropertyMetadata((popup, e) => ((FillPopup)popup).PlacementTarget = (UIElement)e.NewValue));

    public FrameworkElement Target { get => (FrameworkElement)GetValue(TargetProperty); set => SetValue(TargetProperty, value); }

    /// <summary>Handles keys pressed in the page while suggestions are shown.</summary>
    public bool TakeKey(Shortcut shortcut)
    {
        if (!IsOpen || _fill is null || _fill.HasKeyboard) return false;
        if (shortcut == new Shortcut(Key.Escape, ModifierKeys.None)) { _fill.Close(); return true; }
        if (shortcut != new Shortcut(Key.Down, ModifierKeys.None)) return false;
        _fill.HasKeyboard = true;
        List.SelectedIndex = 0;
        // The page is still handling this key and would take the focus back.
        Dispatcher.BeginInvoke(() => (List.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus(), DispatcherPriority.Input);
        return true;
    }

    private void Attach(FillViewModel? fill)
    {
        if (_fill is not null) _fill.PropertyChanged -= OnChanged;
        _fill = fill;
        if (fill is not null) fill.PropertyChanged += OnChanged;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FillViewModel.IsOpen)) return;
        if (_fill is { IsOpen: true, Field: { } field } && Window.GetWindow(Target)?.DataContext is BrowserWindowViewModel window)
        {
            var zoom = window.ActiveTab.Zoom;
            HorizontalOffset = Math.Clamp(field.X * zoom - 14, 0, Math.Max(0, Target.ActualWidth - 280));
            VerticalOffset = Math.Clamp((field.Y + field.Height) * zoom - 8, 0, Math.Max(0, Target.ActualHeight - 40));
            IsOpen = true;
            _openedAt = DateTime.UtcNow;
            Motion.SlideIn(Panel, 0, -6, 140);
        }
        else IsOpen = false;
    }

    private void OnPicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (DateTime.UtcNow - _openedAt >= Settling) Choose(((ListBoxItem)sender).DataContext);
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Choose(List.SelectedItem);
        else if (e.Key == Key.Escape)
        {
            _fill!.Close();
            (Window.GetWindow(Target)?.DataContext as BrowserWindowViewModel)?.FocusPage();
        }
        else return;
        e.Handled = true;
    }

    private void OnListLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_fill is { HasKeyboard: true } && !List.IsKeyboardFocusWithin) _fill.Close();
    }

    private void Choose(object? item)
    {
        if (item is FillSuggestion suggestion) _ = _fill!.ChooseAsync(suggestion);
    }
}