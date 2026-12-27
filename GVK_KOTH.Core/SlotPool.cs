using System;
using System.Collections.Generic;
using System.Linq;
using GVK.Koth.Core.Config;

namespace GVK.Koth.Core
{
    /// <summary>Which zones a slot may pick from.</summary>
    public static class SlotPool
    {
        /// <summary>
        /// The pool names whose zone profile exists, is enabled and has Activation Slot, fixed and NPC (Flying KOTH)
        /// zones alike. Other activations are a config mistake (ConfigCheck reports it) and are never picked.
        /// </summary>
        public static List<string> Eligible(IEnumerable<string> pool, IEnumerable<ZoneProfile> zones)
        {
            var enabled = new HashSet<string>(
                (zones ?? Enumerable.Empty<ZoneProfile>())
                    .Where(z => z != null && z.Enabled && z.Activation == ZoneActivation.Slot)
                    .Select(z => z.Name),
                StringComparer.OrdinalIgnoreCase);
            return (pool ?? Enumerable.Empty<string>()).Where(name => name != null && enabled.Contains(name)).ToList();
        }
    }
}
