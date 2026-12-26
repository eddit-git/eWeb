using System.Globalization;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Controls;
using eWeb.UI.Shell;
using eWeb.Vault;

namespace eWeb.UI.Pages;

/// <param name="Warning">Such as "Weak" or "Used for 3 accounts", or empty.</param>
public sealed record VaultRow(object Item, string Glyph, string Title, string Detail, string Warning)
{
    public bool IsCredential => Item is Credential;
    public bool IsExclusion => Item is string;
    public bool CanEdit => !IsExclusion;
}

/// <summary>What the user is typing into the editor. Nothing is stored before Save.</summary>
public abstract partial class VaultDraft : ObservableObject
{
    public abstract string Heading { get; }
    [ObservableProperty] public partial string Error { get; set; } = "";

    /// <returns>The finished item, or null with <see cref="Error"/> set.</returns>
    public abstract object? Build();

    protected object? Refuse(string error)
    {
        Error = error;
        return null;
    }
}

public sealed partial class CredentialDraft(Credential? original, ISettingsService settings) : VaultDraft
{
    public override string Heading => original is null ? "New password" : "Edit password";
    [ObservableProperty] public partial string Site { get; set; } = original?.Origin ?? "";
    [ObservableProperty] public partial string UserName { get; set; } = original?.UserName ?? "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Strength))] public partial string Password { get; set; } = original?.Password ?? "";
    [ObservableProperty] public partial string Note { get; set; } = original?.Note ?? "";
    [ObservableProperty] public partial bool SignsIn { get; set; } = original?.SignsIn ?? false;

    public string Strength => PasswordTools.Judge(Password, UserName) is { Label.Length: > 0 } s ? s.Advice.Length > 0 ? $"{s.Label}. {s.Advice}" : s.Label : "";

    [RelayCommand] private void Generate() => Password = PasswordTools.Generate(PasswordRecipe.From(settings));

    public override object? Build()
    {
        if (SiteOrigin.Parse(Site.Trim()) is not { } origin) return Refuse("Enter the address of the site, such as example.com.");
        if (Password.Length == 0) return Refuse("Enter a password.");
        var now = DateTimeOffset.UtcNow;
        return original is null
            ? new Credential(Guid.NewGuid(), origin, UserName.Trim(), Password, Note.Trim(), now, SignsIn: SignsIn)
            : original with { Origin = origin, UserName = UserName.Trim(), Password = Password, Note = Note.Trim(), SignsIn = SignsIn, ChangedAt = Password == original.Password ? original.ChangedAt : now };
    }
}

public sealed partial class IdentityDraft(Identity? original) : VaultDraft
{
    public override string Heading => original is null ? "New address" : "Edit address";

    /// <summary>The fields in the order in which people write an address.</summary>
    public IReadOnlyList<DraftField> Fields { get; } =
    [
        new("Name of this entry, such as Home", original?.Label), new("First name", original?.FirstName), new("Last name", original?.LastName), new("Company", original?.Company),
        new("Email", original?.Email), new("Phone", original?.Phone), new("Street and number", original?.Street), new("Second address line", original?.Street2),
        new("City", original?.City), new("State or region", original?.Region), new("Postal code", original?.PostalCode), new("Country code, such as PL", original?.Country),
    ];

    public override object? Build()
    {
        var v = Fields.Select(f => f.Value.Trim()).ToArray();
        if (v.Skip(1).All(t => t.Length == 0)) return Refuse("Fill in at least one field.");
        var country = v[11].ToUpperInvariant();
        if (country.Length > 0 && (country.Length != 2 || !country.All(char.IsAsciiLetter))) return Refuse("Enter the country as two letters, such as PL or US.");
        return new Identity(original?.Id ?? Guid.NewGuid(), v[0].Length > 0 ? v[0] : "Address")
        {
            FirstName = v[1], LastName = v[2], Company = v[3], Email = v[4], Phone = v[5], Street = v[6], Street2 = v[7], City = v[8], Region = v[9], PostalCode = v[10], Country = country,
        };
    }
}

public sealed partial class DraftField(string label, string? value) : ObservableObject
{
    public string Label { get; } = label;
    [ObservableProperty] public partial string Value { get; set; } = value ?? "";
}

