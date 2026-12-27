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
    /// marker with the same name and removes itself after its lifetime. Game thread only.
    /// </summary>
    public static class GpsMarkers
    {
        public static readonly Color OpenColor = new Color(255, 128, 31);
        public static readonly Color UpcomingColor = new Color(160, 90, 30);
        public static readonly Color LootColor = new Color(255, 215, 0);

        private static readonly List<IMyPlayer> Players = new List<IMyPlayer>();
        private static readonly List<IMyGps> Existing = new List<IMyGps>();
        private static JoinWatcher _joins = NewJoinWatcher();

        /// <summary>AddGpsMarkers. Removing markers works either way, so switching it off clears them.</summary>
        public static bool Enabled => Plugin.Instance?.Config?.AddGpsMarkers != false;

        private static JoinWatcher NewJoinWatcher() => new JoinWatcher(TimeSpan.FromSeconds(15));

        /// <summary>A new world starts a new join list.</summary>
        public static void ResetJoins() => _joins = NewJoinWatcher();

        /// <summary>
        /// Players who came online since the last call (15 s after they appear, so their saved GPS list arrives
        /// first). The game reloads saved GPS with its 180 s default, so these get their markers again.
        /// </summary>
        public static List<long> JoinedPlayers(DateTime utcNow)
        {
            Players.Clear();
            MyAPIGateway.Players.GetPlayers(Players);
            var due = _joins.Due(Players.Where(p => p != null && !p.IsBot).Select(p => p.IdentityId), utcNow);
            Players.Clear();
            return due;
        }

        public static List<long> OnlinePlayers()
        {
            Players.Clear();
            MyAPIGateway.Players.GetPlayers(Players);
            var online = Players.Where(p => p != null && !p.IsBot && p.IdentityId != 0).Select(p => p.IdentityId).ToList();
            Players.Clear();
            return online;
        }

        /// <summary>Adds the marker for every online player, or only those within range of the position.</summary>
        public static void AddForAll(string name, string description, Vector3D position, Color color, TimeSpan lifetime, double withinMeters = 0)
        {
            if (!Enabled)
                return;
            if (lifetime <= TimeSpan.Zero)
            {
                RemoveForAll(name);
                return;
            }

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

        /// <summary>Removes the marker from every online player (e.g. when a zone closes).</summary>
        public static void RemoveForAll(string name)
        {
            Players.Clear();
            MyAPIGateway.Players.GetPlayers(Players);
            foreach (var player in Players)
            {
                if (player != null && !player.IsBot)
                    Remove(player.IdentityId, name);
            }
            Players.Clear();
        }

        /// <summary>
        /// Removes this player's open and "opens at" KOTH markers except the named ones: a marker removed while the
        /// player was offline is still in their saved GPS list. Player-made GPS and loot markers are left alone.
        /// </summary>
        /// <returns>The kept markers the player had.</returns>
        public static HashSet<string> RemoveZoneMarkersExcept(long identityId, ICollection<string> keep)
        {
            var had = new HashSet<string>(StringComparer.Ordinal);
            Existing.Clear();
            MyAPIGateway.Session.GPS.GetGpsList(identityId, Existing);
            foreach (var gps in Existing)
            {
                if (!MarkerText.IsZoneMarker(gps.Name, gps.Description))
                    continue;
                if (keep.Contains(gps.Name))
                    had.Add(gps.Name);
                else
                    MyAPIGateway.Session.GPS.RemoveGps(identityId, gps.Hash);
            }
            Existing.Clear();
            return had;
        }

        private static void Remove(long identityId, string name)
        {
            Existing.Clear();
            MyAPIGateway.Session.GPS.GetGpsList(identityId, Existing);
            foreach (var gps in Existing)
            {
                if (string.Equals(gps.Name, name, StringComparison.Ordinal) && MarkerText.IsPluginMarker(gps.Name, gps.Description))
                    MyAPIGateway.Session.GPS.RemoveGps(identityId, gps.Hash);
            }
            Existing.Clear();
        }

        public static string ZoneName(string zone) => MarkerText.ZoneName(zone);
        public static string LootName(string zone) => "KOTH " + zone + " Loot";
    }
}
