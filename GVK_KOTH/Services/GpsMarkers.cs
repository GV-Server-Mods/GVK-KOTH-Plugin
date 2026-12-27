using System;
using System.Collections.Generic;
using System.Linq;
using GVK.Koth.Core;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRageMath;

namespace GVK.Koth.Services
{
    /// <summary>
    /// Adds KOTH GPS markers straight to players' GPS lists. A GPS written in a plugin's chat message isn't picked
    /// up by the game (only normal player chat is scanned), so markers are added directly. Each marker replaces any
    /// marker with the same name and removes itself after its lifetime. Markers for every player are kept in the
    /// saved state and sent again when a player comes online. Game thread only.
    /// </summary>
    public static class GpsMarkers
    {
        public static readonly Color OpenColor = new Color(255, 128, 31);
        public static readonly Color UpcomingColor = new Color(160, 90, 30);
        public static readonly Color LootColor = new Color(255, 215, 0);

        private static readonly List<IMyPlayer> Players = new List<IMyPlayer>();
        private static readonly List<IMyGps> Existing = new List<IMyGps>();
        private static JoinWatcher _joins = NewJoinWatcher();
        private static GpsMarkerBook _book = new GpsMarkerBook(null);
        private static HashSet<string> _openZones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static bool Enabled => Plugin.Instance?.Config?.AddGpsMarkers != false;

        private static JoinWatcher NewJoinWatcher() => new JoinWatcher(TimeSpan.FromSeconds(15));

