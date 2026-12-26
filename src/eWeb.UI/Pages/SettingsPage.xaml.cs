using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using eWeb.UI.Controls;

namespace eWeb.UI.Pages;

public sealed partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is SettingsViewModel old) old.PropertyChanged -= OnViewModelChanged;
            if (e.NewValue is SettingsViewModel current) current.PropertyChanged += OnViewModelChanged;
        };
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SettingsViewModel.SelectedCategory) || ((SettingsViewModel)sender!).SelectedCategory is null) return;
        Scroller.ScrollToTop();
        Motion.SlideIn(Body, 16, 0, 180);
    }

    // Text settings are stored when the field is left. Enter stores them at once.
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Enter && e.OriginalSource is TextBox box) BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.UpdateSource();
    }
}
