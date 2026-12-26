using System.Windows;
using eWeb.Core;

namespace eWeb.UI.Shell;

/// <summary>Opens, finds and closes browser windows across all running profiles.</summary>
public interface IWindowManager
{
    IReadOnlyList<BrowserWindowViewModel> Windows { get; }
    IProfileManager Profiles { get; }
    IDialogs Dialogs { get; }
    Appearance Appearance { get; }

    /// <param name="state">Tabs and placement to restore, or null for a new window.</param>
    /// <param name="address">Opened in the only tab when <paramref name="state"/> is null.</param>
    void OpenWindow(ProfileContext context, bool isPrivate, SavedWindow? state = null, Uri? address = null);

    /// <summary>Moves a tab out of its window without reloading it.</summary>
    /// <param name="screenPosition">Where the pointer let go, in device pixels.</param>
    void MoveToNewWindow(TabViewModel tab, Point? screenPosition = null);

    /// <summary>Whether this is the window of its profile and privacy mode that was used last, so that news appears only once.</summary>
    bool IsFrontmost(BrowserWindowViewModel window);

    void Activate(BrowserWindowViewModel window);
    void Close(BrowserWindowViewModel window);

    /// <summary>Opens a window of another profile, starting that profile if it is not running.</summary>
    Task OpenProfileAsync(Profile profile);

    /// <summary>Opens a window whose profile is deleted when its last window closes.</summary>
    Task OpenTemporaryAsync(string name);

    /// <summary>Closes the profile's windows and permanently deletes its data.</summary>
    Task DeleteProfileAsync(Profile profile);

    /// <summary>Closes every window, keeping them all for the next start.</summary>
    Task ExitAsync();

    /// <summary>Closes eWeb and starts it again with the same tabs.</summary>
    /// <param name="inSafeMode">Without experiments, add-ons and graphics card, for one run.</param>
    Task RestartAsync(bool inSafeMode = false);

    /// <summary>Saves the open tabs shortly, so a crash loses at most a moment of work.</summary>
    void RequestSessionSave(ProfileContext context);

    /// <summary>The open, non-private windows of a profile as they would be restored.</summary>
    SessionState CaptureSession(ProfileContext context);
}

/// <summary>Questions eWeb asks in its own style.</summary>
public interface IDialogs
{
    bool Confirm(string title, string message, string acceptLabel, bool isDangerous = false);
    void Inform(string title, string message);

    /// <param name="validate">Returns what is wrong with the text, or null if it can be accepted.</param>
    /// <returns>The entered text, or null if cancelled.</returns>
    string? Ask(string title, string message, string initialText, string acceptLabel, Func<string, string?>? validate = null);

    /// <summary>Like <see cref="Ask"/>, with hidden characters.</summary>
    string? AskSecret(string title, string message, string acceptLabel, Func<string, Task<string?>> validate);

    /// <summary>Asks for a name and a password together.</summary>
    /// <returns>Null if cancelled.</returns>
    (string Name, string Password)? AskAccount(string title, string message, string acceptLabel);

    /// <summary>Lets the user choose a password, typed twice, and shows how strong it is.</summary>
    string? ChooseSecret(string title, string message, string acceptLabel);

    /// <param name="filter">Such as "CSV files|*.csv".</param>
    string? OpenFile(string title, string filter);

    string? OpenFolder(string title);

    string? SaveFile(string title, string name, string filter);

    /// <summary>The window that questions belong to.</summary>
    nint Owner { get; }
}

/// <summary>Starts and stops everything that belongs to one profile.</summary>
public interface IProfileContextFactory
{
    /// <exception cref="EngineStartException">The browser engine could not start.</exception>
    Task<ProfileContext> OpenAsync(Profile profile);

    /// <summary>Stops the profile's engine and storage. Deletes a temporary profile.</summary>
    Task CloseAsync(ProfileContext context);
}
