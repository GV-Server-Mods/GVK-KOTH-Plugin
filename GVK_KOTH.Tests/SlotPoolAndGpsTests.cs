using System;
using System.Collections.Generic;
using GVK.Koth.Core;
using GVK.Koth.Core.Config;
using Xunit;

namespace GVK.Koth.Tests
{
    public class SlotPoolTests
    {
        private static readonly List<ZoneProfile> Zones = new List<ZoneProfile>
        {
            new ZoneProfile { Name = "KharToba", Attach = ZoneAttach.Coordinates },
            new ZoneProfile { Name = "FlyingKOTH", Attach = ZoneAttach.NpcTag, Activation = ZoneActivation.Slot },
            new ZoneProfile { Name = "Kalash", Enabled = false },
        };

        [Fact]
        public void Flying_KOTH_set_to_a_slot_can_be_picked()
        {
            Assert.Equal(new[] { "FlyingKOTH" }, SlotPool.Eligible(new[] { "FlyingKOTH" }, Zones));
        }

        [Fact]
        public void Fixed_zones_still_count_and_names_ignore_case()
        {
            Assert.Equal(new[] { "kharToba", "FlyingKOTH" }, SlotPool.Eligible(new[] { "kharToba", "FlyingKOTH" }, Zones));
        }

        [Fact]
        public void Disabled_and_unknown_zones_are_left_out()
        {
            Assert.Empty(SlotPool.Eligible(new[] { "Kalash", "Nowhere", null }, Zones));
            Assert.Empty(SlotPool.Eligible(null, Zones));
        }
    }

    public class GpsLifetimeTests
    {
        [Fact]
        public void A_15_minute_marker_lasts_15_minutes_not_the_games_180_s_default()
        {
            Assert.Equal(900, GpsLifetime.Seconds(TimeSpan.FromMinutes(15)));
            Assert.Equal(3 * 3600, GpsLifetime.Seconds(TimeSpan.FromHours(3)));
        }

        [Fact]
        public void Part_seconds_round_up_and_never_reach_0()
        {
            Assert.Equal(2, GpsLifetime.Seconds(TimeSpan.FromSeconds(1.2)));
            Assert.Equal(1, GpsLifetime.Seconds(TimeSpan.Zero));
            Assert.Equal(1, GpsLifetime.Seconds(TimeSpan.FromSeconds(-30)));
        }
    }
}
