using System.Text.Json;

namespace TarkovQuestTracker.Core.Services;

/// <summary>One hideout upgrade that takes an item: the station, the level being built and the amount.</summary>
public sealed record HideoutUse(string Station, int Level, int Count, bool Fir);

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
        foreach (var station in stations.EnumerateObject().Select(p => p.Value))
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
                    all.Add((id.GetString()!, new HideoutUse(name, number.GetInt32(), count, fir)));
                }
            }
        }
        if (all.Count == 0) return null;
        return all.GroupBy(x => x.Item).ToDictionary(g => g.Key, g => (IReadOnlyList<HideoutUse>)g.Select(x => x.Use)
            .OrderBy(u => u.Level).ThenBy(u => u.Station, StringComparer.CurrentCulture).ToList());
    }

    static bool Is(JsonElement e, string name, JsonValueKind kind, out JsonElement value)
    {
        value = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out value) && value.ValueKind == kind;
    }
}
