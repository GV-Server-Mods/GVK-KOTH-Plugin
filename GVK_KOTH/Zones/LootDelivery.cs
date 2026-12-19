using System;
using System.Collections.Generic;
using System.Linq;
using GVK.Koth.Core;
using GVK.Koth.Core.Config;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
using VRage.ModAPI;
using VRage.ObjectBuilders;
using VRageMath;

namespace GVK.Koth.Zones
{
    /// <summary>A zone's loot containers found by name, kept between drops. Game thread only.</summary>
    public sealed class LootContainerCache
    {
        public readonly List<IMyCargoContainer> Containers = new List<IMyCargoContainer>();
        public DateTime NextRescanUtc = DateTime.MinValue;
    }

    /// <summary>
    /// Puts loot into a zone's public containers, found by name inside the zone. Each drop goes into a random
    /// one; a full one is skipped. Game thread only.
    /// </summary>
    public static class LootDelivery
    {
        /// <summary>Safety rescan so a container added to the site is picked up without a restart.</summary>
        private static readonly TimeSpan RescanInterval = TimeSpan.FromSeconds(60);

        private static readonly List<VRage.Game.Entity.MyEntity> Entities = new List<VRage.Game.Entity.MyEntity>();
        private static readonly Random Rng = new Random();

        /// <summary>
        /// Delivers one drop to a random loot container, trying the others if it is full. Returns false (nothing
        /// added) if none exists, is loaded or has room, so the drop stays queued.
        /// </summary>
        public static bool TryDeliver(ZoneProfile zone, Vector3D center, LootContainerCache cache, out IMyCargoContainer container)
        {
            container = null;
            Refresh(zone, center, cache);
            if (cache.Containers.Count == 0)
                return false;

            var items = new List<(MyDefinitionId Id, MyObjectBuilder_PhysicalObject Builder, int Amount)>();
            foreach (var loot in zone.Loot)
            {
                if (!MyObjectBuilderType.TryParse("MyObjectBuilder_" + loot.TypeId, out var type))
                {
                    Plugin.Instance?.Alerts.Send($"Zone '{zone.Name}': unknown loot type '{loot.TypeId}'.");
                    continue;
                }

                var id = new MyDefinitionId(type, loot.SubtypeId);
                if (!(MyObjectBuilderSerializer.CreateNewObject(id) is MyObjectBuilder_PhysicalObject builder))
                {
                    Plugin.Instance?.Alerts.Send($"Zone '{zone.Name}': '{loot.TypeId}/{loot.SubtypeId}' is not an item.");
                    continue;
                }
                items.Add((id, builder, loot.Amount));
            }

            if (items.Count == 0)
                return false;

            return LootPicker.TryPlace(cache.Containers, Rng, target =>
            {
                var inventory = target.GetInventory();
                // All or nothing: a half-delivered drop would be hard to account for.
                if (items.Any(i => !inventory.CanItemsBeAdded(i.Amount, i.Id)))
                    return false;

                foreach (var item in items)
                    inventory.AddItems(item.Amount, item.Builder);
                return true;
            }, out container);
        }

        /// <summary>
        /// Drops closed or no-longer-valid entries, and rescans the zone when the list is empty, lost an entry
        /// or is older than <see cref="RescanInterval"/>. Between rescans a drop costs only the validity checks.
        /// </summary>
        private static void Refresh(ZoneProfile zone, Vector3D center, LootContainerCache cache)
        {
            double radiusSq = zone.Radius * zone.Radius;

            bool lost = false;
            for (int i = cache.Containers.Count - 1; i >= 0; i--)
            {
                if (IsValid(cache.Containers[i], zone, center, radiusSq))
                    continue;
                cache.Containers.RemoveAt(i);
                lost = true;
            }

            DateTime now = DateTime.UtcNow;
            if (!lost && cache.Containers.Count > 0 && now < cache.NextRescanUtc)
                return;

            cache.NextRescanUtc = now + RescanInterval;
            Scan(zone, center, radiusSq, cache.Containers);
        }

        /// <summary>
        /// Fills <paramref name="found"/> with every loot container of this zone: named LootContainerName, inside
        /// the zone, on a grid an NPC owns (majority owner). Player-built containers never qualify, even unowned ones.
        /// </summary>
        private static void Scan(ZoneProfile zone, Vector3D center, double radiusSq, List<IMyCargoContainer> found)
        {
            found.Clear();
            Entities.Clear();
            var sphere = new BoundingSphereD(center, zone.Radius);
            MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, Entities);
            foreach (var entity in Entities)
            {
                if (!(entity is MyCubeGrid grid) || grid.Closed || !IsNpcGrid(grid))
                    continue;

                foreach (var block in grid.GetFatBlocks())
                {
                    if (block is IMyCargoContainer cargo && IsValid(cargo, zone, center, radiusSq))
                        found.Add(cargo);
                }
            }
            Entities.Clear();
        }

        private static bool IsValid(IMyCargoContainer cargo, ZoneProfile zone, Vector3D center, double radiusSq)
        {
            return !cargo.Closed && cargo.IsFunctional && NameMatches(cargo, zone)
                && cargo.CubeGrid is MyCubeGrid grid && IsNpcGrid(grid)
                && Vector3D.DistanceSquared(cargo.GetPosition(), center) <= radiusSq;
        }

        private static bool IsNpcGrid(MyCubeGrid grid)
        {
            return grid.BigOwners.Count > 0 && MySession.Static?.Players?.IdentityIsNpc(grid.BigOwners[0]) == true;
        }

        private static bool NameMatches(IMyTerminalBlock block, ZoneProfile zone)
        {
            return string.Equals(block.CustomName?.Trim(), zone.LootContainerName?.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
