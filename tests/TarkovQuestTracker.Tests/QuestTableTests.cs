using TarkovQuestTracker.Core.Models;

namespace TarkovQuestTracker.Tests;

/// <summary>The reward columns of the quest table.</summary>
public sealed class QuestTableTests
{
    [Theory]
    [InlineData("165,000 Roubles", "₽165,000")]
    [InlineData("460 Dollars", "$460")]
    [InlineData("300 Euros", "€300")]
    [InlineData("???,??? Roubles", "–")]
    [InlineData("120,000 Euros (30,000 in PvE)", "–")]
    [InlineData("1× Toolset", "–")]
    public void Money_is_shown_only_when_the_amount_is_certain(string item, string expected) =>
        Assert.Equal(expected, new Rewards { Items = ["+1 Attention skill level", item] }.MoneyText);

    [Fact]
    public void Reputation_is_the_one_with_the_quests_trader()
    {
        var q = new Quest
        {
            Trader = "Skier",
            Rewards = new Rewards { Xp = 10000, Rep = [new() { Trader = "Prapor", Value = -0.1 }, new() { Trader = "Skier", Value = 0.25 }] },
        };
        Assert.Equal("+0.25", q.RepCell);
        Assert.Equal("10,000", q.XpCell);
        Assert.Equal("10,000 EXP · -0.1 Prapor · +0.25 Skier", q.Rewards.Summary);
    }

    [Fact]
    public void A_quest_without_rewards_shows_dashes()
    {
        var q = new Quest { Trader = "Ref" };
        Assert.Equal(["–", "–", "–", "–"], new[] { q.LevelCell, q.RepCell, q.XpCell, q.MoneyCell });
        Assert.False(q.Rewards.HasAny);
    }
}
