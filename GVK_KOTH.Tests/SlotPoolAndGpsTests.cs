using System;
using System.Collections.Generic;
using System.Linq;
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
            new ZoneProfile { Name = "Scraptown", Activation = ZoneActivation.AlwaysOn },
            new ZoneProfile { Name = "Wreck", Attach = ZoneAttach.NpcTag, Activation = ZoneActivation.Lifetime },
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

        [Fact]
        public void Zones_not_set_to_activate_by_slot_are_never_picked()
        {
            Assert.Empty(SlotPool.Eligible(new[] { "Scraptown", "Wreck" }, Zones));
        }
    }

    public class GpsLifetimeTests
    {
        [Fact]
        public void A_15_minute_marker_lasts_15_minutes_not_the_games_180_s_default()
        {
            Assert.True(GpsLifetime.TrySeconds(TimeSpan.FromMinutes(15), out int seconds));
            Assert.Equal(900, seconds);
            Assert.True(GpsLifetime.TrySeconds(TimeSpan.FromHours(3), out seconds));
            Assert.Equal(3 * 3600, seconds);
        }

        [Fact]
        public void Part_seconds_round_up()
        {
            Assert.True(GpsLifetime.TrySeconds(TimeSpan.FromSeconds(1.2), out int seconds));
            Assert.Equal(2, seconds);
            Assert.True(GpsLifetime.TrySeconds(TimeSpan.FromMilliseconds(10), out seconds));
            Assert.Equal(1, seconds);
        }

        [Fact]
        public void No_marker_when_the_time_is_already_up()
        {
            Assert.False(GpsLifetime.TrySeconds(TimeSpan.Zero, out _));
            Assert.False(GpsLifetime.TrySeconds(TimeSpan.FromSeconds(-30), out _));
        }
    }

    public class ZoneLifecycleTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 26, 19, 30, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Fallback = TimeSpan.FromHours(3);

        [Fact]
        public void Flying_KOTH_whose_slot_ends_announces_closed_and_can_open_again()
        {
            Assert.Equal(NpcClose.ClosedCanReopen, ZoneLifecycle.OnNpcClose(ended: false, endedEarly: false));
        }

        [Fact]
        public void Lifetime_zone_that_ran_out_announces_closed_for_good()
        {
            Assert.Equal(NpcClose.Closed, ZoneLifecycle.OnNpcClose(ended: true, endedEarly: false));
        }

        [Fact]
        public void Destroyed_remote_control_closes_quietly()
        {
            // A destroyed remote control already announced its own end.
            Assert.Equal(NpcClose.Quiet, ZoneLifecycle.OnNpcClose(ended: true, endedEarly: true));
        }

        [Fact]
        public void Slot_picked_zone_marker_lasts_to_the_slot_end_not_3_hours()
        {
            var lifetime = ZoneLifecycle.OpenGpsLifetime(Now.AddMinutes(40), null, Now, Fallback);
            Assert.Equal(TimeSpan.FromMinutes(40), lifetime);
        }

        [Fact]
        public void Lifetime_zone_marker_lasts_to_its_lifetime_end()
        {
            Assert.Equal(TimeSpan.FromMinutes(25), ZoneLifecycle.OpenGpsLifetime(null, Now.AddMinutes(25), Now, Fallback));
        }

        [Fact]
        public void Always_on_or_admin_started_zone_gets_the_fallback()
        {
            Assert.Equal(Fallback, ZoneLifecycle.OpenGpsLifetime(null, null, Now, Fallback));
        }
    }

    public class MarkerTextTests
    {
        [Fact]
        public void Open_and_opens_at_markers_are_the_plugins_for_any_zone()
        {
            Assert.True(MarkerText.IsZoneMarker("KOTH KharToba", MarkerText.OpenDescription));
            Assert.True(MarkerText.IsZoneMarker("KOTH Renamed Zone", MarkerText.UpcomingDescription(new DateTime(2026, 12, 26, 19, 0, 0))));
        }

        [Fact]
        public void Player_GPS_and_loot_markers_are_left_alone()
        {
            Assert.False(MarkerText.IsZoneMarker("KOTH base", "my notes"));
            Assert.False(MarkerText.IsZoneMarker("Home", MarkerText.OpenDescription));
            Assert.False(MarkerText.IsZoneMarker("KOTH KharToba Loot", "KOTH loot container"));
            Assert.False(MarkerText.IsZoneMarker(null, null));
        }

        [Fact]
        public void Removing_a_marker_never_touches_a_players_GPS_with_the_same_name()
        {
            Assert.True(MarkerText.IsPluginMarker("KOTH Kalash", MarkerText.OpenDescription));
            Assert.True(MarkerText.IsPluginMarker("KOTH Kalash Loot", MarkerText.LootDescription));
            Assert.False(MarkerText.IsPluginMarker("KOTH Kalash", ""));
            Assert.False(MarkerText.IsPluginMarker("KOTH Kalash", "rover staging"));
            Assert.False(MarkerText.IsPluginMarker("Kalash", MarkerText.LootDescription));
        }
    }

    public class SlotWarningTests
    {
        private static readonly List<int> Warnings = new List<int> { 30, 10 };

        [Fact]
        public void Warned_from_the_first_warning_until_the_start()
        {
            Assert.False(ZoneLifecycle.Warned(45, Warnings));
            Assert.True(ZoneLifecycle.Warned(30, Warnings));
            Assert.True(ZoneLifecycle.Warned(0.5, Warnings));
        }

        [Fact]
        public void Not_warned_once_started_or_with_no_warnings()
        {
            Assert.False(ZoneLifecycle.Warned(0, Warnings));
            Assert.False(ZoneLifecycle.Warned(5, new List<int>()));
            Assert.False(ZoneLifecycle.Warned(5, new List<int> { 0, -10 }));
            Assert.False(ZoneLifecycle.Warned(5, null));
        }

        [Fact]
        public void Stopped_disabled_or_removed_pick_is_not_warned_spawned_or_shown_as_next()
        {
            var flying = new ZoneProfile { Name = "FlyingKOTH", Attach = ZoneAttach.NpcTag, Activation = ZoneActivation.Slot };
            Assert.True(ZoneLifecycle.MayOpen(flying, stopped: false));
            Assert.False(ZoneLifecycle.MayOpen(flying, stopped: true));
            Assert.False(ZoneLifecycle.MayOpen(new ZoneProfile { Name = "FlyingKOTH", Enabled = false }, stopped: false));
            Assert.False(ZoneLifecycle.MayOpen(null, stopped: false));
        }
    }

    public class KeptZoneMarkerTests
    {
        [Fact]
        public void Open_and_warned_zones_keep_their_markers()
        {
            Assert.Equal(new[] { "KOTH KharToba", "KOTH FlyingKOTH" }, MarkerText.KeptZoneMarkers(true, new[] { "KharToba", "FlyingKOTH" }));
        }

        [Fact]
        public void Markers_or_plugin_switched_off_keeps_none()
        {
            Assert.Empty(MarkerText.KeptZoneMarkers(false, new[] { "KharToba", "FlyingKOTH" }));
        }
    }

    public class JoinWatcherTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 26, 19, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Delay = TimeSpan.FromSeconds(15);

        [Fact]
        public void Player_gets_markers_once_after_the_delay()
        {
            var joins = new JoinWatcher(Delay);
            Assert.Empty(joins.Due(new long[] { 5 }, Now));
            Assert.Empty(joins.Due(new long[] { 5 }, Now.AddSeconds(10)));
            Assert.Equal(new long[] { 5 }, joins.Due(new long[] { 5 }, Now.AddSeconds(15)));
            Assert.Empty(joins.Due(new long[] { 5 }, Now.AddSeconds(60)));
        }

        [Fact]
        public void Relog_gets_markers_again()
        {
            var joins = new JoinWatcher(Delay);
            joins.Due(new long[] { 5 }, Now);
            Assert.Equal(new long[] { 5 }, joins.Due(new long[] { 5 }, Now.AddSeconds(20)));

            Assert.Empty(joins.Due(new long[0], Now.AddSeconds(30)));
            Assert.Empty(joins.Due(new long[] { 5 }, Now.AddSeconds(40)));
            Assert.Equal(new long[] { 5 }, joins.Due(new long[] { 5 }, Now.AddSeconds(55)));
        }

        [Fact]
        public void Identity_0_is_ignored()
        {
            var joins = new JoinWatcher(TimeSpan.Zero);
            Assert.Equal(new long[] { 7 }, joins.Due(new long[] { 0, 7 }, Now));
        }
    }
}
