namespace eWeb.Core;

public enum UpdateChannel { Stable, Beta }

/// <param name="Address">Where the installer is, always HTTPS.</param>
/// <param name="Sha256">In hexadecimal digits.</param>
public sealed record UpdateManifest(string Version, UpdateChannel Channel, string Address, string Sha256, long Size, string Notes);

/// <summary>An update cannot be used: it is not from the maker of this eWeb, is damaged, or could not be loaded.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Finds and fetches new versions of eWeb. Nothing is used without a valid signature.</summary>
public interface IUpdateService
{
    /// <summary>Whether this copy was built with an update source and was put in place by the installer.</summary>
    bool CanUpdate { get; }

    /// <summary>Why <see cref="CanUpdate"/> is false, or an empty text.</summary>
    string Obstacle { get; }

    /// <returns>The newer version, or null if this is the newest.</returns>
    /// <exception cref="UpdateException" />
    Task<UpdateManifest?> CheckAsync(UpdateChannel channel, CancellationToken cancellation = default);

    /// <summary>Loads an update and prepares it. It is installed when eWeb restarts.</summary>
    /// <exception cref="UpdateException" />
    Task DownloadAsync(UpdateManifest update, IProgress<double>? progress = null, CancellationToken cancellation = default);
}