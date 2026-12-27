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
            Assert.Equal(NpcClose.ClosedCanReopen, ZoneLifecycle.OnNpcClose(ended: false, endedEarly: false, gridGone: false));
        }

        [Fact]
        public void Lifetime_zone_that_ran_out_announces_closed_for_good()
        {
            Assert.Equal(NpcClose.Closed, ZoneLifecycle.OnNpcClose(ended: true, endedEarly: false, gridGone: false));
        }

        [Fact]
        public void Destroyed_control_or_concealed_grid_closes_quietly()
        {
            // A destroyed remote control already announced its own end.
            Assert.Equal(NpcClose.Quiet, ZoneLifecycle.OnNpcClose(ended: true, endedEarly: true, gridGone: false));
            Assert.Equal(NpcClose.Quiet, ZoneLifecycle.OnNpcClose(ended: false, endedEarly: false, gridGone: true));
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

    public class GpsMarkerBookTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 26, 19, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Same_name_replaces_and_closed_zone_is_removed()
        {
            var store = new List<GpsMarkerSave>();
            var book = new GpsMarkerBook(store);
            book.Put(new GpsMarkerSave { Name = "KOTH KharToba", Description = "opens 19:00", ExpiresUtc = Now.AddHours(1) });
            book.Put(new GpsMarkerSave { Name = "KOTH KharToba", Description = "open", ExpiresUtc = Now.AddHours(2) });

            var active = book.Active(Now);
            Assert.Single(active);
            Assert.Equal("open", active[0].Description);
            Assert.Single(store);

            book.Remove("KOTH KharToba");
            Assert.Empty(book.Active(Now));
        }

        [Fact]
        public void Markers_whose_time_is_up_are_dropped()
        {
            var book = new GpsMarkerBook(new List<GpsMarkerSave>());
            book.Put(new GpsMarkerSave { Name = "KOTH A Loot", ExpiresUtc = Now.AddMinutes(-1) });
            book.Put(new GpsMarkerSave { Name = "KOTH B", ExpiresUtc = Now.AddMinutes(10) });

            Assert.Equal(new[] { "KOTH B" }, book.Active(Now).Select(m => m.Name));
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
