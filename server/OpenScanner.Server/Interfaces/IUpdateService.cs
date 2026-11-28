using OpenScanner.Server.Models;

namespace OpenScanner.Server.Interfaces;

/// <summary>
/// Drives the in-UI self-updater: checks GitHub for a newer release and applies it
/// from the release's prebuilt artifact (download, verify, swap, restart) while streaming progress.
/// </summary>
public interface IUpdateService
{
    /// <summary>Returns the current snapshot (state, versions, availability, and log).</summary>
    UpdateStatus GetStatus();

    /// <summary>
    /// Checks the latest GitHub release against the running build and updates the
    /// cached availability. Safe to call periodically; skipped while an update runs.
    /// </summary>
    Task<UpdateStatus> CheckAsync(bool force);

    /// <summary>
    /// Starts an update in the background if one is not already running.
    /// Returns false if an update is already in progress.
    /// </summary>
    bool TryStartUpdate();

    /// <summary>
    /// Switches the release train ("stable" or "beta"; anything else is stable), saves it, and
    /// checks that train right away. Never downgrades: a device on a beta build that is newer
    /// than the latest stable stays put until a newer stable release comes out.
    /// </summary>
    Task<UpdateStatus> SetChannelAsync(string channel);
}
