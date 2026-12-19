using System;
using System.Collections.Generic;

namespace GVK.Koth.Core
{
    /// <summary>
    /// Spreads loot drops over a zone's loot containers: tries a random one first, then the rest in random
    /// order, so a full container is skipped. Game thread only (reuses one scratch list).
    /// </summary>
    public static class LootPicker
    {
        private static readonly List<int> Remaining = new List<int>();

        /// <summary>
        /// Calls <paramref name="tryPlace"/> on random containers until one accepts the drop. Returns false if
        /// none did (or the list is empty), so the drop stays queued. Each container is tried at most once.
        /// </summary>
        public static bool TryPlace<T>(IList<T> containers, Random random, Func<T, bool> tryPlace, out T placed)
        {
            placed = default(T);
            if (containers == null || containers.Count == 0)
                return false;

            Remaining.Clear();
            for (int i = 0; i < containers.Count; i++)
                Remaining.Add(i);

            while (Remaining.Count > 0)
            {
                int pick = Remaining.Count == 1 ? 0 : random.Next(Remaining.Count);
                int index = Remaining[pick];
                Remaining[pick] = Remaining[Remaining.Count - 1];
                Remaining.RemoveAt(Remaining.Count - 1);

                if (tryPlace(containers[index]))
                {
                    placed = containers[index];
                    Remaining.Clear();
                    return true;
                }
            }
            return false;
        }
    }
}
