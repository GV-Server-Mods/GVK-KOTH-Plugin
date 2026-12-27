using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using GVK.Koth.Core;
using GVK.Koth.Core.Config;
using GVK.Koth.Services;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRageMath;

namespace GVK.Koth.Zones
{
    /// <summary>
    /// Runs every zone once per check: which zones are active (always on, slots, admin overrides), the shared
    /// capture bars, rewards, the loot queue, slot warnings and the weekly roll-up. Game thread only.
    /// </summary>
    public sealed class ZoneManager
    {
        private const double LootRetrySeconds = 10;
        private const double StateSaveSeconds = 60;
        private const double LootGpsRange = 15000;
        private static readonly TimeSpan LootGpsLifetime = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan DefaultOpenGpsLifetime = TimeSpan.FromHours(3);

        private readonly Plugin _plugin;
        private readonly KothData _data;
        private readonly Announcer _announce;
        private readonly Random _random = new Random();

        // Fixed-coordinate zones by name; NPC zones live in the tracker, one per tagged grid.
        private readonly Dictionary<string, ZoneRuntime> _zones = new Dictionary<string, ZoneRuntime>(StringComparer.OrdinalIgnoreCase);
        private readonly NpcZoneTracker _npc;
        private readonly RuleEnforcer _rules;
        private readonly HashSet<string> _forcedOn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _forcedOff = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Slot name -> start of the occurrence that is running now.
        private readonly Dictionary<string, DateTime> _runningSlots = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _warningsSent = new HashSet<string>();
        private readonly HashSet<string> _spawnFailuresReported = new HashSet<string>();
        private readonly HashSet<string> _emptyPoolsReported = new HashSet<string>();

        private double _secondsSinceSave;

        // Set by a reload or !koth stop: online players' markers are brought in line with the zones on the next check.
        private bool _refreshMarkers;

        // Profiles open at the last check, and profiles whose sandbox boolean has been written at least once.
        private readonly HashSet<string> _activeProfiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _publishedProfiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public ZoneManager(Plugin plugin, KothData data, Announcer announce)
        {
            _plugin = plugin;
            _data = data;
            _announce = announce;
            _npc = new NpcZoneTracker(plugin, data);
            _rules = new RuleEnforcer(announce);
            GpsMarkers.ResetJoins();

            // Admin overrides survive restarts until !koth auto
            _forcedOn.UnionWith(data.State.ForcedOn);
            _forcedOff.UnionWith(data.State.ForcedOff);
        }

        private KothConfig Config => _plugin.Config;

        /// <summary>Fixed zones and NPC zones.</summary>
        public IEnumerable<ZoneRuntime> Zones => _zones.Values.Concat(_npc.Zones);

        /// <summary>A fixed zone by name.</summary>
        public ZoneRuntime Find(string name) => name != null && _zones.TryGetValue(name, out var zone) ? zone : null;

        /// <summary>True if the name is a configured zone profile (fixed or NPC).</summary>
        public bool IsProfile(string name) =>
            Config.Zones.Any(z => string.Equals(z.Name, name, StringComparison.OrdinalIgnoreCase));

        public void Start() => _npc.Start();

        public void Stop()
        {
            _rules.Stop();
            try
            {
                SaveState();
            }
            finally
            {
                _npc.Stop();
            }
        }

        /// <summary>Switches the KOTH rules off while the plugin's master switch is off.</summary>
        public void SuspendRules()
        {
            _rules.Stop();
            // Switched off by a reload: online players lose their open and "opens at" markers.
            if (_refreshMarkers)
            {
                _refreshMarkers = false;
                var none = MarkerText.KeptZoneMarkers(false, Enumerable.Empty<string>());
                foreach (long identityId in GpsMarkers.OnlinePlayers())
                    GpsMarkers.RemoveZoneMarkersExcept(identityId, none);
            }
        }

