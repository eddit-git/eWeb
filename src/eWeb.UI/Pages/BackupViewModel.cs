using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Backup;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>A part of a backup that can be ticked.</summary>
public sealed partial class BackupPartRow(BackupParts part, string name, string description) : ObservableObject
{
    public BackupParts Part { get; } = part;
    public string Name { get; } = name;
    public string Description { get; } = description;
    [ObservableProperty] public partial bool IsChosen { get; set; } = true;

    public static IReadOnlyList<BackupPartRow> CreateAll() =>
    [
        new(BackupParts.Settings, "Settings and themes", "Also window layout, start page, shortcuts, search engines and rules for tab groups"),
        new(BackupParts.Sites, "Websites and eWeb Shield", "Filter lists, own rules, permissions, cookie rules and looks of sites"),
        new(BackupParts.Bookmarks, "Bookmarks and reading list", "With folders, tags and saved articles"),
        new(BackupParts.Workspaces, "Workspaces and sessions", "With open tabs, saved sessions and collections"),
        new(BackupParts.History, "History", "With the list of downloads"),
        new(BackupParts.Notes, "Notes", "From the side bar"),
        new(BackupParts.Vault, "Passwords, addresses and cards", "From eWeb Vault"),
    ];
}

public sealed record BackupRow(BackupInfo Info)
{
    public string Title => Info.MadeAt.LocalDateTime.ToString("f", System.Globalization.CultureInfo.CurrentCulture);
    public string Text => string.Join("  ·  ", new[]
    {
        Info.Kind switch { BackupKind.Automatic => "Automatic", BackupKind.Safety => "Made before restoring", _ => "Made by you" },
        Info.ProfileName, SiteDataRow.FormatSize(Info.Size), Info.IsEncrypted ? "With password" : "",
        Info.Parts == BackupParts.All ? "Everything" : string.Join(", ", BackupPartRow.CreateAll().Where(p => Info.Parts.HasFlag(p.Part)).Select(p => p.Name)),
    }.Where(t => t.Length > 0));
}

/// <summary>eweb://backup</summary>
public sealed partial class BackupViewModel : ObservableObject, IDisposable
{
    private const string Filter = "eWeb backup|*.ewebbackup";

    private readonly TabViewModel _tab;
    private readonly IBackupService _backups;
    private readonly IWindowManager _shell;
    private OpenBackup? _open;

    public BackupViewModel(TabViewModel tab)
    {
        (_tab, _backups) = (tab, tab.Context.Backups);
        _shell = tab.Owner?.Shell ?? throw new InvalidOperationException("The backup page needs a window.");
        Items = [.. BrowserSettings.All.Where(s => s.Category == BrowserSettings.Backup).Select(s => new SettingItem(s, tab.Context, _shell.Dialogs))];
        _backups.Changed += OnChanged;
        _ = RefreshAsync();
    }

    public IReadOnlyList<BackupPartRow> Parts { get; } = BackupPartRow.CreateAll();
    public IReadOnlyList<SettingItem> Items { get; }