public sealed partial class CardDraft(PaymentCard? original) : VaultDraft
{
    public override string Heading => original is null ? "New payment card" : "Edit payment card";
    [ObservableProperty] public partial string Label { get; set; } = original?.Label ?? "";
    [ObservableProperty] public partial string Holder { get; set; } = original?.Holder ?? "";
    [ObservableProperty] public partial string Number { get; set; } = original?.Number ?? "";
    [ObservableProperty] public partial string Expiry { get; set; } = original is null ? "" : $"{original.Month:00}/{original.Year % 100:00}";

    public override object? Build()
    {
        var digits = string.Concat(Number.Where(c => c is not (' ' or '-')));
        if (!PasswordTools.IsCardNumber(digits)) return Refuse("This card number is not valid. Check the digits.");
        var parts = Expiry.Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var month) || month is < 1 or > 12
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var year) || parts[1].Length is not (2 or 4)) return Refuse("Enter the expiry date as month/year, such as 05/29.");
        return new PaymentCard(original?.Id ?? Guid.NewGuid(), Label.Trim().Length > 0 ? Label.Trim() : "Card", Holder.Trim(), digits, month, year < 100 ? 2000 + year : year);
    }
}

/// <summary>eweb://passwords: everything in eWeb Vault.</summary>
public sealed partial class VaultViewModel : ObservableObject, IDisposable
{
    public const string Passwords = "Passwords", Addresses = "Addresses", Cards = "Payment cards", Excluded = "Never saved";
    private const int MaxFileBytes = 50 * 1024 * 1024;

    private readonly TabViewModel _tab;
    private readonly ProfileContext _context;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly CancellationTokenSource _closed = new();
    private readonly Dictionary<Guid, int> _leaks = [];
    private Dictionary<Guid, (string Password, int Score)> _scores = [];

    public VaultViewModel(TabViewModel tab)
    {
        _tab = tab;
        _context = tab.Context;
        _context.Vault.Changed += OnVaultChanged;
        Refresh();
    }

    public IReadOnlyList<string> Sections { get; } = [Passwords, Addresses, Cards, Excluded];

    [ObservableProperty] public partial string Section { get; set; } = Passwords;
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial bool OnlyProblems { get; set; }
    [ObservableProperty] public partial IReadOnlyList<VaultRow> Rows { get; private set; } = [];
    [ObservableProperty] public partial string Health { get; private set; } = "";
    [ObservableProperty] public partial string Message { get; private set; } = "";
    [ObservableProperty] public partial VaultDraft? Draft { get; private set; }
    [ObservableProperty] public partial bool IsBusy { get; private set; }

    public bool IsLocked => _context.Vault.IsLocked;
    public string Problem => _context.Vault.Problem;
    public bool IsOpen => !IsLocked && Problem.Length == 0;
    public bool HasMasterPassword => _context.Vault.HasMasterPassword;
    public bool CanLock => IsOpen && HasMasterPassword;
    public bool IsPasswords => Section == Passwords;
    public bool CanAdd => Section != Excluded;
    public bool CanCheckLeaks => _context.Settings.Get(BrowserSettings.BreachChecks);
    public string MasterPasswordLabel => HasMasterPassword ? "Change master password" : "Set master password";
    public string Protection => HasMasterPassword ? "Encrypted with your master password and your Windows account."
        : "Encrypted with your Windows account. Programs you run can ask Windows to open it, so a master password protects it better.";
    public string EmptyText => Rows.Count > 0 ? "" : Query.Trim().Length > 0 || OnlyProblems ? "Nothing found." : Section switch
    {
        Passwords => "No passwords yet. eWeb offers to save one when you sign in to a site.",
        Addresses => "No addresses yet. Add one to fill in forms with a click.",
        Cards => "No payment cards yet. Security codes are never stored.",
        _ => "No sites. Choose “Never for this site” when eWeb offers to save a password.",
    };

    private IDialogs Dialogs => _tab.Owner!.Shell.Dialogs;

    public void Dispose()
    {
        _context.Vault.Changed -= OnVaultChanged;
        _closed.Cancel();
        _closed.Dispose();
    }

    [RelayCommand] private void Unlock() => _context.Identification.Unlock();
    [RelayCommand] private void OpenSettings() => _tab.Owner?.OpenSettings(BrowserSettings.SavePasswords);

