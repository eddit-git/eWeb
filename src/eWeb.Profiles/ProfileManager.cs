using System.Text.Json;
using eWeb.Core;

namespace eWeb.Profiles;

public sealed class ProfileManager : IProfileManager
{
    private const string DefaultId = "default";
    private const string TemporaryPrefix = "temp-";

    private readonly AppPaths _paths;
    private readonly List<Profile> _profiles;
    private string _currentId;

    public ProfileManager(AppPaths paths)
    {
        _paths = paths;
        var stored = Load(paths.ProfileList);
        _profiles = [.. stored?.Profiles ?? []];
        if (_profiles.Count == 0) _profiles.Add(new Profile(DefaultId, "Personal", "#1E90FF"));
        _currentId = _profiles.Any(p => p.Id == stored?.CurrentId) ? stored!.CurrentId : _profiles[0].Id;
        DeleteAbandonedTemporaryProfiles();
    }

    public event EventHandler? Changed;

    public IReadOnlyList<Profile> Profiles => _profiles;
    public Profile Current => _profiles.First(p => p.Id == _currentId);

    public Profile Create(string name, string color)
    {
        var profile = new Profile(Guid.NewGuid().ToString("N"), RequireName(name), color);
        _profiles.Add(profile);
        Save();
        return profile;
    }

    /// <summary>Temporary profiles are never listed or saved, so nothing records that they existed.</summary>
    public Profile CreateTemporary(string name) => new(TemporaryPrefix + Guid.NewGuid().ToString("N"), RequireName(name), "#94A7BF", IsTemporary: true);

    public void Update(Profile profile)
    {
        RequireName(profile.Name);
        _profiles[IndexOf(profile)] = profile;
        Save();
    }

    public void SetCurrent(Profile profile)
    {
        _ = IndexOf(profile);
        _currentId = profile.Id;
        Save();
    }

    public void Delete(Profile profile)
    {
        if (!profile.IsTemporary)
        {
            var index = IndexOf(profile);
            if (_profiles.Count == 1) throw new InvalidOperationException("The last profile cannot be deleted.");
            _profiles.RemoveAt(index);
            if (_currentId == profile.Id) _currentId = _profiles[0].Id;
            Save();
        }
        var folder = _paths.ForProfile(profile.Id).Root;
        // Chromium and virus scanners can hold a file for a moment after the last process has ended.
        for (var attempt = 1; Directory.Exists(folder); attempt++)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (attempt < 20 && ex is (IOException or UnauthorizedAccessException)) { Thread.Sleep(100); }
        }
    }

    private static string RequireName(string name) => string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("A profile needs a name.") : name;

    private int IndexOf(Profile profile)
    {
        var index = _profiles.FindIndex(p => p.Id == profile.Id);
        return index >= 0 ? index : throw new ArgumentException("Unknown profile.", nameof(profile));
    }

    private void Save()
    {
        AtomicFile.WriteAllText(_paths.ProfileList, JsonSerializer.Serialize(new Stored(_currentId, _profiles)));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static Stored? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<Stored>(File.ReadAllText(path)); }
        catch (JsonException)
        {
            // The profile folders are untouched. Keep the unreadable list so they can be reattached.
            File.Copy(path, path + ".damaged", overwrite: true);
            return null;
        }
    }

    /// <summary>A crash can leave a guest folder behind. Its data must not outlive the guest.</summary>
    private void DeleteAbandonedTemporaryProfiles()
    {
        if (!Directory.Exists(_paths.Profiles)) return;
        foreach (var folder in Directory.EnumerateDirectories(_paths.Profiles, TemporaryPrefix + "*"))
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { } // Still in use by an engine that is closing. The next start tries again.
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed record Stored(string CurrentId, IReadOnlyList<Profile> Profiles);
}