        /// <summary>Builds the zones from the config, keeping saved bars and loot queues.</summary>
        public void Rebuild()
        {
            foreach (var zone in _zones.Values)
                zone.StoreState();
            _zones.Clear();

            // Drop rule watchers that point at the old zones; the next check rebuilds them from the new config.
            _rules.Stop();

            foreach (var profile in Config.Zones)
            {
                if (profile.Attach != ZoneAttach.Coordinates || string.IsNullOrWhiteSpace(profile.Name) || _zones.ContainsKey(profile.Name))
                    continue;
                _zones[profile.Name] = new ZoneRuntime(profile, _data.State.GetZone(profile.Name));
            }

            _npc.Rebuild();
            _emptyPoolsReported.Clear();
            _refreshMarkers = true;
        }

        public void Tick(double dt)
        {
            var now = DateTime.UtcNow;
            var slotZones = UpdateSlots(now);
            _npc.Refresh(now);

            foreach (var zone in Zones.ToList())
            {
                var profile = zone.Profile;
                bool active = zone.IsNpc ? NpcActive(zone, slotZones, now) : FixedActive(zone, slotZones);

                if (active != zone.Active)
                {
                    zone.Active = active;
                    if (!active)
                        zone.Capture.Reset();
                    if (profile.Activation != ZoneActivation.AlwaysOn && profile.Mode != ZoneMode.RulesOnly)
                        AnnounceStartOrEnd(zone);
                }
                else if (!active && zone.IsNpc && zone.Npc.AnnouncedOpen)
                {
                    // Announced in an opening that ended while the server was down, or before a reload switched it off.
                    zone.Npc.AnnouncedOpen = false;
                    GpsMarkers.RemoveForAll(GpsMarkers.ZoneName(zone.Name));
                }

                if (zone.Active && profile.Mode != ZoneMode.RulesOnly)
                    RunCapture(zone, dt);

                if (!(zone.IsNpc && zone.GridGone))
                    DeliverQueuedLoot(zone, dt);
            }

            var zones = Zones.ToList();
            _npc.Links.Apply(zones.Where(z => z.Active && z.Profile.Mode != ZoneMode.RulesOnly).ToList());
            _rules.Apply(zones, now, Config.ToolCoreDrillSubtypes);
            PublishActiveProfiles(zones);
            _plugin.Sync?.Tick(this, dt, now);

            var players = GpsMarkers.JoinedPlayers(now);
            if (_refreshMarkers)
            {
                _refreshMarkers = false;
                players = GpsMarkers.OnlinePlayers();
            }
            foreach (long identityId in players)
                ResendMarkers(identityId, zones, now);
            CheckWeeklyRollup(now);

            _secondsSinceSave += dt;
            if (_secondsSinceSave >= StateSaveSeconds)
                SaveState();
        }

        /// <summary>
        /// A player who came online gets the markers for the zones' state now: open zones, and zones warned for a
        /// slot that hasn't started. Always-on zones are marked only by !koth list, so they are re-sent only to a
        /// player who already had one. Nothing about markers is saved.
        /// </summary>
        private void ResendMarkers(long identityId, List<ZoneRuntime> zones, DateTime now)
        {
            var open = zones.Where(z => z.Active && z.Profile.Mode != ZoneMode.RulesOnly).ToList();
            var warned = WarnedZones(now).Where(w => !open.Any(z => NameIs(z.Name, w.Profile.Name))).ToList();
            var current = MarkerText.KeptZoneMarkers(GpsMarkers.Enabled, open.Select(z => z.Name).Concat(warned.Select(w => w.Profile.Name)));
            var had = GpsMarkers.RemoveZoneMarkersExcept(identityId, current);

            foreach (var zone in open)
            {
                string name = GpsMarkers.ZoneName(zone.Name);
                if (zone.Profile.Activation != ZoneActivation.AlwaysOn || had.Contains(name))
                    GpsMarkers.Add(identityId, name, MarkerText.OpenDescription, zone.Center, GpsMarkers.OpenColor, OpenGpsLifetime(zone, now), playSound: false);
            }
            foreach (var (profile, start) in warned)
                GpsMarkers.Add(identityId, GpsMarkers.ZoneName(profile.Name), MarkerText.UpcomingDescription(start), ProfilePosition(profile),
                    GpsMarkers.UpcomingColor, start - now, playSound: false);
        }