    [RelayCommand]
    private void Lock()
    {
        _context.Vault.Lock();
        _context.Identification.Forget();
    }

    [RelayCommand]
    private void Add() => Draft = Section switch { Addresses => new IdentityDraft(null), Cards => new CardDraft(null), _ => new CredentialDraft(null, _context.Settings) };

    [RelayCommand]
    private async Task Edit(VaultRow row)
    {
        if (row.Item is not Identity && !await _context.Identification.ConfirmAsync(row.Item is PaymentCard ? "show a payment card" : "show a password")) return;
        Draft = row.Item switch { Credential c => new CredentialDraft(c, _context.Settings), Identity i => new IdentityDraft(i), PaymentCard p => new CardDraft(p), _ => null };
    }

    [RelayCommand] private void Cancel() => Draft = null;

    [RelayCommand]
    private async Task Save()
    {
        if (Draft?.Build() is not { } item) return;
        if (IsLocked) { Draft.Error = "The vault has locked itself. Unlock it and save again."; return; }
        await _context.Vault.SaveAsync(item);
        Draft = null;
    }

    [RelayCommand]
    private async Task Copy(VaultRow row)
    {
        if (row.Item is not Credential credential || !await _context.Identification.ConfirmAsync("copy a password")) return;
        var seconds = _context.Settings.Get(BrowserSettings.ClipboardSeconds);
        Message = !SecretClipboard.Copy(credential.Password, seconds) ? "Another program is using the clipboard. Try again."
            : seconds > 0 ? $"Copied. eWeb clears the clipboard after {seconds} seconds." : "Copied.";
    }

    [RelayCommand]
    private void OpenSite(VaultRow row)
    {
        if (row.Item is Credential credential) _tab.Owner?.NewTab(new Uri(credential.Origin));
    }

    [RelayCommand]
    private async Task Delete(VaultRow row)
    {
        if (row.Item is string origin) { await _context.Vault.SetExcludedAsync(origin, false); return; }
        if (!Dialogs.Confirm($"Delete {row.Title}?", "It will be permanently deleted from eWeb Vault. Your account on the site itself does not change.", "Delete", isDangerous: true)) return;
        await _context.Vault.DeleteAsync(row.Item switch { Credential c => c.Id, Identity i => i.Id, _ => ((PaymentCard)row.Item).Id });
        Draft = null;
    }

    [RelayCommand]
    private async Task SetMasterPassword()
    {
        if (HasMasterPassword && !await _context.Identification.ConfirmAsync("change the master password", isFresh: true)) return;
        if (Dialogs.ChooseSecret("Choose a master password", "eWeb asks for it after every start and after a break. It cannot be recovered: if you forget it, the saved passwords are lost.", "Use this password") is not { } password) return;
        await _context.Vault.SetMasterPasswordAsync(password);
        Message = "The master password is set.";
    }

    [RelayCommand]
    private async Task RemoveMasterPassword()
    {
        if (!await _context.Identification.ConfirmAsync("remove the master password", isFresh: true)) return;
        await _context.Vault.SetMasterPasswordAsync(null);
        Message = "The master password is removed. The vault is now protected by your Windows account.";
    }

    [RelayCommand]
    private async Task Erase()
    {
        if (!Dialogs.Confirm("Delete everything in eWeb Vault?", "All saved passwords, addresses and cards of this profile will be permanently deleted. This cannot be undone.", "Delete everything", isDangerous: true)) return;
        await _context.Vault.EraseAsync();
        Message = "The vault is empty.";
    }

    [RelayCommand]
    private Task Import() => WithFileAsync(async () =>
    {
        if (Dialogs.OpenFile("Import passwords", "CSV files|*.csv|All files|*.*") is not { } path) return;
        var found = CredentialCsv.Read(await ReadTextAsync(path), DateTimeOffset.UtcNow, out var skipped);
        var known = _context.Vault.Credentials.Select(KeyOf).ToHashSet();
        var added = found.Where(c => known.Add(KeyOf(c))).ToList();
        if (added.Count > 0) await _context.Vault.SaveAsync(added);
        Message = $"{Count(added.Count, "password")} imported."
            + (found.Count > added.Count ? $" {Count(found.Count - added.Count, "account")} already in the vault kept the password stored here." : "")
            + (skipped > 0 ? $" {Count(skipped, "line")} without a website or password left out." : "")
            + " Anyone can read the CSV file, so delete it now.";
    });

