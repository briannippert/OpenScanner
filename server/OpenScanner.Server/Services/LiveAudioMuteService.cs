using Dapper;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

public sealed class LiveAudioMuteService(IDatabase db)
{
    public record Snapshot(string[] Groups, int[] ChannelIds, HashSet<double> Sdr, HashSet<double> Radio);
    private volatile Snapshot _current = new([], [], [], []);
    private readonly object _sync = new();
    public Snapshot Current => _current;
    public event Action<Snapshot>? Changed;

    public bool IsMuted(Channel? channel) => channel != null &&
        (channel.IsOnRadio ? _current.Radio : _current.Sdr).Contains(channel.Frequency);

    public void Refresh()
    {
        lock (_sync)
        {
            using var conn = db.GetConnection();
            var groups = conn.Query<string>("SELECT tag FROM MutedGroups ORDER BY tag").ToArray();
            var scanGroups = conn.Query<int>("SELECT id FROM MutedScanGroups").ToHashSet();
            var channels = conn.Query<Channel>("SELECT id,frequency,receiver,tag,muted,groupId FROM channels").ToList();
            var next = new Snapshot(groups, channels.Where(c => c.Muted).Select(c => c.Id!.Value).ToArray(), [], []);
            foreach (var c in channels)
                if (c.Muted || (c.GroupId is int id && scanGroups.Contains(id)) || groups.Contains(c.Tag?.Trim(), StringComparer.OrdinalIgnoreCase))
                    (c.IsOnRadio ? next.Radio : next.Sdr).Add(c.Frequency);
            _current = next;
            Changed?.Invoke(next);
        }
    }
}
