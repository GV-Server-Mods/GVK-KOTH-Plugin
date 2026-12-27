using System;
using System.Collections.Generic;
using System.Linq;

namespace GVK.Koth.Core
{
    public enum GpsMarkerKind
    {
        /// <summary>"KOTH opens HH:mm UTC", before a slot starts.</summary>
        Upcoming,

        /// <summary>"King of the Hill: open".</summary>
        Open,

        /// <summary>A loot container.</summary>
        Loot
    }

    /// <summary>A KOTH GPS marker sent to every player, kept so it can be sent again with its real end time.</summary>
    public sealed class GpsMarkerSave
    {
        public string Name { get; set; } = "";

        /// <summary>The zone profile the marker belongs to.</summary>
        public string Zone { get; set; } = "";

        public GpsMarkerKind Kind { get; set; }

        public string Description { get; set; } = "";
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }

        /// <summary>VRageMath.Color.PackedValue.</summary>
        public uint Color { get; set; }

        public DateTime ExpiresUtc { get; set; }

        /// <summary>Only players within this many meters get it (0 = everyone).</summary>
        public double WithinMeters { get; set; }
    }

    /// <summary>
    /// The markers sent to every player that haven't run out. The game saves GPS without their lifetime and gives
    /// them 180 s after a relog or restart, so these are sent again with the time they have left.
    /// </summary>
    public sealed class GpsMarkerBook
    {
        private readonly List<GpsMarkerSave> _markers;
        private bool _changed;

        public GpsMarkerBook(List<GpsMarkerSave> store)
        {
            _markers = store ?? new List<GpsMarkerSave>();
        }

        /// <summary>True when the book changed since the last call, so the state can be saved.</summary>
        public bool TakeChanged()
        {
            bool changed = _changed;
            _changed = false;
            return changed;
        }

        /// <summary>Adds the marker, replacing one with the same name.</summary>
        public void Put(GpsMarkerSave marker)
        {
            Remove(marker.Name);
            _markers.Add(marker);
            _changed = true;
        }

        public void Remove(string name)
        {
            if (_markers.RemoveAll(m => string.Equals(m.Name, name, StringComparison.Ordinal)) > 0)
                _changed = true;
        }

        /// <summary>Drops markers whose time is up and returns the rest.</summary>
        public List<GpsMarkerSave> Active(DateTime utcNow)
        {
            if (_markers.RemoveAll(m => m.ExpiresUtc <= utcNow) > 0)
                _changed = true;
            return _markers.ToList();
        }
    }

    /// <summary>
    /// Finds players who came online, once per connection. A player shows up in the player list after loading the
    /// world, and the delay lets the world's saved GPS list arrive first, so markers sent afterwards win.
    /// </summary>
    public sealed class JoinWatcher
    {
        private readonly TimeSpan _delay;
        private readonly Dictionary<long, DateTime> _seen = new Dictionary<long, DateTime>();
        private readonly HashSet<long> _done = new HashSet<long>();
        private readonly HashSet<long> _online = new HashSet<long>();

        public JoinWatcher(TimeSpan delay)
        {
            _delay = delay;
        }

        /// <summary>The players to send markers to now; each comes back once per connection.</summary>
        public List<long> Due(IEnumerable<long> onlineIdentities, DateTime utcNow)
        {
            _online.Clear();
            _online.UnionWith(onlineIdentities.Where(id => id != 0));

            foreach (var gone in _seen.Keys.Where(id => !_online.Contains(id)).ToList())
            {
                _seen.Remove(gone);
                _done.Remove(gone);
            }

            var due = new List<long>();
            foreach (long id in _online)
            {
                if (!_seen.TryGetValue(id, out var firstSeen))
                {
                    _seen[id] = utcNow;
                    firstSeen = utcNow;
                }
                if (!_done.Contains(id) && utcNow - firstSeen >= _delay)
                {
                    _done.Add(id);
                    due.Add(id);
                }
            }
            return due;
        }
    }
}
