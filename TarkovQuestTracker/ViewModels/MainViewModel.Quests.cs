using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TarkovQuestTracker.Core.Models;

namespace TarkovQuestTracker.ViewModels;

/// <summary>Quests page: the trader strip and the summary cards above the list.</summary>
public sealed partial class MainViewModel
{
    /// <summary>One tile per trader; the first one (key "") is all of them.</summary>
    public ObservableCollection<TraderTileVm> Traders { get; } = [];

    // the cards count what the type, trader and LL filters leave, so a card's number is what its click lists
    [ObservableProperty] private int _questsTotal;
    [ObservableProperty] private int _questsDone;
    /// <summary>Done / total, 0-1 (the bar of the first card).</summary>
    [ObservableProperty] private double _questsShare;
    [ObservableProperty] private int _questsAvailable;
    [ObservableProperty] private int _questsActive;
    [ObservableProperty] private int _questsKappa;
    [ObservableProperty] private int _questsKappaDone;
    /// <summary>More than one trader has quests of the picked type (the story has one: no strip).</summary>
    [ObservableProperty] private bool _hasTraderChoice = true;

    /// <summary>A summary card filters the list by its state; the card that is on goes back to all.</summary>
    [RelayCommand]
    void ToggleFilter(string? key)
    {
        if (key != null) Filter = Filter == key ? "all" : key;
    }

    bool InCategory(Quest q) => string.IsNullOrEmpty(CategoryFilter) || q.Category == CategoryFilter;
    bool WithTrader(Quest q) => string.IsNullOrEmpty(TraderFilter) || q.Trader == TraderFilter;
    bool WithLoyalty(Quest q) => string.IsNullOrEmpty(LoyaltyFilter) || q.TraderLoyalty == LoyaltyFilter;

    void RefreshQuestStats()
    {
        var typed = _repo.Quests.Where(InCategory).ToList();
        var traders = typed.Select(q => q.Trader).ToHashSet();
        HasTraderChoice = traders.Count > 1;
        var counted = typed.Where(WithLoyalty).ToList();
        foreach (var t in Traders)
        {
            var quests = t.Key == "" ? counted : counted.Where(q => q.Trader == t.Key).ToList();
            t.IsShown = t.Key == "" || traders.Contains(t.Key);
            t.Total = quests.Count;
            t.Done = quests.Count(q => Progress.Completed.Contains(q.Id));
        }

        var rows = counted.Where(WithTrader).Select(Row).ToList();
        QuestsTotal = rows.Count;
        QuestsDone = rows.Count(r => r.IsDone);
        QuestsShare = rows.Count == 0 ? 0 : (double)QuestsDone / rows.Count;
        QuestsAvailable = rows.Count(r => r.Status is QuestStatus.Available or QuestStatus.Active);
        QuestsActive = rows.Count(r => r.Status == QuestStatus.Active);
        QuestsKappa = rows.Count(r => r.Quest.IsKappa);
        QuestsKappaDone = rows.Count(r => r.Quest.IsKappa && r.IsDone);
    }
}

/// <summary>A trader in the strip above the quest list: portrait and how many of the quests are done.</summary>
public sealed partial class TraderTileVm(Option trader) : ObservableObject
{
    /// <summary>Trader name, "" = all traders.</summary>
    public string Key => trader.Key;
    public string Label => trader.Label;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private int _done;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private int _total;

    /// <summary>The trader has quests of the picked type.</summary>
    [ObservableProperty] private bool _isShown = true;

    public string CountText => $"{Done}/{Total}";

    public void Relabel()
    {
        trader.Relabel();
        OnPropertyChanged(nameof(Label));
    }
}