        /// <summary>Keeps the markers for every player in this session's saved state; a new world starts a new join list.</summary>
        public static void Attach(List<GpsMarkerSave> store)
        {
            _book = new GpsMarkerBook(store);
            _joins = NewJoinWatcher();
            _openZones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>True when the saved markers changed since the last call.</summary>
        public static bool TakeChanged() => _book.TakeChanged();

        /// <summary>Adds the marker for every online player, or only those within range of the position.</summary>
        public static void AddForAll(GpsMarkerKind kind, string zone, string description, Vector3D position, Color color, TimeSpan lifetime, double withinMeters = 0)
        {
            string name = kind == GpsMarkerKind.Loot ? LootName(zone) : ZoneName(zone);
            if (!Enabled)
                return;
            if (lifetime <= TimeSpan.Zero)
            {
                RemoveForAll(name);
                return;
            }

            _book.Put(new GpsMarkerSave
            {
                Name = name, Zone = zone, Kind = kind, Description = description, X = position.X, Y = position.Y, Z = position.Z,
                Color = color.PackedValue, ExpiresUtc = DateTime.UtcNow + lifetime, WithinMeters = withinMeters
            });

            Players.Clear();
            MyAPIGateway.Players.GetPlayers(Players);
            foreach (var player in Players)
            {
                if (player == null || player.IsBot)
                    continue;
                if (withinMeters > 0 && Vector3D.DistanceSquared(player.GetPosition(), position) > withinMeters * withinMeters)
                    continue;
                Add(player.IdentityId, name, description, position, color, lifetime);
            }
            Players.Clear();
        }

        public static void Add(long identityId, string name, string description, Vector3D position, Color color, TimeSpan lifetime, bool playSound = true)
        {
            if (!Enabled || identityId == 0 || !GpsLifetime.TrySeconds(lifetime, out int seconds))
                return;

            try
            {
                Remove(identityId, name);
                var gps = (MyGps)MyAPIGateway.Session.GPS.Create(name, description, position, true);
                gps.GPSColor = color;
                if (MySession.Static?.Gpss == null)
                    return;
                // IMyGpsCollection.AddGps drops DiscardAt and sends lifetime 0, which the game turns into 180 s.
                // A set DiscardAt marks the GPS non-final, so the receiver applies the lifetime passed here.
                gps.DiscardAt = MySession.Static.ElapsedPlayTime + lifetime;
                MySession.Static.Gpss.SendAddGpsRequest(identityId, ref gps, 0L, playSound, seconds);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warn(ex, $"GVK KOTH: couldn't add GPS '{name}'.");
            }
        }

        /// <summary>
        /// Drops saved markers that no longer match their zone (stopped, disabled, removed or renamed, or a slot that
        /// started without the zone opening) from the book and from online players.
        /// </summary>
        /// <param name="openZones">Zones open now, concealed NPC zones included; their markers are never cleaned on join.</param>
        public static void Reconcile(Func<GpsMarkerSave, bool> keep, HashSet<string> openZones)
        {
            _openZones = openZones;
            foreach (var marker in _book.Active(DateTime.UtcNow))
            {
                if (!keep(marker))
                    RemoveForAll(marker.Name);
            }
        }

        /// <summary>
        /// Sends the markers for every player again to players who came online, with the time they have left:
        /// the game reloads saved GPS with its 180 s default.
        /// </summary>
        public static void Tick(DateTime utcNow)
        {
            if (!Enabled)
                return;

            Players.Clear();
            MyAPIGateway.Players.GetPlayers(Players);
            var due = _joins.Due(Players.Where(p => p != null && !p.IsBot).Select(p => p.IdentityId), utcNow);
            if (due.Count > 0)
            {
                var markers = _book.Active(utcNow);
                var live = new HashSet<string>(markers.Select(m => m.Name), StringComparer.Ordinal);
                // An open zone's marker may come from !koth list (always-on zones are never in the book): keep it.
                var stale = new HashSet<string>(
                    (Plugin.Instance?.Config?.Zones ?? Enumerable.Empty<Core.Config.ZoneProfile>())
                        .SelectMany(z => _openZones.Contains(z.Name) ? new[] { LootName(z.Name) } : new[] { ZoneName(z.Name), LootName(z.Name) })
                        .Where(n => !live.Contains(n)),
                    StringComparer.Ordinal);
                foreach (var player in Players)
                {
                    if (player == null || !due.Contains(player.IdentityId))
                        continue;
                    // A marker removed while this player was offline is still in their saved GPS list.
                    Remove(player.IdentityId, stale);
                    foreach (var marker in markers)
                    {
                        var position = new Vector3D(marker.X, marker.Y, marker.Z);
                        if (marker.WithinMeters > 0 && Vector3D.DistanceSquared(player.GetPosition(), position) > marker.WithinMeters * marker.WithinMeters)
                            continue;
                        Add(player.IdentityId, marker.Name, marker.Description, position, new Color(marker.Color),
                            marker.ExpiresUtc - utcNow, playSound: false);
                    }
                }
            }
            Players.Clear();
        }

        /// <summary>Removes the marker from every online player (e.g. when a zone closes).</summary>
        public static void RemoveForAll(string name)
        {
            _book.Remove(name);
            if (!Enabled)
                return;

            Players.Clear();
            MyAPIGateway.Players.GetPlayers(Players);
            foreach (var player in Players)
            {
                if (player != null && !player.IsBot)
                    Remove(player.IdentityId, name);
            }
            Players.Clear();
        }

        private static void Remove(long identityId, string name)
        {
            Existing.Clear();
            MyAPIGateway.Session.GPS.GetGpsList(identityId, Existing);
            foreach (var gps in Existing)
            {
                if (string.Equals(gps.Name, name, StringComparison.Ordinal))
                    MyAPIGateway.Session.GPS.RemoveGps(identityId, gps.Hash);
            }
            Existing.Clear();
        }

        private static void Remove(long identityId, HashSet<string> names)
        {
            if (names.Count == 0)
                return;
            Existing.Clear();
            MyAPIGateway.Session.GPS.GetGpsList(identityId, Existing);
            foreach (var gps in Existing)
            {
                if (names.Contains(gps.Name))
                    MyAPIGateway.Session.GPS.RemoveGps(identityId, gps.Hash);
            }
            Existing.Clear();
        }

        public static string ZoneName(string zone) => "KOTH " + zone;
        public static string LootName(string zone) => "KOTH " + zone + " Loot";
    }
}
