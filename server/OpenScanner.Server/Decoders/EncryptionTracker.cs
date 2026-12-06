using OpenScanner.Server.Models;

namespace OpenScanner.Server.Decoders;

/// <summary>
/// Follows whether the current call is encrypted and whether the channel has the key for it.
/// One per P25 channel, one per DMR slot.
/// </summary>
/// <remarks>
/// dsd-fme looks keys up by ID alone, so a key of the wrong type with a matching ID would be
/// applied and play noise. This also checks the type. Not thread-safe: used only by the thread
/// that reads the decoder's metadata.
/// </remarks>
internal sealed class EncryptionTracker(TimeProvider time)
{
    /// <summary>Forget a call this long after its last line.</summary>
    private static readonly TimeSpan IdleReset = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long to wait for an encrypted call's algorithm. DMR repeats it every 360 ms and P25
    /// about as often, so a call that still hasn't said is one that never will (Basic Privacy).
    /// </summary>
    private static readonly TimeSpan AlgorithmWait = TimeSpan.FromSeconds(1.5);

    private enum Kind { Unknown, Clear, Encrypted }

    private Kind _kind;
    private string? _type;
    private string? _algorithm;
    private int _keyId;
    private DateTimeOffset _encryptedSince;
    private DateTimeOffset _lastSeen;

    public IReadOnlyCollection<ChannelKey> Keys { get; set; } = [];

    /// <summary>True until a line has said whether this call is encrypted.</summary>
    public bool IsUnknown { get { ExpireIfIdle(); return _kind == Kind.Unknown; } }

    /// <summary>The call is encrypted; its algorithm may not be known yet.</summary>
    public void MarkEncrypted()
    {
        ExpireIfIdle();
        if (_kind != Kind.Encrypted)
        {
            Reset();
            _kind = Kind.Encrypted;
            _encryptedSince = time.GetUtcNow();
        }
        _lastSeen = time.GetUtcNow();
    }

    /// <summary>The call's algorithm and key ID.</summary>
    /// <param name="type">The matching key type, or null for an algorithm OpenScanner has no keys for.</param>
    /// <param name="algorithm">Display name.</param>
    /// <param name="keyId">The key ID sent over the air.</param>
    public void MarkAlgorithm(string? type, string algorithm, int keyId)
    {
        MarkEncrypted();
        (_type, _algorithm, _keyId) = (type, algorithm, keyId);
    }

    public void MarkClear()
    {
        Reset();
        _kind = Kind.Clear;
        _lastSeen = time.GetUtcNow();
    }

    public void Reset()
    {
        _kind = Kind.Unknown;
        _type = _algorithm = null;
        _keyId = 0;
    }

    /// <summary>More of the same call was heard.</summary>
    public void Touch()
    {
        ExpireIfIdle();
        _lastSeen = time.GetUtcNow();
    }

    /// <summary>Whether the call can't be played: there is no key for it, or not enough is known yet to tell.</summary>
    public bool IsBlocked
    {
        get
        {
            ExpireIfIdle();
            if (_kind != Kind.Encrypted) return false;
            return _algorithm == null
                ? !Keys.Any(k => k.Type == ChannelKeyTypes.Basic)
                : !Keys.Any(k => k.HasKey && k.Type == _type && k.KeyId == _keyId);
        }
    }

    /// <summary>What to tell the user about a blocked call, or null while its algorithm may still arrive.</summary>
    public string? BlockedLabel(string withoutAlgorithm)
    {
        if (!IsBlocked) return null;
        if (_algorithm != null) return $"{_algorithm}, key ID {_keyId:X}";
        if (time.GetUtcNow() - _encryptedSince >= AlgorithmWait) return withoutAlgorithm;
        // With no keys at all the algorithm can't change the outcome, so don't wait for it.
        return Keys.Count == 0 ? "Encrypted" : null;
    }

    private void ExpireIfIdle()
    {
        if (_kind != Kind.Unknown && time.GetUtcNow() - _lastSeen > IdleReset) Reset();
    }
}
