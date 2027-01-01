using TarkovQuestTracker.Core.Models;

namespace TarkovQuestTracker.Core.Services;

/// <summary>
/// Which map a screenshot position is on. The file name does not say, and the maps' coordinates overlap, so the raid's
/// (or the picked) map counts while the position is on it. When it is not (the last raid's map is still set, or none),
/// the map is found by what stands close to the position: every map has hundreds of known spots with their height.
/// </summary>
public static class MapLocator
{
    /// <summary>The pictures end a little before the playable area does (game metres).</summary>
    const double Margin = 30;
    /// <summary>A known spot this close is needed to name the map.</summary>
    const double Near = 15;
    /// <summary>And the next best map's nearest spot must be this many times further: right 98 % of the time on tarkov.dev's quest spots.</summary>
    const double Clearly = 3;

    public static bool Holds(MapGeometry map, ScreenshotPosition p, double margin = Margin)
    {
        var b = map.Bounds;
        return b.Length == 2
               && p.X >= Math.Min(b[0][0], b[1][0]) - margin && p.X <= Math.Max(b[0][0], b[1][0]) + margin
               && p.Z >= Math.Min(b[0][1], b[1][1]) - margin && p.Z <= Math.Max(b[0][1], b[1][1]) + margin;
    }

    /// <summary>The first of <paramref name="known"/> that holds the position, else the map it clearly is on, else null.</summary>
    public static string? Find(IReadOnlyDictionary<string, MapGeometry> maps, ScreenshotPosition p, params string?[] known) =>
        known.FirstOrDefault(n => n != null && maps.TryGetValue(n, out var m) && Holds(m, p)) ?? Guess(maps, p);

    static string? Guess(IReadOnlyDictionary<string, MapGeometry> maps, ScreenshotPosition p)
    {
        var inside = maps.Where(m => Holds(m.Value, p, 0)).Select(m => m.Key).ToList();
        if (inside.Count == 1) return inside[0];
        var near = maps.Where(m => Holds(m.Value, p)).Select(m => (m.Key, Distance: Nearest(m.Value, p))).OrderBy(x => x.Distance).ToList();
        if (near.Count == 0 || near[0].Distance > Near) return null;
        // right on top of a spot is no better than 2 m from it
        return near.Count == 1 || near[1].Distance >= Clearly * Math.Max(2, near[0].Distance) ? near[0].Key : null;
    }

    static double Nearest(MapGeometry map, ScreenshotPosition p) =>
        map.Spawns.Select(s => s.Position).Concat(map.Containers.Select(c => c.Position))
            .Concat(map.Loose.Select(l => l.Position)).Concat(map.Locks.Select(l => l.Position))
            .Where(s => s is { Length: 3 })
            .Select(s => Math.Sqrt((s[0] - p.X) * (s[0] - p.X) + (s[1] - p.Y) * (s[1] - p.Y) + (s[2] - p.Z) * (s[2] - p.Z)))
            .DefaultIfEmpty(double.MaxValue).Min();
}