        /// <summary>Zones already warned for an enabled slot that hasn't started, with its start time.</summary>
        private IEnumerable<(ZoneProfile Profile, DateTime StartUtc)> WarnedZones(DateTime now)
        {
            foreach (var slot in Config.Slots.Where(s => s.Enabled && !_runningSlots.ContainsKey(s.Name)))
            {
                var start = WeeklySchedule.NextStart(slot.Start, now);
                if (!ZoneLifecycle.Warned((start - now).TotalMinutes, Config.SlotWarningMinutes))
                    continue;
                var pick = _data.State.SlotPicks.FirstOrDefault(p => NameIs(p.Slot, slot.Name) && p.StartUtc == start);
                var profile = Profile(pick?.Zone);
                if (MayOpen(profile))
                    yield return (profile, start);
            }
        }

        private bool MayOpen(ZoneProfile profile) => ZoneLifecycle.MayOpen(profile, profile != null && _forcedOff.Contains(profile.Name));

        private static bool NameIs(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>True while any zone with this profile name is open.</summary>
        public bool IsProfileActive(string name) => name != null && _activeProfiles.Contains(name);

        /// <summary>
        /// On every change, sets the MES sandbox boolean GVK_KOTH_&lt;Name&gt;_Active and tells API listeners.
        /// At start every profile is written once, so a value left true by a crash is corrected.
        /// </summary>
        private void PublishActiveProfiles(List<ZoneRuntime> zones)
        {
            var nowActive = new HashSet<string>(
                zones.Where(z => z.Active && z.Profile.Mode != ZoneMode.RulesOnly).Select(z => z.Name),
                StringComparer.OrdinalIgnoreCase);

            foreach (var profile in Config.Zones)
            {
                if (profile.Mode == ZoneMode.RulesOnly || string.IsNullOrWhiteSpace(profile.Name))
                    continue;

                bool active = nowActive.Contains(profile.Name);
                bool known = _publishedProfiles.Contains(profile.Name);
                if (known && active == _activeProfiles.Contains(profile.Name))
                    continue;

                MyAPIGateway.Utilities.SetVariable(SandboxBoolName(profile.Name), active);
                if (known)
                    _plugin.Api?.ZoneChanged(profile.Name, active);
                _publishedProfiles.Add(profile.Name);
            }

            _activeProfiles.Clear();
            _activeProfiles.UnionWith(nowActive);
        }

        public static string SandboxBoolName(string profileName) => $"GVK_KOTH_{profileName}_Active";

        private bool FixedActive(ZoneRuntime zone, HashSet<string> slotZones)
        {
            var profile = zone.Profile;
            return profile.Enabled
                && !_forcedOff.Contains(zone.Name)
                && (profile.Activation == ZoneActivation.AlwaysOn || slotZones.Contains(zone.Name) || _forcedOn.Contains(zone.Name));
        }

        /// <summary>
        /// An NPC zone runs while its grid is here, its remote control works and (by Activation) its slot is
        /// running or its lifetime hasn't run out. A destroyed remote control or an expired lifetime ends it for good.
        /// </summary>
        private bool NpcActive(ZoneRuntime zone, HashSet<string> slotZones, DateTime now)
        {
            var profile = zone.Profile;
            var npc = zone.Npc;
            if (npc.Ended || zone.GridGone)
                return false;

            if (zone.RemoteKilled)
            {
                npc.Ended = true;
                zone.EndedEarly = true;
                if (zone.Active && profile.Mode != ZoneMode.RulesOnly)
                    _announce.Both($"KOTH {zone.Name} has ended: its control was destroyed.");
                GpsMarkers.RemoveForAll(GpsMarkers.ZoneName(zone.Name));
                return false;
            }

            if (!profile.Enabled || _forcedOff.Contains(zone.Name))
                return false;

            if (profile.Activation == ZoneActivation.Slot)
                return slotZones.Contains(zone.Name) || _forcedOn.Contains(zone.Name);

            if (!npc.WithinLifetime(profile.LifetimeMinutes, now))
            {
                npc.Ended = true;
                return false;
            }
            return true;
        }

        public void SaveState()
        {
            _secondsSinceSave = 0;
            foreach (var zone in _zones.Values)
                zone.StoreState();
            _data.SaveState();
        }

        // --- Capture ------------------------------------------------------------------------------------------

        private void RunCapture(ZoneRuntime zone, double dt)
        {
            var participants = zone.Profile.Mode == ZoneMode.Encampment
                ? ParticipantScanner.Encampment(zone.Profile, zone.Center)
                : ParticipantScanner.Capture(zone.Profile, zone.Center);

            zone.LastParticipantCount = participants.Count;
            var result = zone.Capture.Tick(dt, participants);
            if (result.Completed)
                Reward(zone, result);
        }

        private void Reward(ZoneRuntime zone, CaptureResult result)
        {
            var profile = zone.Profile;
            var tags = new List<string>();

            foreach (long factionId in result.ScoringFactions)
            {
                var faction = MyAPIGateway.Session.Factions.TryGetFactionById(factionId);
                if (faction == null)
                    continue;

                long credits = (long)result.PointsEach * profile.CreditsPerPoint;
                if (credits > 0)
                    faction.RequestChangeBalance(credits);

                if (result.PointsEach > 0)
                    _data.AddPoints(faction.FactionId, faction.Tag, faction.Name, result.PointsEach,
                        profile.Mode == ZoneMode.Encampment ? "Encampment" : "Zone", profile.Name);

                tags.Add($"[{faction.Tag}]");
            }

            if (tags.Count > 0)
            {
                string credits = profile.CreditsPerPoint > 0
                    ? $" and {((long)result.PointsEach * profile.CreditsPerPoint).ToString("N0", CultureInfo.InvariantCulture)} SC"
                    : "";
                _announce.Both($"{profile.Name}: {string.Join(" ", tags)} scored {result.PointsEach} points{credits} each.");
                _plugin.Sync?.Completed(zone, tags);
            }

            if (result.LootDrops > 0)
            {
                zone.Save.PendingLootDrops += result.LootDrops;
                zone.SecondsToNextLootAttempt = 0;
            }
        }

        private void DeliverQueuedLoot(ZoneRuntime zone, double dt)
        {
            if (zone.Save.PendingLootDrops <= 0)
                return;

            zone.SecondsToNextLootAttempt -= dt;
            if (zone.SecondsToNextLootAttempt > 0)
                return;
            zone.SecondsToNextLootAttempt = LootRetrySeconds;

            int delivered = 0;
            IMyCargoContainer container = null;
            while (zone.Save.PendingLootDrops > 0
                && LootDelivery.TryDeliver(zone.Profile, zone.Center, zone.LootContainers, out container))
            {
                zone.Save.PendingLootDrops--;
                delivered++;
            }

            if (delivered > 0)
            {
                string drops = delivered == 1 ? "Loot has" : $"{delivered} loot drops have";
                _announce.Chat($"{drops} dropped at {zone.Name}! Loot GPS added for players nearby.");
                GpsMarkers.AddForAll(GpsMarkers.LootName(zone.Name), MarkerText.LootDescription, container.GetPosition(),
                    GpsMarkers.LootColor, LootGpsLifetime, LootGpsRange);
                SaveState();
            }
        }

        // --- Slots ----------------------------------------------------------------------------------------------

        /// <summary>Returns the zones picked by running slots, and handles slot start, end and warnings.</summary>
        private HashSet<string> UpdateSlots(DateTime now)
        {
            var picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var slot in Config.Slots)
            {
                if (!slot.Enabled || slot.Pool == null || slot.Pool.Count == 0 || slot.DurationMinutes <= 0)
                {
                    // Switched off by a reload while running: it no longer holds its zone open or sets marker lifetimes.
                    _runningSlots.Remove(slot.Name);
                    continue;
                }

                if (WeeklySchedule.IsActive(slot.Start, slot.DurationMinutes, now, out var start))
                {
                    string zone = GetOrPick(slot, start);
                    if (zone != null)
                    {
                        picked.Add(zone);
                        SpawnIfNeeded(slot, start, zone);
                    }
                    _runningSlots[slot.Name] = start;
                }
                else
                {
                    _runningSlots.Remove(slot.Name);
                    SendWarnings(slot, WeeklySchedule.NextStart(slot.Start, now), now);
                }
            }

            // Forget picks older than a week.
            _data.State.SlotPicks.RemoveAll(p => p.StartUtc < now.AddDays(-8));
            return picked;
        }

