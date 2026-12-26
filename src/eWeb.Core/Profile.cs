namespace eWeb.Core;

/// <param name="IsTemporary">A guest or disposable profile. Its folder is deleted when its last window closes.</param>
public sealed record Profile(string Id, string Name, string Color, bool IsTemporary = false);

public interface IProfileManager
{
    /// <summary>Saved profiles in the order they were created. Never empty.</summary>
    IReadOnlyList<Profile> Profiles { get; }

    /// <summary>The profile eWeb opens at startup.</summary>
    Profile Current { get; }

    event EventHandler? Changed;

    Profile Create(string name, string color);
    Profile CreateTemporary(string name);
    void Update(Profile profile);
    void SetCurrent(Profile profile);

    /// <summary>Permanently removes a profile and its data. Its engine must be stopped first.</summary>
    void Delete(Profile profile);
}
