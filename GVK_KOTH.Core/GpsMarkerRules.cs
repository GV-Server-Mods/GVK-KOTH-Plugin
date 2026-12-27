using System;
using System.Collections.Generic;
using System.Linq;

namespace GVK.Koth.Core
{
    /// <summary>Names and descriptions of the plugin's zone markers, so they can be told apart from players' own GPS.</summary>
    public static class MarkerText
    {
        public const string OpenDescription = "King of the Hill: open";
        public const string LootDescription = "KOTH loot container";
        private const string UpcomingPrefix = "KOTH opens ";

        public static string ZoneName(string zone) => "KOTH " + zone;

        public static string UpcomingDescription(DateTime startUtc) => $"{UpcomingPrefix}{startUtc:HH:mm} UTC";

        /// <summary>
        /// The zone markers a player keeps: those of the zones open or warned now, or none when markers or the
        /// plugin are switched off.
        /// </summary>
        public static HashSet<string> KeptZoneMarkers(bool markersOn, IEnumerable<string> zones) =>
            markersOn ? new HashSet<string>(zones.Select(ZoneName), StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);

        /// <summary>An open or "opens at" marker this plugin made, for any zone, current or not.</summary>
        public static bool IsZoneMarker(string name, string description) =>
            name != null && name.StartsWith("KOTH ", StringComparison.Ordinal) && description != null
            && (description == OpenDescription || description.StartsWith(UpcomingPrefix, StringComparison.Ordinal));

        /// <summary>Any marker this plugin made (zone or loot); a player's own GPS with the same name is never one.</summary>
        public static bool IsPluginMarker(string name, string description) =>
            IsZoneMarker(name, description) || (name != null && name.StartsWith("KOTH ", StringComparison.Ordinal) && description == LootDescription);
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
