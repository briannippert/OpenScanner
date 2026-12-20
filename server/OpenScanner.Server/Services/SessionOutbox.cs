using System.Net.WebSockets;
using OpenScanner.Server.Audio;

namespace OpenScanner.Server.Services;

/// <summary>What an outbound message carries, which decides what happens when a client falls behind.</summary>
internal enum OutboundKind
{
    /// <summary>Must not be lost silently (logs, events, progress). Too many waiting drops the client.</summary>
    Reliable,

    /// <summary>A scanner state snapshot. Only the newest one is worth sending.</summary>
    State,

    /// <summary>Live audio. The oldest is discarded to make room.</summary>
    Audio,
}

/// <summary>
/// One queued broadcast. <paramref name="Format"/> is set for live audio so the sender can announce
/// a format change at send time, after any dropping has already happened. <paramref name="Solo"/> is
/// the soloed channel the audio is from, or null for the full mix.
/// </summary>
internal sealed record OutboundMessage(
    OutboundKind Kind,
    IReadOnlyList<(byte[] Data, WebSocketMessageType Type)> Frames,
    (int Channels, int SampleRate)? Format = null,
    SoloChannel? Solo = null);

/// <summary>
/// The bounded queue of messages waiting to be sent to one WebSocket session. Any thread may add;
/// a single sender drains it.
/// </summary>
internal sealed class SessionOutbox
{
    /// <summary>About two seconds of live audio at one chunk per 20 ms.</summary>
    public const int MaxAudioMessages = 100;

    /// <summary>Generous, so a burst of self-update output doesn't drop a healthy client.</summary>
    public const int MaxReliableMessages = 1000;

    private readonly LinkedList<OutboundMessage> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);
    private int _audioCount;
    private int _reliableCount;

    /// <summary>
    /// Queues a message, discarding superseded state or old audio as needed.
    /// </summary>
    /// <returns>False if the client is too far behind to accept another reliable message.</returns>
    public bool TryEnqueue(OutboundMessage message)
    {
        lock (_queue)
        {
            bool wasEmpty = _queue.Count == 0;
            switch (message.Kind)
            {
                case OutboundKind.Reliable:
                    if (_reliableCount >= MaxReliableMessages) return false;
                    _reliableCount++;
                    break;
                case OutboundKind.State:
                    RemoveOldest(OutboundKind.State);
                    break;
                case OutboundKind.Audio:
                    if (_audioCount >= MaxAudioMessages) RemoveOldest(OutboundKind.Audio);
                    _audioCount++;
                    break;
            }

            _queue.AddLast(message);
            if (wasEmpty) _signal.Release();
            return true;
        }
    }

    /// <summary>Takes the next message in arrival order, waiting for one if the queue is empty.</summary>
    public async Task<OutboundMessage> DequeueAsync(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            lock (_queue)
            {
                if (_queue.First is { } node)
                {
                    Remove(node);
                    return node.Value;
                }
            }
            await _signal.WaitAsync(token);
        }
    }

    /// <summary>Discards live audio still waiting, keeping everything else.</summary>
    public void ClearAudio()
    {
        lock (_queue)
        {
            while (_audioCount > 0) RemoveOldest(OutboundKind.Audio);
        }
    }

    /// <summary>Releases everything still waiting.</summary>
    public void Clear()
    {
        lock (_queue)
        {
            _queue.Clear();
            _audioCount = 0;
            _reliableCount = 0;
        }
    }

    private void RemoveOldest(OutboundKind kind)
    {
        for (var node = _queue.First; node != null; node = node.Next)
        {
            if (node.Value.Kind != kind) continue;
            Remove(node);
            return;
        }
    }

    private void Remove(LinkedListNode<OutboundMessage> node)
    {
        _queue.Remove(node);
        if (node.Value.Kind == OutboundKind.Audio) _audioCount--;
        else if (node.Value.Kind == OutboundKind.Reliable) _reliableCount--;
    }
}
