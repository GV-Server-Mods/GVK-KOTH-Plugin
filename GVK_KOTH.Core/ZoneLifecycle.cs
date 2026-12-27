using System;
using System.Collections.Generic;
using System.Linq;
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

        /// <summary>Announce closed and remove its marker; it can open again (its slot ended, an admin stopped it, or its grid is gone).</summary>
        ClosedCanReopen
    }

    /// <summary>Open and close rules shared by fixed and NPC zones.</summary>
    public static class ZoneLifecycle
    {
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
        /// Whether a picked zone can still open: configured, enabled and not stopped with !koth stop. Only such a
        /// zone is warned, spawned, re-sent or shown as next.
        /// </summary>
        public static bool MayOpen(ZoneProfile profile, bool stopped) => profile != null && profile.Enabled && !stopped;

        /// <summary>True once the first warning for a slot starting this many minutes from now has gone out.</summary>
        public static bool Warned(double minutesUntilStart, IEnumerable<int> warningMinutes) =>
            minutesUntilStart > 0 && warningMinutes != null && warningMinutes.Any(w => w > 0 && minutesUntilStart <= w);
    }
}
