using System;

namespace GVK.Koth.Core
{
    /// <summary>What an NPC zone does when it stops being open.</summary>
    public enum NpcClose
    {
        /// <summary>Nothing: its grid was concealed or despawned, or its end was already announced.</summary>
        Quiet,

        /// <summary>Announce closed and remove its marker; the zone never runs again (lifetime over).</summary>
        Closed,

        /// <summary>Announce closed and remove its marker; it can open again (its slot ended, or an admin stopped it).</summary>
        ClosedCanReopen
    }

    /// <summary>Open and close rules shared by fixed and NPC zones.</summary>
    public static class ZoneLifecycle
    {
        public static NpcClose OnNpcClose(bool ended, bool endedEarly, bool gridGone)
        {
            if (ended)
                return endedEarly ? NpcClose.Quiet : NpcClose.Closed;
            return gridGone ? NpcClose.Quiet : NpcClose.ClosedCanReopen;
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
    }
}