    [RelayCommand]
    private Task Export() => WithFileAsync(async () =>
    {
        if (!Dialogs.Confirm("Export passwords without encryption?", "Anyone who gets the file can read every password in it. Use an encrypted backup unless another program needs this file.", "Export", isDangerous: true)
            || !await _context.Identification.ConfirmAsync("export all passwords", isFresh: true)
            || Dialogs.SaveFile("Export passwords", "eWeb passwords.csv", "CSV files|*.csv") is not { } path) return;
        await File.WriteAllTextAsync(path, CredentialCsv.Write(_context.Vault.Credentials));
        Message = $"{Count(_context.Vault.Credentials.Count, "password")} exported without encryption. Delete the file when you no longer need it.";
    });

    [RelayCommand]
    private Task Backup() => WithFileAsync(async () =>
    {
        if (!await _context.Identification.ConfirmAsync("back up the vault", isFresh: true)
            || Dialogs.ChooseSecret("Choose a password for the backup", "You need it to restore the backup, on this PC or another one.", "Continue") is not { } password
            || Dialogs.SaveFile("Save the backup", "eWeb Vault.ewebvault", "eWeb Vault backup|*.ewebvault") is not { } path) return;
        var content = VaultContent.From(_context.Vault);
        await File.WriteAllBytesAsync(path, await Task.Run(() => VaultBackup.Write(content, password)));
        Message = "The encrypted backup is saved.";
    });

    [RelayCommand]
    private Task Restore() => WithFileAsync(async () =>
    {
        if (Dialogs.OpenFile("Restore a backup", "eWeb Vault backup|*.ewebvault|All files|*.*") is not { } path) return;
        var file = await ReadAsync(path);
        VaultContent? content = null;
        FormatException? damage = null;
        if (Dialogs.AskSecret("Restore a backup", "Enter the password of the backup.", "Restore", async password =>
            {
                try { content = await Task.Run(() => VaultBackup.Read(file, password)); }
                // Shown on the page, since another password would not help.
                catch (FormatException ex) { damage = ex; return null; }
                return content is null ? "That is not the password of this backup." : null;
            }) is null) return;
        if (damage is not null) throw damage;

        var items = content!.MissingFrom(_context.Vault);
        if (items.Count > 0) await _context.Vault.SaveAsync(items);
        Message = items.Count == 0 ? "Everything in the backup is already in the vault." : $"{Count(items.Count, "entry", "entries")} restored.";
    });

