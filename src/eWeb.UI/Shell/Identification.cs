using eWeb.Core;

namespace eWeb.UI.Shell;

/// <summary>Makes sure that the person at the PC may see what the vault holds.</summary>
public sealed class Identification(IVault vault, IUserVerifier verifier, IDialogs dialogs, TimeProvider time)
{
    /// <summary>Looking up several passwords in a row should not mean proving oneself every time.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);

    private DateTimeOffset _confirmedAt = DateTimeOffset.MinValue;

    /// <summary>Asks for the master password if the vault is locked.</summary>
    /// <returns>Whether the vault is open now.</returns>
    public bool Unlock()
    {
        if (!vault.IsLocked) return vault.Problem.Length == 0;
        var opened = dialogs.AskSecret("Unlock eWeb Vault", "Enter your master password.", "Unlock",
            async text => await vault.UnlockAsync(text) ? null : vault.Problem.Length > 0 ? vault.Problem : "That is not the master password.") is not null;
        if (opened) _confirmedAt = time.GetUtcNow();
        return opened;
    }

    /// <param name="reason">Shown to the user, such as "show a password".</param>
    /// <param name="isFresh">Ask even if the user has just proved who they are.</param>
    public async Task<bool> ConfirmAsync(string reason, bool isFresh = false)
    {
        if (vault.IsLocked) return Unlock();
        if (!isFresh && time.GetUtcNow() - _confirmedAt < Grace) return true;

        bool isConfirmed;
        if (vault.HasMasterPassword)
            isConfirmed = dialogs.AskSecret("Confirm that it is you", $"Enter your master password to {reason}.", "Continue",
                async text => await vault.VerifyMasterPasswordAsync(text) ? null : "That is not the master password.") is not null;
        else
        {
            var answer = await verifier.VerifyAsync(dialogs.Owner, $"eWeb wants to {reason}.");
            isConfirmed = answer == UserVerification.Confirmed;
            if (answer == UserVerification.Unavailable)
                dialogs.Inform("eWeb cannot check that it is you", "Set a master password on the passwords page, or set up a PIN, fingerprint or face in Windows under Settings, Accounts, Sign-in options.");
        }
        if (isConfirmed) _confirmedAt = time.GetUtcNow();
        return isConfirmed;
    }

    public void Forget() => _confirmedAt = DateTimeOffset.MinValue;
}
