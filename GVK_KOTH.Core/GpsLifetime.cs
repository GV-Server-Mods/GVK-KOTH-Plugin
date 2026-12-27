using System;

namespace GVK.Koth.Core
{
    /// <summary>GPS marker lifetimes as the game's GPS request takes them.</summary>
    public static class GpsLifetime
    {
        /// <summary>
        /// Whole seconds, rounded up and at least 1: the game reads 0 as "use the default", which is 180 s
        /// (MyGps.SetDiscardAt, DROP_NONFINAL_AFTER_SEC).
        /// </summary>
        public static int Seconds(TimeSpan lifetime)
        {
            double seconds = Math.Ceiling(lifetime.TotalSeconds);
            if (seconds < 1)
                return 1;
            return seconds >= int.MaxValue ? int.MaxValue : (int)seconds;
        }
    }
}
