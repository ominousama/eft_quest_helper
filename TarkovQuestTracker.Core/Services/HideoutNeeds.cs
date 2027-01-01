using System.Text.Json;

namespace TarkovQuestTracker.Core.Services;

/// <summary>One hideout upgrade that takes an item: the station, the level being built and the amount.</summary>
public sealed record HideoutUse(string StationId, string Station, int Level, int Count, bool Fir);

/// <summary>An item of a station's upgrade.</summary>
public sealed record HideoutPart(FleaItem Item, HideoutUse Use);

/// <summary>A hideout station with everything its levels take.</summary>
public sealed record HideoutStation(string Id, string Name, int MaxLevel, IReadOnlyList<HideoutPart> Parts);

/// <summary>What the hideout upgrades take, from json.tarkov.dev's hideout dump (downloaded with the flea prices).</summary>
public static class HideoutNeeds
{
    /// <summary>
    /// Item id → upgrades that take it, lowest level first. <paramref name="names"/> is the dump's translation table
    /// (<c>{"data":{"hideout_area_3_name":"Stash"}}</c>); without it the stations keep their plain English ids.
    /// Null when the dump has no stations: unknown is not the same as "not needed".
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<HideoutUse>>? Parse(JsonElement hideout, JsonElement? names)
    {
        if (!Is(hideout, "data", JsonValueKind.Object, out var stations)) return null;
        JsonElement table = default;
        var named = names is { } n && Is(n, "data", JsonValueKind.Object, out table);

        var all = new List<(string Item, HideoutUse Use)>();
        foreach (var (stationId, station) in stations.EnumerateObject().Select(p => (p.Name, p.Value)))
        {
            if (!Is(station, "levels", JsonValueKind.Array, out var levels)) continue;
            var name = named && Is(station, "name", JsonValueKind.String, out var key)
                             && Is(table, key.GetString()!, JsonValueKind.String, out var text) ? text.GetString()! : "";
            if (name == "" && Is(station, "normalizedName", JsonValueKind.String, out var plain))
                name = plain.GetString()!.Replace('-', ' ');
            foreach (var level in levels.EnumerateArray())
            {
                if (!Is(level, "level", JsonValueKind.Number, out var number)
                    || !Is(level, "itemRequirements", JsonValueKind.Array, out var items)) continue;
                foreach (var item in items.EnumerateArray())
                {
                    if (!Is(item, "item", JsonValueKind.String, out var id)) continue;
                    var count = Is(item, "count", JsonValueKind.Number, out var c) ? c.GetInt32() : 1;
                    var fir = Is(item, "attributes", JsonValueKind.Object, out var attributes)
                              && Is(attributes, "foundInRaid", JsonValueKind.True, out _);
                    all.Add((id.GetString()!, new HideoutUse(stationId, name, number.GetInt32(), count, fir)));
                }
            }
        }
        if (all.Count == 0) return null;
        return all.GroupBy(x => x.Item).ToDictionary(g => g.Key, g => (IReadOnlyList<HideoutUse>)g.Select(x => x.Use)
            .OrderBy(u => u.Level).ThenBy(u => u.Station, StringComparer.CurrentCulture).ToList());
    }

    /// <summary>The stations the items belong to, by name; a station nothing has to be brought for is left out.</summary>
    public static IReadOnlyList<HideoutStation> Stations(IEnumerable<FleaItem> items) =>
        items.SelectMany(i => (i.Hideout ?? []).Select(u => new HideoutPart(i, u)))
            .GroupBy(p => p.Use.StationId)
            .Select(g => new HideoutStation(g.Key, g.First().Use.Station, g.Max(p => p.Use.Level),
                                            g.OrderBy(p => p.Use.Level).ThenBy(p => p.Item.Name, StringComparer.CurrentCulture).ToList()))
            .OrderBy(s => s.Name, StringComparer.CurrentCulture)
            .ToList();

    /// <summary>The upgrades not built yet; <paramref name="built"/> is station id → level the player has.</summary>
    public static IReadOnlyList<HideoutUse> Left(IEnumerable<HideoutUse> uses, IReadOnlyDictionary<string, int> built) =>
        uses.Where(u => u.Level > built.GetValueOrDefault(u.StationId)).ToList();

    static bool Is(JsonElement e, string name, JsonValueKind kind, out JsonElement value)
    {
        value = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out value) && value.ValueKind == kind;
    }
}
