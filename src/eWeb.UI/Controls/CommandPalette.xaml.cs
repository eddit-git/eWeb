using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

public sealed partial class CommandPalette : Popup
{
    public CommandPalette() => InitializeComponent();

    private PaletteViewModel Palette => ((BrowserWindowViewModel)DataContext).Palette;

    private CustomPopupPlacement[] Place(Size popup, Size target, Point offset) =>
        [new(new Point((target.Width - popup.Width) / 2, Math.Min(90, target.Height / 8)), PopupPrimaryAxis.None)];

    private void OnOpened(object? sender, EventArgs e)
    {
        PlacementTarget = (UIElement)Window.GetWindow(this)!.Content;
        Motion.SlideIn(Panel, 0, -14, 180);
        List.SelectedIndex = 0;
        // A popup only takes the keyboard once its own window exists.
        Dispatcher.BeginInvoke(() =>
        {
            Box.Focus();
            Box.CaretIndex = Box.Text.Length;
        }, DispatcherPriority.Input);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter: Palette.Run(List.SelectedItem as PaletteItem ?? Palette.Items.FirstOrDefault()); break;
            case Key.Escape: Palette.IsOpen = false; break;
            case Key.Down: Move(1); break;
            case Key.Up: Move(-1); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Move(int step)
    {
        if (List.Items.Count == 0) return;
        List.SelectedIndex = (Math.Max(0, List.SelectedIndex) + step + List.Items.Count) % List.Items.Count;
        List.ScrollIntoView(List.SelectedItem);
    }

    private void OnItemClick(object sender, MouseButtonEventArgs e)
    {
        Palette.Run((PaletteItem)((FrameworkElement)sender).DataContext);
        e.Handled = true;
    }
}
