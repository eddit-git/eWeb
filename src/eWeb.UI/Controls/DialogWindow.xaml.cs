using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using eWeb.UI.Shell;
using eWeb.Vault;
using Microsoft.Win32;

namespace eWeb.UI.Controls;

public sealed partial class DialogWindow : Window
{
    private Func<string, Task<string?>>? _validate;

    public DialogWindow(string title, string message, string acceptLabel)
    {
        InitializeComponent();
        Title = Heading.Text = title;
        Message.Text = message;
        Message.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Accept.Content = acceptLabel;
        Input.Visibility = Visibility.Collapsed;
        Accept.SetResourceReference(StyleProperty, "AccentButton");
        Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w != this) ?? Application.Current.Windows.OfType<BrowserWindow>().FirstOrDefault(w => w.IsVisible);
        if (Owner is null) WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Loaded += (_, _) => Motion.SlideIn(Panel, 0, 12, 180);
    }

    public (string Name, string Password) Account => (Input.Text, Secret.Password);

    public string Text => Secret.Visibility == Visibility.Visible ? Secret.Password : Input.Text;

    public DialogWindow WithoutCancel()
    {
        Cancel.Visibility = Visibility.Collapsed;
        Accept.IsCancel = true;
        return this;
    }

    public DialogWindow AsDangerous()
    {
        Accept.SetResourceReference(StyleProperty, "DangerButton");
        // Enter must not be enough to destroy something.
        Accept.IsDefault = false;
        Cancel.IsDefault = true;
        Cancel.Focus();
        return this;
    }

    /// <summary>For a new password: shows its strength and has it typed twice.</summary>
    public DialogWindow WithRepetition()
    {
        Repetition.Visibility = Visibility.Visible;
        return this;
    }

    public DialogWindow WithInput(string initialText, Func<string, Task<string?>>? validate, bool isSecret = false)
    {
        _validate = validate;
        Control field = isSecret ? Secret : Input;
        field.Visibility = Visibility.Visible;
        Input.Text = initialText;
        Problem.Text = "";
        Input.SelectAll();
        Loaded += (_, _) => field.Focus();
        return this;
    }

    /// <summary>For a name and a password.</summary>
    public DialogWindow WithAccount()
    {
        Input.Visibility = Secret.Visibility = Visibility.Visible;
        Input.Tag = "Name";
        System.Windows.Automation.AutomationProperties.SetName(Input, "Name");
        Loaded += (_, _) => Input.Focus();
        return this;
    }

    private void OnInputChanged(object sender, TextChangedEventArgs e) => Problem.Text = "";

    private void OnSecretChanged(object sender, RoutedEventArgs e)
    {
        Problem.Text = "";
        if (Repetition.Visibility != Visibility.Visible) return;
        var strength = PasswordTools.Judge(Secret.Password);
        Strength.Text = strength.Advice.Length > 0 ? $"{strength.Label}. {strength.Advice}" : strength.Label;
    }

    private async void OnAccept(object sender, RoutedEventArgs e)
    {
        if (Repetition.Visibility == Visibility.Visible && Secret.Password != Repeated.Password) { Problem.Text = "The two passwords are different."; return; }
        // Checking a password takes a moment on purpose.
        Accept.IsEnabled = false;
        try
        {
            Problem.Text = _validate is null ? "" : await _validate(Text) ?? "";
            if (Problem.Text.Length == 0 && IsVisible) DialogResult = true;
        }
        finally { Accept.IsEnabled = true; }
        if (Secret.IsVisible) { Secret.SelectAll(); Secret.Focus(); }
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}

public sealed class Dialogs : IDialogs
{
    public bool Confirm(string title, string message, string acceptLabel, bool isDangerous = false)
    {
        var dialog = new DialogWindow(title, message, acceptLabel);
        return (isDangerous ? dialog.AsDangerous() : dialog).ShowDialog() == true;
    }

    public void Inform(string title, string message) => new DialogWindow(title, message, "OK").WithoutCancel().ShowDialog();

    public string? Ask(string title, string message, string initialText, string acceptLabel, Func<string, string?>? validate = null)
    {
        var dialog = new DialogWindow(title, message, acceptLabel).WithInput(initialText, validate is null ? null : text => Task.FromResult(validate(text)));
        return dialog.ShowDialog() == true ? dialog.Text : null;
    }

    public string? AskSecret(string title, string message, string acceptLabel, Func<string, Task<string?>> validate)
    {
        var dialog = new DialogWindow(title, message, acceptLabel).WithInput("", validate, isSecret: true);
        return dialog.ShowDialog() == true ? dialog.Text : null;
    }

    public (string Name, string Password)? AskAccount(string title, string message, string acceptLabel)
    {
        var dialog = new DialogWindow(title, message, acceptLabel).WithAccount();
        return dialog.ShowDialog() == true ? dialog.Account : null;
    }

    public string? ChooseSecret(string title, string message, string acceptLabel)
    {
        var dialog = new DialogWindow(title, message, acceptLabel).WithRepetition().WithInput("", text => Task.FromResult(
            text.Length < 8 ? "Use at least 8 characters." : PasswordTools.Judge(text).Score < 2 ? "This is too easy to guess. Several unrelated words work well." : null), isSecret: true);
        return dialog.ShowDialog() == true ? dialog.Text : null;
    }

    public string? OpenFile(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? OpenFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public string? SaveFile(string title, string name, string filter)
    {
        var dialog = new SaveFileDialog { Title = title, FileName = System.IO.Path.GetFileName(name), Filter = filter };
        if (System.IO.Path.GetDirectoryName(name) is { Length: > 0 } folder) dialog.InitialDirectory = folder;
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public nint Owner => (Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.Windows.OfType<BrowserWindow>().FirstOrDefault()) is { } window
        ? new WindowInteropHelper(window).Handle : 0;
}