    [RelayCommand]
    private async Task CheckLeaks()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var groups = _context.Vault.Credentials.GroupBy(c => c.Password).ToList();
            var leaked = 0;
            foreach (var group in groups)
            {
                var count = await _context.Breaches.CountAsync(group.Key, _closed.Token);
                foreach (var credential in group) _leaks[credential.Id] = count;
                if (count > 0) leaked += group.Count();
            }
            Message = leaked == 0 ? "None of your passwords appears in the known leaks." : $"{Count(leaked, "account")} with a password from a known leak. Change {(leaked == 1 ? "it" : "them")} on the site itself.";
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { Message = "haveibeenpwned.com could not be reached, so not every password was checked."; }
        finally { IsBusy = false; }
        Refresh();
    }

    partial void OnSectionChanged(string value)
    {
        Draft = null;
        Refresh();
    }

    partial void OnQueryChanged(string value) => Refresh();
    partial void OnOnlyProblemsChanged(bool value) => Refresh();

    private void OnVaultChanged(object? sender, EventArgs e)
    {
        if (_ui is null) Refresh();
        else _ui.Post(_ => { if (!_closed.IsCancellationRequested) Refresh(); }, null);
    }

    private void Refresh()
    {
        // Keeps plain text off the screen once the vault is locked.
        if (IsLocked) Draft = null;
        var vault = _context.Vault;
        var query = Query.Trim();
        var reused = vault.Credentials.GroupBy(c => c.Password).Where(g => g.Select(c => c.Origin).Distinct().Count() > 1).ToDictionary(g => g.Key, g => g.Count());
        IEnumerable<VaultRow> rows = Section switch
        {
            Passwords => vault.Credentials.OrderBy(c => SiteOrigin.Display(c.Origin), StringComparer.OrdinalIgnoreCase).ThenBy(c => c.UserName, StringComparer.OrdinalIgnoreCase)
                .Select(c => new VaultRow(c, "\uE8D7", SiteOrigin.Display(c.Origin), c.UserName.Length > 0 ? c.UserName : "No user name", WarningOf(c, reused))),
            Addresses => vault.Identities.OrderBy(i => i.Label, StringComparer.OrdinalIgnoreCase)
                .Select(i => new VaultRow(i, "\uE779", i.Label, string.Join(", ", new[] { $"{i.FirstName} {i.LastName}".Trim(), i.Street, i.City, i.Email }.Where(t => t.Length > 0)), "")),
            Cards => vault.Cards.OrderBy(p => p.Label, StringComparer.OrdinalIgnoreCase)
                .Select(p => new VaultRow(p, "\uE8C7", p.Label, $"•••• {p.LastDigits}, valid until {p.Month:00}/{p.Year % 100:00}", "")),
            _ => vault.ExcludedOrigins.Order(StringComparer.Ordinal).Select(o => new VaultRow(o, "\uE733", SiteOrigin.Display(o), "eWeb never offers to save a password here", "")),
        };
        Rows = [.. rows.Where(r => (!OnlyProblems || !IsPasswords || r.Warning.Length > 0)
            && (query.Length == 0 || r.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) || r.Detail.Contains(query, StringComparison.CurrentCultureIgnoreCase)))];

        var problems = vault.Credentials.Count(c => WarningOf(c, reused).Length > 0);
        Health = vault.Credentials.Count == 0 ? "" : problems == 0 ? Count(vault.Credentials.Count, "password") : $"{Count(vault.Credentials.Count, "password")}, {problems} to improve";
        foreach (var name in new[] { nameof(IsLocked), nameof(Problem), nameof(IsOpen), nameof(HasMasterPassword), nameof(CanLock), nameof(IsPasswords), nameof(CanAdd), nameof(MasterPasswordLabel), nameof(Protection), nameof(EmptyText), nameof(CanCheckLeaks) })
            OnPropertyChanged(name);
        if (vault.Credentials.Any(c => !_scores.TryGetValue(c.Id, out var known) || known.Password != c.Password)) _ = JudgeAsync(vault.Credentials);
    }

    /// <summary>Judging takes a moment per password, so the list does not wait for it.</summary>
    private async Task JudgeAsync(IReadOnlyList<Credential> credentials)
    {
        var known = _scores;
        var scores = await Task.Run(() => credentials.ToDictionary(c => c.Id, c => known.TryGetValue(c.Id, out var old) && old.Password == c.Password ? old : (c.Password, PasswordTools.Judge(c.Password, c.UserName).Score)));
        if (_closed.IsCancellationRequested || IsLocked) return;
        _scores = scores;
        // Not when something changed meanwhile, because that started another round.
        if (ReferenceEquals(credentials, _context.Vault.Credentials) || credentials.SequenceEqual(_context.Vault.Credentials)) Refresh();
    }

    private string WarningOf(Credential credential, Dictionary<string, int> reused) => string.Join(", ", new[]
    {
        _leaks.GetValueOrDefault(credential.Id) > 0 ? "found in a leak" : "",
        _scores.TryGetValue(credential.Id, out var known) && known.Password == credential.Password && known.Score < 2 ? "weak" : "",
        reused.TryGetValue(credential.Password, out var count) ? $"used for {count} accounts" : "",
    }.Where(t => t.Length > 0));

    private async Task WithFileAsync(Func<Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await work(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { Message = ex.Message; }
        finally { IsBusy = false; }
    }

    private static async Task<byte[]> ReadAsync(string path) =>
        new FileInfo(path).Length <= MaxFileBytes ? await File.ReadAllBytesAsync(path) : throw new FormatException("This file is too large.");

    private static async Task<string> ReadTextAsync(string path)
    {
        using var reader = new StreamReader(new MemoryStream(await ReadAsync(path)));
        return await reader.ReadToEndAsync();
    }

    private static (string, string) KeyOf(Credential credential) => (credential.Origin, credential.UserName.ToUpperInvariant());
    private static string Count(int count, string one, string? many = null) => count == 1 ? $"1 {one}" : $"{count:N0} {many ?? one + "s"}";
}
