using System;
using System.Collections.Generic;
using System.Linq;
using GVK.Koth.Core;
using Xunit;

namespace GVK.Koth.Tests
{
    public class LootPickerTests
    {
        private static bool Place(string[] containers, ISet<string> full, Random random, out string placed, List<string> tried = null)
        {
            return LootPicker.TryPlace(containers, random, c =>
            {
                tried?.Add(c);
                return !full.Contains(c);
            }, out placed);
        }

        [Fact]
        public void One_container_takes_every_drop()
        {
            var random = new Random(1);
            for (int i = 0; i < 20; i++)
            {
                Assert.True(Place(new[] { "A" }, new HashSet<string>(), random, out var placed));
                Assert.Equal("A", placed);
            }
        }

        [Fact]
        public void Several_containers_all_get_drops()
        {
            var random = new Random(2);
            var hits = new Dictionary<string, int> { ["A"] = 0, ["B"] = 0, ["C"] = 0 };
            for (int i = 0; i < 300; i++)
            {
                Assert.True(Place(new[] { "A", "B", "C" }, new HashSet<string>(), random, out var placed));
                hits[placed]++;
            }
            Assert.All(hits.Values, n => Assert.InRange(n, 60, 140));
        }

        [Fact]
        public void A_full_container_is_skipped_and_never_gets_the_drop()
        {
            var random = new Random(3);
            var full = new HashSet<string> { "B" };
            for (int i = 0; i < 100; i++)
            {
                Assert.True(Place(new[] { "A", "B", "C" }, full, random, out var placed));
                Assert.NotEqual("B", placed);
            }
        }

        [Fact]
        public void Every_container_is_tried_once_before_giving_up()
        {
            var tried = new List<string>();
            var all = new HashSet<string> { "A", "B", "C" };
            Assert.False(Place(new[] { "A", "B", "C" }, all, new Random(4), out var placed, tried));
            Assert.Null(placed);
            Assert.Equal(new[] { "A", "B", "C" }, tried.OrderBy(c => c, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void The_only_container_with_room_gets_the_drop_after_full_ones_are_tried()
        {
            var tried = new List<string>();
            Assert.True(Place(new[] { "A", "B" }, new HashSet<string> { "A" }, new Random(5), out var placed, tried));
            Assert.Equal("B", placed);
            Assert.InRange(tried.Count, 1, 2);
        }

        [Fact]
        public void No_valid_container_leaves_the_drop_queued()
        {
            Assert.False(Place(new string[0], new HashSet<string>(), new Random(6), out var placed));
            Assert.Null(placed);
            Assert.False(LootPicker.TryPlace<string>(null, new Random(6), c => true, out placed));
        }
    }
}
