using TarkovQuestTracker.Core.Models;
using TarkovQuestTracker.Core.Services;

namespace TarkovQuestTracker.Tests;

/// <summary>Finding the map of a screenshot position, on the real maps.json.</summary>
public sealed class MapLocatorTests
{
    static readonly IReadOnlyDictionary<string, MapGeometry> Maps = MapRepository.Load(QuestRepository.FindDataDir(AppContext.BaseDirectory));

    static ScreenshotPosition At(double[] p) => new(p[0], p[1], p[2], 0, default);

    /// <summary>Quest spots are not among the spots the locator looks at.</summary>
    static readonly List<(string Map, ScreenshotPosition At)> Spots =
        [.. Maps.SelectMany(m => m.Value.Objectives.SelectMany(o => o.Positions).Select(p => (m.Key, At(p))))];

    [Fact]
    public void Without_a_map_most_spots_find_theirs_and_hardly_any_a_wrong_one()
    {
        var found = Spots.Select(s => (s.Map, Found: MapLocator.Find(Maps, s.At))).Where(x => x.Found != null).ToList();
        Assert.True(found.Count > Spots.Count * 0.5, $"{found.Count} of {Spots.Count}");
        Assert.True(found.Count(x => x.Found == x.Map) > found.Count * 0.95);
    }

    [Fact]
    public void The_raids_map_counts_while_the_position_is_on_it()
    {
        foreach (var (map, at) in Spots.Where(s => MapLocator.Holds(Maps[s.Map], s.At)))
            Assert.Equal(map, MapLocator.Find(Maps, at, map, "Woods"));
    }

    [Fact]
    public void A_map_left_from_the_last_raid_is_not_kept_when_the_position_is_off_it()
    {
        var off = Spots.Where(s => !MapLocator.Holds(Maps["Factory"], s.At)).ToList();
        Assert.NotEmpty(off);
        Assert.DoesNotContain("Factory", off.Select(s => MapLocator.Find(Maps, s.At, null, "Factory")));
    }

    [Fact]
    public void A_position_on_no_map_is_unknown() => Assert.Null(MapLocator.Find(Maps, At([90000, 0, 90000]), "Customs"));
}