        public ZoneProfile Profile(string name) =>
            name == null ? null : Config.Zones.FirstOrDefault(z => string.Equals(z.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Where a profile is now: its fixed zone, an open NPC zone of that name, or its configured X/Y/Z.</summary>
        public Vector3D ProfilePosition(ZoneProfile profile)
        {
            var zone = Find(profile.Name) ?? _npc.Zones.FirstOrDefault(z => z.Active && string.Equals(z.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
            return zone?.Center ?? new Vector3D(profile.X, profile.Y, profile.Z);
        }

        /// <summary>
        /// The zone the next slot will run and when it starts (picked early so players know which KOTH is next).
        /// </summary>
        public (ZoneProfile Profile, DateTime StartUtc)? NextSlotZone(DateTime now)
        {
            var next = Config.Slots
                .Where(s => s.Enabled && s.Pool != null && s.Pool.Count > 0 && s.DurationMinutes > 0 && !_runningSlots.ContainsKey(s.Name))
                .Select(s => (Slot: s, Start: WeeklySchedule.NextStart(s.Start, now)))
                .OrderBy(x => x.Start)
                .FirstOrDefault();
            if (next.Slot == null)
                return null;

            // A stopped or disabled pick won't open, so it isn't shown as next.
            var profile = Profile(GetOrPick(next.Slot, next.Start));
            return MayOpen(profile) ? (profile, next.Start) : ((ZoneProfile, DateTime)?)null;
        }

        /// <summary>Spawns a picked zone's SpawnGroup (Flying KOTH) once per slot occurrence.</summary>
        private void SpawnIfNeeded(SlotConfig slot, DateTime start, string zoneName)
        {
            // A zone stopped or disabled after it was picked doesn't spawn: no ship, so no rules around it either.
            var profile = Profile(zoneName);
            if (!MayOpen(profile) || string.IsNullOrWhiteSpace(profile.SpawnGroup))
                return;

            var pick = _data.State.SlotPicks.FirstOrDefault(p =>
                string.Equals(p.Slot, slot.Name, StringComparison.OrdinalIgnoreCase) && p.StartUtc == start);
            if (pick == null || pick.Spawned)
                return;

            var position = new Vector3D(profile.X, profile.Y, profile.Z);
            if (_plugin.Mes.Spawn(profile.SpawnGroup, position))
            {
                pick.Spawned = true;
                _data.SaveState();
                Plugin.Log.Info($"GVK KOTH: spawned '{profile.SpawnGroup}' for slot '{slot.Name}' ({zoneName}).");
            }
            else if (_spawnFailuresReported.Add($"{slot.Name}|{start:o}"))
            {
                _plugin.Alerts.Send($"Slot '{slot.Name}': MES didn't spawn '{profile.SpawnGroup}' for {zoneName}; retrying every check.");
            }
        }

        /// <summary>The zone a slot occurrence uses, picked at random once and saved.</summary>
        private string GetOrPick(SlotConfig slot, DateTime start)
        {
            var pick = _data.State.SlotPicks.FirstOrDefault(p =>
                string.Equals(p.Slot, slot.Name, StringComparison.OrdinalIgnoreCase) && p.StartUtc == start);
            if (pick != null)
                return pick.Zone;

            var pool = SlotPool.Eligible(slot.Pool, Config.Zones);
            if (pool.Count == 0)
            {
                // Called every check while the slot runs or warns: alert once per slot occurrence.
                if (_emptyPoolsReported.Add($"{slot.Name}|{start:o}"))
                    _plugin.Alerts.Send($"Slot '{slot.Name}' has no enabled zones to pick from.");
                return null;
            }

            string zone = pool[_random.Next(pool.Count)];
            _data.State.SlotPicks.Add(new SlotPick { Slot = slot.Name, StartUtc = start, Zone = zone });
            _data.SaveState();
            return zone;
        }

        private void SendWarnings(SlotConfig slot, DateTime nextStart, DateTime now)
        {
            double minutesUntil = (nextStart - now).TotalMinutes;
            foreach (int warning in Config.SlotWarningMinutes ?? new List<int>())
            {
                if (warning <= 0 || minutesUntil > warning || minutesUntil <= warning - 2)
                    continue;

                string key = $"{slot.Name}|{nextStart:o}|{warning}";
                if (!_warningsSent.Add(key))
                    continue;

                // A stopped or disabled zone won't open; an open one keeps its open marker.
                var profile = Profile(GetOrPick(slot, nextStart));
                if (!MayOpen(profile) || Zones.Any(z => z.Active && NameIs(z.Name, profile.Name)))
                    continue;

                _announce.Chat($"KOTH {profile.Name} opens in {warning} minutes ({nextStart:HH:mm} UTC). GPS added.");
                // Lasts until the start: the open marker replaces it then, and a zone that doesn't open leaves none.
                GpsMarkers.AddForAll(GpsMarkers.ZoneName(profile.Name), MarkerText.UpcomingDescription(nextStart), ProfilePosition(profile),
                    GpsMarkers.UpcomingColor, nextStart - DateTime.UtcNow);
                string ping = string.IsNullOrWhiteSpace(Config.DiscordSlotWarningPing) ? "" : Config.DiscordSlotWarningPing + " ";
                _announce.Discord(ping + $"KOTH {profile.Name} opens in {warning} minutes ({nextStart:HH:mm} UTC).");
            }
        }

        private void AnnounceStartOrEnd(ZoneRuntime zone)
        {
            if (zone.IsNpc)
            {
                AnnounceNpcStartOrEnd(zone);
                return;
            }

            if (zone.Active)
                AnnounceOpen(zone);
            else
                AnnounceClosed(zone);
        }

        /// <summary>
        /// NPC zones announce "open" once per grid and opening (not again when revealed from concealment), and
        /// "closed" when their lifetime runs out, their slot ends, an admin stops them or the grid is deleted or
        /// despawned. Concealment leaves the grid in the world, so a concealed zone stays open.
        /// </summary>
        private void AnnounceNpcStartOrEnd(ZoneRuntime zone)
        {
            var npc = zone.Npc;
            if (zone.Active)
            {
                if (npc.AnnouncedOpen)
                    return;
                npc.AnnouncedOpen = true;
                AnnounceOpen(zone);
                return;
            }

            switch (ZoneLifecycle.OnNpcClose(npc.Ended, zone.EndedEarly))
            {
                case NpcClose.Closed:
                    AnnounceClosed(zone);
                    break;
                case NpcClose.ClosedCanReopen:
                    AnnounceClosed(zone);
                    npc.AnnouncedOpen = false;
                    break;
            }
        }

        private void AnnounceOpen(ZoneRuntime zone)
        {
            var now = DateTime.UtcNow;
            var slotEnd = SlotEndFor(zone.Name);
            var lifetimeEnd = LifetimeEndFor(zone);
            string until = slotEnd.HasValue ? $" until {slotEnd.Value:HH:mm} UTC"
                : lifetimeEnd.HasValue ? $" for {(int)Math.Ceiling((lifetimeEnd.Value - now).TotalMinutes)} minutes"
                : "";
            _announce.Chat($"KOTH {zone.Name} is open{until}! GPS added.");
            _announce.Discord($"KOTH {zone.Name} is open{until}.");
            GpsMarkers.AddForAll(GpsMarkers.ZoneName(zone.Name), MarkerText.OpenDescription, zone.Center, GpsMarkers.OpenColor, OpenGpsLifetime(zone, now));
        }

        private void AnnounceClosed(ZoneRuntime zone)
        {
            _announce.Both($"KOTH {zone.Name} has closed.");
            GpsMarkers.RemoveForAll(GpsMarkers.ZoneName(zone.Name));
        }

        /// <summary>How long an open zone's marker lasts: to its slot's end, its lifetime's end, or 3 hours.</summary>
        public TimeSpan OpenGpsLifetime(ZoneRuntime zone, DateTime now) =>
            ZoneLifecycle.OpenGpsLifetime(SlotEndFor(zone.Name), LifetimeEndFor(zone), now, DefaultOpenGpsLifetime);

        /// <summary>End of the running slot occurrence that picked this zone, if any.</summary>
        private DateTime? SlotEndFor(string zoneName)
        {
            foreach (var slot in Config.Slots)
            {
                if (!_runningSlots.TryGetValue(slot.Name, out var start))
                    continue;
                var pick = _data.State.SlotPicks.FirstOrDefault(p =>
                    string.Equals(p.Slot, slot.Name, StringComparison.OrdinalIgnoreCase) && p.StartUtc == start);
                if (pick != null && string.Equals(pick.Zone, zoneName, StringComparison.OrdinalIgnoreCase))
                    return start.AddMinutes(slot.DurationMinutes);
            }
            return null;
        }

        private static DateTime? LifetimeEndFor(ZoneRuntime zone)
        {
            var profile = zone.Profile;
            if (!zone.IsNpc || profile.Activation != ZoneActivation.Lifetime || profile.LifetimeMinutes <= 0)
                return null;
            return zone.Npc.FirstSeenUtc.AddMinutes(profile.LifetimeMinutes);
        }

        // --- Weekly roll-up --------------------------------------------------------------------------------------

        private void CheckWeeklyRollup(DateTime now)
        {
            var scores = _data.Scores;
            var due = WeeklySchedule.LastStart(Config.WeeklyRollup, now);
            if (scores.Data.LastRollupUtc >= due)
                return;

            // First run: start counting from now instead of posting an empty roll-up.
            if (scores.Data.LastRollupUtc != default)
                _announce.Discord(StandingsText("Weekly KOTH roll-up", includeGain: true));

            scores.MarkRollup(now);
            _data.SaveScores();
        }

        public string StandingsText(string title, bool includeGain)
        {
            var standings = _data.Scores.Standings();
            var sb = new StringBuilder();
            sb.AppendLine($"**{title}**");
            if (standings.Count == 0)
            {
                sb.AppendLine("No KOTH points yet this season.");
                return sb.ToString();
            }

            int rank = 1;
            foreach (var (score, gain) in standings)
            {
                string gainText = includeGain ? $" (+{gain} this week)" : "";
                sb.AppendLine($"{rank++}. [{score.Tag}] {score.Name}: {score.Points}{gainText}");
            }
            return sb.ToString();
        }

        // --- Admin overrides -------------------------------------------------------------------------------------

        public void ForceOn(string name)
        {
            _forcedOff.Remove(name);
            _forcedOn.Add(name);
            SaveForced();
        }

        public void ForceOff(string name)
        {
            _forcedOn.Remove(name);
            _forcedOff.Add(name);
            SaveForced();
            _refreshMarkers = true;
        }

        public void ClearForce(string name)
        {
            _forcedOn.Remove(name);
            _forcedOff.Remove(name);
            SaveForced();
        }

        private void SaveForced()
        {
            _data.State.ForcedOn = _forcedOn.ToList();
            _data.State.ForcedOff = _forcedOff.ToList();
            SaveState();
        }

        public string ForceState(string name) =>
            _forcedOn.Contains(name) ? "forced on" : _forcedOff.Contains(name) ? "forced off" : "";

        /// <summary>When the zone next runs, for !koth.</summary>
        public string NextRunText(ZoneRuntime zone, DateTime now)
        {
            if (zone.Active)
                return "OPEN now";
            if (zone.Profile.Activation == ZoneActivation.AlwaysOn)
                return "always on";

            var times = Config.Slots
                .Where(s => s.Enabled && s.Pool.Any(p => string.Equals(p, zone.Name, StringComparison.OrdinalIgnoreCase)))
                .Select(s => (Slot: s, Next: WeeklySchedule.NextStart(s.Start, now)))
                .OrderBy(x => x.Next)
                .ToList();
            if (times.Count == 0)
                return "not scheduled";

            var first = times[0];
            string chance = first.Slot.Pool.Count > 1 ? $" (1 of {first.Slot.Pool.Count} picked at random)" : "";
            return $"next possible {first.Next:ddd HH:mm} UTC{chance}";
        }
    }
}
