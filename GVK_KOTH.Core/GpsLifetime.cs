using System;

namespace GVK.Koth.Core
{
    /// <summary>GPS marker lifetimes as the game's GPS request takes them.</summary>
    public static class GpsLifetime
    {
        /// <summary>
        /// Whole seconds, rounded up; false when the time is already up, so no marker is sent. Never 0: the game
        /// reads 0 as "use the default", which is 180 s (MyGps.SetDiscardAt, DROP_NONFINAL_AFTER_SEC).
        /// </summary>
        public static bool TrySeconds(TimeSpan lifetime, out int seconds)
        {
            seconds = 0;
            if (lifetime <= TimeSpan.Zero)
                return false;

            double rounded = Math.Ceiling(lifetime.TotalSeconds);
            seconds = rounded >= int.MaxValue ? int.MaxValue : Math.Max(1, (int)rounded);
            return true;
        }
    }
}
