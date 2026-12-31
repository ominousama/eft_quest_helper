using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using TarkovQuestTracker.Core.Models;

namespace TarkovQuestTracker.Core.Services;

/// <summary>
/// Keeps the quests (new seasons, events, translations, exfil names) fresh without a new app version. At start-up the
/// repository's data files are downloaded into a folder of their own; they are used only as a complete set that loads,
/// and only while not older than the files that came with the app. A failed or broken download changes nothing.
/// <code>
/// {folder}\current\  the last good set (and its etags.json)
/// {folder}\icons\    item icons the app did not ship with
/// </code>
/// </summary>
public sealed class QuestDataUpdater(string bundledDir, string folder, HttpClient? http = null)
{
    public const string BaseUrl = $"https://raw.githubusercontent.com/{AppUpdater.Repo}/main/data/";

    /// <summary>Everything the quest pages read; maps.json has its own updater (<see cref="MapDataUpdater"/>).</summary>
    public static readonly IReadOnlyList<string> Files =
    [
        "tasks_en.json", "tasks_tr.json", "quest_items.json", "meta.json",
        ExtractMatcher.FileName, BtrRepository.FileName, StoryChoices.FileName, TicketPlanner.FileName,
    ];

    const string ETagFile = "etags.json";
    /// <summary>Fewer quests than this means a broken file, not a smaller game.</summary>
    const int MinQuests = 300;
    /// <summary>Only the first few alternatives of an objective have an icon (MAX_ICONS in fetch_quest_items.py).</summary>
    const int MaxIcons = 4;

    static readonly HttpClient SharedHttp = CreateClient();
    readonly HttpClient _http = http ?? SharedHttp;

    static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TarkovQuestTracker");
        return client;
    }

    string Current => Path.Combine(folder, "current");
    string Staging => Path.Combine(folder, "staging");
    string Icons => Path.Combine(folder, "icons");

    /// <summary>Where item icons are looked for, besides the data folder's own.</summary>
    public IReadOnlyList<string> IconDirs => [Icons, Path.Combine(bundledDir, "icons")];

    /// <summary>The folder to read the quests from: the downloaded set when it is good and not older, else the app's own.</summary>
    public string BestDir() =>
        IsUsable(Current) && ScrapedAt(Current) >= ScrapedAt(bundledDir) ? Current : bundledDir;

    /// <summary>Every file is there and readable, with enough quests in both game modes.</summary>
    public static bool IsUsable(string dir)
    {
        if (!Files.All(f => File.Exists(Path.Combine(dir, f)))) return false;
        try
        {
            if (Enum.GetValues<GameMode>().Any(m => QuestRepository.Load(dir, "tr", m).Quests.Count < MinQuests)) return false;
            StoryPlanner.Load(dir);
            TicketPlanner.Load(dir);
            BtrRepository.Load(dir);
            return !ExtractMatcher.Load(dir).IsEmpty;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException
                                      or ArgumentException or InvalidOperationException or NullReferenceException)
        {
            return false;
        }
    }

    /// <summary>When the quests were read from the wiki (meta.json); the oldest date when unknown.</summary>
    public static DateTimeOffset ScrapedAt(string dir)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "meta.json")));
            return doc.RootElement.GetProperty("fandom").GetProperty("scrapedAt").GetDateTimeOffset();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException
                                      or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return DateTimeOffset.MinValue;
        }
    }

    /// <summary>
    /// Downloads the files that changed (ETag) and swaps the new set in when all of it is good; true when the app should
    /// load its quests again. Never throws: no network, a bad file or a full disk keep what is there.
    /// </summary>
    public async Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            var changed = await DownloadAsync(ct);
            var newIcons = BestDir() == Current && await FetchIconsAsync(ct);
            return (changed || newIcons) && BestDir() == Current;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return false;
        }
        finally
        {
            try { if (Directory.Exists(Staging)) Directory.Delete(Staging, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static bool IsExpected(Exception e) =>
        e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or JsonException;

    async Task<bool> DownloadAsync(CancellationToken ct)
    {
        if (Directory.Exists(Staging)) Directory.Delete(Staging, recursive: true);
        Directory.CreateDirectory(Staging);
        var etags = ReadETags();
        var changed = false;
        foreach (var file in Files)
        {
            var have = Path.Combine(Current, file);
            using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + file);
            if (File.Exists(have) && etags.TryGetValue(file, out var tag) && EntityTagHeaderValue.TryParse(tag, out var etag))
                request.Headers.IfNoneMatch.Add(etag);
            using var response = await _http.SendAsync(request, ct);
            var target = Path.Combine(Staging, file);
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                File.Copy(have, target);
                continue;
            }
            response.EnsureSuccessStatusCode();  // one file missing: the set is not used
            await File.WriteAllBytesAsync(target, await response.Content.ReadAsByteArrayAsync(ct), ct);
            if (response.Headers.ETag is { } fresh) etags[file] = fresh.ToString();
            else etags.Remove(file);
            changed = true;
        }
        if (!changed || !IsUsable(Staging)) return false;
        await File.WriteAllTextAsync(Path.Combine(Staging, ETagFile), JsonSerializer.Serialize(etags), ct);
        // a crash between the two leaves no "current": the app's own files are used until the next start
        if (Directory.Exists(Current)) Directory.Delete(Current, recursive: true);
        Directory.Move(Staging, Current);
        return true;
    }

    Dictionary<string, string> ReadETags()
    {
        var path = Path.Combine(Current, ETagFile);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Icons of items that are new since the app's version; one that fails is tried again on the next start.</summary>
    async Task<bool> FetchIconsAsync(CancellationToken ct)
    {
        var data = JsonSerializer.Deserialize<QuestItemData>(
            await File.ReadAllTextAsync(Path.Combine(Current, "quest_items.json"), ct), QuestRepository.Json);
        var missing = (data?.Modes.Values ?? Enumerable.Empty<Dictionary<string, List<ItemObjective>>>())
            .SelectMany(m => m.Values).SelectMany(o => o).SelectMany(o => o.Items.Take(MaxIcons)).Distinct()
            .Where(id => id.All(char.IsAsciiLetterOrDigit))  // becomes a file name
            .Where(id => !IconDirs.Any(d => File.Exists(Path.Combine(d, id + ".png"))))
            .ToList();
        var any = false;
        foreach (var id in missing)
        {
            try
            {
                using var response = await _http.GetAsync($"{BaseUrl}icons/{id}.png", ct);
                if (!response.IsSuccessStatusCode) continue;
                var bytes = await response.Content.ReadAsByteArrayAsync(ct);
                Directory.CreateDirectory(Icons);
                var path = Path.Combine(Icons, id + ".png");
                await File.WriteAllBytesAsync(path + ".new", bytes, ct);
                File.Move(path + ".new", path, overwrite: true);
                any = true;
            }
            catch (Exception e) when (IsExpected(e)) { }
        }
        return any;
    }
}