    [ObservableProperty] public partial IReadOnlyList<BackupRow> Backups { get; private set; } = [];
    [ObservableProperty] public partial bool HasNone { get; private set; }
    [ObservableProperty] public partial bool UsesPassword { get; set; } = true;
    [ObservableProperty] public partial string Message { get; private set; } = "";
    [ObservableProperty] public partial string Error { get; private set; } = "";
    [ObservableProperty] public partial string Problem { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand), nameof(OpenFileCommand), nameof(OpenCommand), nameof(RestoreCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>The parts of the backup that is open for restoring, or null.</summary>
    [ObservableProperty] public partial IReadOnlyList<BackupPartRow>? Restorable { get; private set; }
    [ObservableProperty] public partial string RestoreTitle { get; private set; } = "";

    public void Dispose()
    {
        _backups.Changed -= OnChanged;
        CancelRestore();
    }

    private bool IsIdle => !IsBusy;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task CreateAsync() => WorkAsync(async () =>
    {
        var parts = Sum(Parts);
        if (parts == BackupParts.None) { Error = "Choose at least one part."; return; }
        string? password = null;
        if (UsesPassword)
        {
            // The vault is readable for whoever knows the password of the file.
            if (parts.HasFlag(BackupParts.Vault) && !await _tab.Context.Identification.ConfirmAsync("back up the vault", isFresh: true)) return;
            password = _shell.Dialogs.ChooseSecret("Choose a password for the backup", "You need it to restore the backup, on this PC or another one. Nobody can recover it.", "Continue");
            if (password is null) return;
        }
        else if (!_shell.Dialogs.Confirm("Back up without a password?", "Anyone who gets the file can read it, for example your history and notes. Passwords in it stay encrypted and can only be restored with this Windows account.", "Continue")) return;
        if (_shell.Dialogs.SaveFile("Save the backup", $"eWeb {DateTime.Now:yyyy-MM-dd}.ewebbackup", Filter) is not { } path) return;
        var info = await _backups.CreateAsync(path, parts, password);
        Message = $"The backup is saved and was read back without errors ({SiteDataRow.FormatSize(info.Size)}).";
    });

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task OpenFileAsync()
    {
        if (_shell.Dialogs.OpenFile("Open a backup", Filter + "|All files|*.*") is { } path) await WorkAsync(() => OpenNowAsync(path));
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task OpenAsync(BackupRow row) => WorkAsync(() => OpenNowAsync(row.Info.Path));

    private async Task OpenNowAsync(string path)
    {
        CancelRestore();
        var info = await _backups.InspectAsync(path);
        OpenBackup? backup = null;
        if (!info.IsEncrypted) backup = await _backups.OpenAsync(path, null);
        else
        {
            BackupException? problem = null;
            if (_shell.Dialogs.AskSecret("Open the backup", "Enter the password of the backup.", "Open", async password =>
                {
                    try { backup = await _backups.OpenAsync(path, password); }
                    // Shown on the page, since another password would not help.
                    catch (BackupException ex) { problem = ex; return null; }
                    return backup is null ? "That is not the password of this backup, or the file was changed." : null;
                }) is null) return;
            if (problem is not null) throw problem;
        }
        if (backup is null) return;
        _open = backup;
        RestoreTitle = $"{info.ProfileName}, {info.MadeAt.LocalDateTime.ToString("f", System.Globalization.CultureInfo.CurrentCulture)}, made with eWeb {info.Version}";
        Restorable = [.. BackupPartRow.CreateAll().Where(p => backup.Counts.ContainsKey(p.Part)).Select(p => new BackupPartRow(p.Part, p.Name, Describe(p.Part, backup.Counts[p.Part])))];
    }

    private static string Describe(BackupParts part, int count)
    {
        var number = count == 0 ? "Nothing stored" : count == 1 ? "1 entry" : $"{count:N0} entries";
        return part == BackupParts.Vault ? $"{number}. Added to your vault. Nothing in it is deleted, and the newer password of an account stays." : $"{number}. Replaces what is here now.";
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task RestoreAsync() => WorkAsync(async () =>
    {
        if (_open is not { } backup || Restorable is not { } rows) return;
        var parts = Sum(rows);
        if (parts == BackupParts.None) { Error = "Choose at least one part."; return; }
        if (parts.HasFlag(BackupParts.Vault))
        {
            if (backup.StoredVault is { Problem.Length: > 0 }) { Error = "The passwords in this backup belong to another Windows account, so they cannot be opened here. Leave them out. A backup with a password does not have this limit."; return; }
            if (!_tab.Context.Identification.Unlock()) return;
            if (backup.StoredVault is { IsLocked: true } stored && _shell.Dialogs.AskSecret("Unlock the vault in the backup", "Enter the master password from when the backup was made.", "Unlock", async text => await stored.UnlockAsync(text) ? null : "That is not the master password.") is null) return;
        }
        var restarts = (parts & ~BackupParts.Vault) != BackupParts.None;
        if (!_shell.Dialogs.Confirm("Restore the chosen parts?", "eWeb first makes a backup of what is here now." + (restarts ? " Then it restarts, and the chosen parts are replaced." : ""), restarts ? "Restore and restart" : "Restore")) return;
        var needsRestart = await _backups.RestoreAsync(backup, parts);
        (_open, Restorable) = (null, null);
        if (needsRestart) await _shell.RestartAsync();
        else Message = "The passwords, addresses and cards were added to your vault.";
    });

    [RelayCommand]
    private void CancelRestore()
    {
        _open?.Dispose();
        (_open, Restorable) = (null, null);
    }

    [RelayCommand]
    private void Show(BackupRow row) => Error = ShellFiles.Reveal(row.Info.Path) ?? "";

    [RelayCommand]
    private Task DeleteAsync(BackupRow row) => WorkAsync(async () =>
    {
        if (_shell.Dialogs.Confirm("Delete this backup?", $"{row.Title}\n\nThe file cannot be brought back.", "Delete", isDangerous: true)) await _backups.DeleteAsync(row.Info);
    });

    private async Task WorkAsync(Func<Task> action)
    {
        if (IsBusy) return;
        (IsBusy, Message, Error) = (true, "", "");
        try { await action(); }
        catch (BackupException ex) { Error = ex.Message; }
        finally { IsBusy = false; }
    }

    private static BackupParts Sum(IEnumerable<BackupPartRow> rows) => rows.Where(r => r.IsChosen).Aggregate(BackupParts.None, (sum, r) => sum | r.Part);

    private void OnChanged(object? sender, EventArgs e)
    {
        if (Application.Current is { } app) app.Dispatcher.BeginInvoke(() => _ = RefreshAsync());
        else _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        Problem = _backups.Problem is { Length: > 0 } problem ? "The last automatic backup failed. " + problem : "";
        try { Backups = [.. (await _backups.ListAsync()).Select(b => new BackupRow(b))]; }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { (Backups, Problem) = ([], "The folder for backups cannot be opened."); }
        HasNone = Backups.Count == 0;
    }
}