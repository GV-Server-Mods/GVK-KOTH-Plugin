using System;
using System.Collections.Generic;
using GVK.Koth.Core.Config;

namespace GVK.Koth.Core
{
    /// <summary>What an NPC zone does when it stops being open while its grid is here.</summary>
    public enum NpcClose
    {
        /// <summary>Nothing: its end was already announced (remote control destroyed).</summary>
        Quiet,

        /// <summary>Announce closed and remove its marker; the zone never runs again (lifetime over).</summary>
        Closed,

        /// <summary>Announce closed and remove its marker; it can open again (its slot ended, or an admin stopped it).</summary>
        ClosedCanReopen
    }

    /// <summary>Open and close rules shared by fixed and NPC zones, and which saved markers still belong.</summary>
    public static class ZoneLifecycle
    {
        /// <summary>A concealed or despawned grid never gets here: the tracker drops it first, and the marker rule handles it.</summary>
        public static NpcClose OnNpcClose(bool ended, bool endedEarly)
        {
            if (ended)
                return endedEarly ? NpcClose.Quiet : NpcClose.Closed;
            return NpcClose.ClosedCanReopen;
        }

        /// <summary>
        /// How long an "open" marker lasts: to the end of the slot running the zone, else to the end of its
        /// lifetime, else the fallback (always-on or admin-started zones).
        /// </summary>
        public static TimeSpan OpenGpsLifetime(DateTime? slotEndUtc, DateTime? lifetimeEndUtc, DateTime utcNow, TimeSpan fallback)
        {
            if (slotEndUtc.HasValue)
                return slotEndUtc.Value - utcNow;
            if (lifetimeEndUtc.HasValue)
                return lifetimeEndUtc.Value - utcNow;
            return fallback;
        }

        /// <summary>
        /// Whether an NPC zone announced open, whose grid is not here now (concealed, or not found yet after a
        /// restart), still counts as open: enabled, not stopped or ended, and its slot or lifetime still running.
        /// </summary>
        public static bool NpcStillOpen(ZoneProfile profile, bool forcedOn, bool forcedOff, bool ended, bool slotRunningPickedIt, bool withinLifetime)
        {
            if (profile == null || !profile.Enabled || forcedOff || ended)
                return false;
            if (forcedOn)
                return true;
            switch (profile.Activation)
            {
                case ZoneActivation.Slot:
                    return slotRunningPickedIt;
                case ZoneActivation.Lifetime:
                    return withinLifetime;
                default:
                    return true;
            }
        }

        /// <summary>
        /// A saved marker stays only while its zone really is in that state: open markers while the zone is open,
        /// "opens at" markers until the slot that picked the zone starts, loot markers while the zone is configured
        /// and enabled. Anything else (zone stopped, disabled, removed or renamed) is dropped.
        /// </summary>
        public static bool KeepMarker(GpsMarkerSave marker, ISet<string> openZones, ISet<string> upcomingZones, ISet<string> enabledZones)
        {
            switch (marker.Kind)
            {
                case GpsMarkerKind.Open:
                    return openZones.Contains(marker.Zone);
                case GpsMarkerKind.Upcoming:
                    return upcomingZones.Contains(marker.Zone);
                default:
                    return enabledZones.Contains(marker.Zone);
            }
        }
    }
}
