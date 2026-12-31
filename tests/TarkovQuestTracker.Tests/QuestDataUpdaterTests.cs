using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using TarkovQuestTracker.Core.Models;
using TarkovQuestTracker.Core.Services;

namespace TarkovQuestTracker.Tests;

public sealed class QuestDataUpdaterTests : IDisposable
{
    static readonly string DataDir = QuestRepository.FindDataDir(AppContext.BaseDirectory);
    readonly string _root = Path.Combine(Path.GetTempPath(), "tqt-" + Guid.NewGuid().ToString("N"));
    string Bundled => Path.Combine(_root, "bundled");
    string Live => Path.Combine(_root, "questdata");
    string Current => Path.Combine(Live, "current");

    /// <summary>The repository's data files; a test changes what it serves.</summary>
    sealed class FakeRepo : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Served { get; } =
            QuestDataUpdater.Files.ToDictionary(f => f, f => File.ReadAllBytes(Path.Combine(DataDir, f)));
        public List<string> Sent { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var file = request.RequestUri!.AbsoluteUri[QuestDataUpdater.BaseUrl.Length..];
            if (!Served.TryGetValue(file, out var body)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var etag = new EntityTagHeaderValue($"\"{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body))}\"");
            if (request.Headers.IfNoneMatch.Contains(etag)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            Sent.Add(file);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
            response.Headers.ETag = etag;
            return Task.FromResult(response);
        }
    }

    readonly FakeRepo _repo = new();
    QuestDataUpdater Updater => new(Bundled, Live, new HttpClient(_repo));

    public QuestDataUpdaterTests()
    {
        Directory.CreateDirectory(Path.Combine(Bundled, "icons"));
        foreach (var f in QuestDataUpdater.Files) File.Copy(Path.Combine(DataDir, f), Path.Combine(Bundled, f));
        foreach (var f in Directory.GetFiles(Path.Combine(DataDir, "icons")))
            File.WriteAllBytes(Path.Combine(Bundled, "icons", Path.GetFileName(f)), [1]);
        SetDate("2026-12-01T00:00:00+00:00");
    }

    /// <summary>The date of the files that came with the app.</summary>
    void SetDate(string date)
    {
        var path = Path.Combine(Bundled, "meta.json");
        File.WriteAllText(path, Regex.Replace(File.ReadAllText(path), "\"scrapedAt\": \"[^\"]+\"", $"\"scrapedAt\": \"{date}\""));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Without_a_download_the_apps_own_quests_are_used() => Assert.Equal(Bundled, Updater.BestDir());

    [Fact]
    public async Task New_quests_reach_the_player_without_a_new_version()
    {
        File.WriteAllText(Path.Combine(Bundled, "tasks_tr.json"), "[]");  // an older app
        Assert.True(await Updater.RefreshAsync());
        Assert.Equal(Current, Updater.BestDir());
        Assert.NotEqual("[]", File.ReadAllText(Path.Combine(Current, "tasks_tr.json")));
    }

    [Fact]
    public async Task Nothing_changed_downloads_nothing()
    {
        Assert.True(await Updater.RefreshAsync());
        _repo.Sent.Clear();
        Assert.False(await Updater.RefreshAsync());
        Assert.Empty(_repo.Sent);
        Assert.Equal(Current, Updater.BestDir());
    }

    [Theory]
    [InlineData("tasks_en.json", "[]")]
    [InlineData("tasks_en.json", "<html>")]
    [InlineData("extracts.json", "{\"maps\":")]
    [InlineData("meta.json", null)]  // 404
    public async Task A_broken_set_keeps_the_last_good_one(string file, string? body)
    {
        Assert.True(await Updater.RefreshAsync());
        if (body == null) _repo.Served.Remove(file);
        else _repo.Served[file] = System.Text.Encoding.UTF8.GetBytes(body);
        Assert.False(await Updater.RefreshAsync());
        Assert.Equal(Current, Updater.BestDir());
        Assert.True(QuestDataUpdater.IsUsable(Current));
        Assert.False(Directory.Exists(Path.Combine(Live, "staging")));
    }

    [Fact]
    public async Task A_newer_app_version_wins_over_an_older_download()
    {
        Assert.True(await Updater.RefreshAsync());
        SetDate("2099-01-01T00:00:00+00:00");
        Assert.Equal(Bundled, Updater.BestDir());
        Assert.False(await Updater.RefreshAsync());
    }

    [Fact]
    public async Task Icons_of_new_items_are_downloaded_and_the_others_come_from_the_app()
    {
        var quest = QuestRepository.Load(DataDir, "en", GameMode.Pvp).ById["collector"];
        var (fresh, old) = (quest.ItemNeeds[0].ItemId, quest.ItemNeeds[1].ItemId);
        File.Delete(Path.Combine(Bundled, "icons", fresh + ".png"));
        _repo.Served[$"icons/{fresh}.png"] = [7];
        Assert.True(await Updater.RefreshAsync());

        var updater = Updater;
        var needs = QuestRepository.Load(updater.BestDir(), "en", GameMode.Pvp, updater.IconDirs).ById["collector"].ItemNeeds;
        Assert.Equal(Path.Combine(Live, "icons", fresh + ".png"), needs.Single(n => n.ItemId == fresh).IconPath);
        Assert.Equal(Path.Combine(Bundled, "icons", old + ".png"), needs.Single(n => n.ItemId == old).IconPath);
    }
}
