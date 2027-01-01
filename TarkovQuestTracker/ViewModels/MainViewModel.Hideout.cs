using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TarkovQuestTracker.Core.Models;
using TarkovQuestTracker.Core.Services;

namespace TarkovQuestTracker.ViewModels;

/// <summary>Hideout page: the levels the player has built (kept per game mode), and what the rest still takes.</summary>
public sealed partial class MainViewModel
{
    public BulkObservableCollection<HideoutStationVm> HideoutStations { get; } = [];
    /// <summary>Everything the levels not built yet take, by item.</summary>
    public BulkObservableCollection<HideoutItemRow> HideoutLeft { get; } = [];
    [ObservableProperty] private string _hideoutSummary = "";

    /// <summary>The mode and language <see cref="HideoutStations"/> were made for; null before the page was opened.</summary>
    (GameMode Mode, string Lang)? _hideoutFor;
    bool _hideoutLoading;

    /// <summary>The page was opened: the stations come with the flea files, downloaded first when they are not there yet.</summary>
    public async Task LoadHideoutAsync()
    {
        (GameMode Mode, string Lang) key = (Settings.Mode, Settings.Language);
        if (_hideoutFor == key && (_hideoutLoading || HideoutStations.Count > 0)) return;
        _hideoutFor = key;
        _hideoutLoading = true;
        Replace(HideoutStations, []);
        Replace(HideoutLeft, []);
        HideoutSummary = Loc.T("h.loading");
        var stations = await ReadStationsAsync(key);
        if (stations.Count == 0)
        {
            await RefreshPricesQuietlyAsync(key.Mode, key.Lang);
            stations = await ReadStationsAsync(key);
        }
        if (_hideoutFor != key) return;  // another mode or language was picked meanwhile: its own load goes on
        _hideoutLoading = false;
        Replace(HideoutStations, stations.Select(s => new HideoutStationVm(s, SetHideoutLevel)));
        RefreshHideout();
    }

    async Task<IReadOnlyList<HideoutStation>> ReadStationsAsync((GameMode Mode, string Lang) key)
    {
        try
        {
            return HideoutNeeds.Stations(await Flea.LoadAsync(key.Mode, key.Lang) ?? []);
        }
        catch (Exception e) when (FleaMarket.IsDownloadError(e))
        {
            return [];
        }
    }

    void SetHideoutLevel(string station, int level)
    {
        if (level > 0) Progress.Hideout[station] = level;
        else Progress.Hideout.Remove(station);
        SaveProgress();
        RefreshHideout();
    }

    /// <summary>The levels of the current progress on the page; another mode or language loads its stations again.</summary>
    void RefreshHideout()
    {
        if (_hideoutFor is not { } made) return;
        if (made != (Settings.Mode, Settings.Language))
        {
            _ = LoadHideoutAsync();
            return;
        }
        if (HideoutStations.Count == 0)
        {
            HideoutSummary = Loc.T(_hideoutLoading ? "h.loading" : "h.none");
            return;
        }
        foreach (var s in HideoutStations) s.Show(Progress.Hideout.GetValueOrDefault(s.Station.Id));
        var left = HideoutStations.SelectMany(s => s.Station.Parts.Where(p => p.Use.Level > s.Level))
            .GroupBy(p => p.Item.Id)
            .Select(g => new HideoutItemRow(g.First().Item.Name, g.Sum(p => p.Use.Count), g.Where(p => p.Use.Fir).Sum(p => p.Use.Count)))
            .OrderBy(r => r.Name, StringComparer.CurrentCulture)
            .ToList();
        Replace(HideoutLeft, left);
        HideoutSummary = Loc.F("h.summary", HideoutStations.Sum(s => s.Level), HideoutStations.Sum(s => s.Station.MaxLevel), left.Count);
    }
}

/// <summary>One item the hideout still takes; <paramref name="Fir"/> of them must be found in raid.</summary>
public sealed record HideoutItemRow(string Name, int Count, int Fir)
{
    public string CountText => $"×{Count:N0}";
    public string FirText => Fir == 0 ? "" : Fir == Count ? "FiR" : $"{Fir:N0} FiR";
}

/// <summary>A station's card: its level buttons and what the next level takes.</summary>
public sealed partial class HideoutStationVm : ObservableObject
{
    public HideoutStationVm(HideoutStation station, Action<string, int> set)
    {
        Station = station;
        // the highest built level again takes it back; any other sets the station to that level
        Levels = Enumerable.Range(1, station.MaxLevel)
            .Select(n => new HideoutLevelVm(n, new RelayCommand(() => set(station.Id, n == Level ? n - 1 : n)))).ToList();
    }

    public HideoutStation Station { get; }
    public IReadOnlyList<HideoutLevelVm> Levels { get; }
    [ObservableProperty] private int _level;
    [ObservableProperty] private bool _isDone;
    [ObservableProperty] private string _nextText = "";
    [ObservableProperty] private IReadOnlyList<HideoutItemRow> _nextItems = [];

    public void Show(int level)
    {
        Level = Math.Clamp(level, 0, Station.MaxLevel);
        IsDone = Level == Station.MaxLevel;
        foreach (var l in Levels) l.IsBuilt = l.Number <= Level;
        NextItems = Station.Parts.Where(p => p.Use.Level == Level + 1)
            .Select(p => new HideoutItemRow(p.Item.Name, p.Use.Count, p.Use.Fir ? p.Use.Count : 0)).ToList();
        NextText = IsDone ? Loc.T("h.done") : Loc.F(NextItems.Count > 0 ? "h.next" : "h.nextFree", Level + 1);
    }
}

public sealed partial class HideoutLevelVm(int number, IRelayCommand command) : ObservableObject
{
    public int Number => number;
    public IRelayCommand Command => command;
    [ObservableProperty] private bool _isBuilt;
}
