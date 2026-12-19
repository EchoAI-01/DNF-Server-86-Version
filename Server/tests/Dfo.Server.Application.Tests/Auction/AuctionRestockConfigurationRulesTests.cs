using Dfo.Server.Application.Auction;
using Dfo.Server.Data.Auction;
using Xunit;

namespace Dfo.Server.Application.Tests.Auction;

public sealed class AuctionRestockConfigurationRulesTests
{
    [Fact]
    public void The_compiled_default_is_a_valid_preset()
    {
        var validated = AuctionRestockConfigurationRules.Validate(AuctionRestockConfiguration.Default);

        Assert.Equal(AuctionRestockConfiguration.Default.Equipment.TargetRowsMin, validated.Equipment.TargetRowsMin);
        Assert.Equal(AuctionRestockConfiguration.Default.Equipment.Families, validated.Equipment.Families);
        Assert.Equal([2, 3], validated.RarityRules.Select(rule => rule.Rarity));
        Assert.Empty(validated.PriceRules);
        Assert.Empty(validated.ItemRules);
    }

    [Fact]
    public void Duplicate_and_missing_pair_rules_are_refused()
    {
        var duplicateRarity = AuctionRestockConfiguration.Default with
        {
            RarityRules =
            [
                new(AuctionRestockCategory.Equipment, 2, true, null, null, null, null),
                new(AuctionRestockCategory.Equipment, 2, false, null, null, null, null),
            ],
        };
        Assert.Contains("稀有度规则重复", Assert.Throws<ArgumentException>(() =>
            AuctionRestockConfigurationRules.Validate(duplicateRarity)).Message);

        var duplicatePrice = AuctionRestockConfiguration.Default with
        {
            PriceRules =
            [
                new(AuctionRestockCategory.Equipment, 2, 100, 80, 120),
                new(AuctionRestockCategory.Equipment, 2, 90, 80, 120),
            ],
        };
        Assert.Contains("价格规则重复", Assert.Throws<ArgumentException>(() =>
            AuctionRestockConfigurationRules.Validate(duplicatePrice)).Message);

        var halfPair = AuctionRestockConfiguration.Default with
        {
            ItemRules = [new(600, true, 4, null, null, null, null, null, null)],
        };
        Assert.Contains("上下限必须同时填写", Assert.Throws<ArgumentException>(() =>
            AuctionRestockConfigurationRules.Validate(halfPair)).Message);
    }

    [Fact]
    public void Out_of_range_values_and_gold_rules_are_refused()
    {
        Assert.Throws<ArgumentException>(() => AuctionRestockConfigurationRules.Validate(
            AuctionRestockConfiguration.Default with { MaxListingsPerSeller = 0 }));
        Assert.Throws<ArgumentException>(() => AuctionRestockConfigurationRules.Validate(
            AuctionRestockConfiguration.Default with { Gold = AuctionRestockConfiguration.Default.Gold with { PriceMinPercent = 120, PriceMaxPercent = 100 } }));
        Assert.Throws<ArgumentException>(() => AuctionRestockConfigurationRules.Validate(
            AuctionRestockConfiguration.Default with
            {
                RarityRules = [new(AuctionRestockCategory.Gold, 2, true, null, null, null, null)],
            }));
        Assert.Throws<ArgumentException>(() => AuctionRestockConfigurationRules.Validate(
            AuctionRestockConfiguration.Default with
            {
                ItemRules = [new(600, null, null, null, null, null, 0, null, null)],
            }));
    }
}
