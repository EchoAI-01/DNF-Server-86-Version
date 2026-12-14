using Dfo.Pvf.Tests.Support;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfEquipmentRepairDefinitionSourceTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("[grade]")]
    [InlineData("[repair price]")]
    [InlineData("[durability]")]
    public async Task Repair_uses_root_values_and_rejects_duplicate_root_fields(string? duplicate)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("equipment", "equipment.lst").Int(9001).Quoted("growth.equ").End();
        var equipment = builder.AddScript("equipment", "growth.equ")
            .Tag("[grade]").Int(45).Tag("[repair price]").Int(1200).Tag("[durability]").Int(25)
            .Tag("[level linear ability]").Int(1).Int(65)
            .Tag("[grade]").Int(2).Int(64).Tag("[repair price]").Int(2000).Int(65000)
            .Tag("[/level linear ability]");
        if (duplicate is not null) equipment.Tag(duplicate).Int(1);
        equipment.End();

        var path = Path.Combine(Path.GetTempPath(), $"dfo-growth-repair-{Guid.NewGuid():N}.pvf");
        try
        {
            File.WriteAllBytes(path, builder.Build());
            using var provider = new PvfArchiveProvider(new PvfContentOptions { ArchivePath = path });
            var source = new PvfEquipmentRepairDefinitionSource(provider);
            EquipmentRepairDefinition? expected = duplicate is null ? new(1200, 45, 25) : null;
            Assert.Equal(expected, await source.GetAsync(9001, default));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Non_durable_and_unpriced_durable_scripts_are_separated_cleanly()
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("equipment", "equipment.lst")
            .Int(9101).Quoted("ring_with_price.equ")
            .Int(9102).Quoted("title_without_grade.equ")
            .Int(9103).Quoted("zero_durability_flag.equ")
            .Int(9104).Quoted("charm_without_price.equ")
            .Int(9105).Quoted("weapon_zero_price.equ")
            .End();
        builder.AddScript("equipment", "ring_with_price.equ")
            .Tag("[grade]").Int(56).Tag("[repair price]").Int(53760).End();
        builder.AddScript("equipment", "title_without_grade.equ")
            .Tag("[rarity]").Int(2).End();
        builder.AddScript("equipment", "zero_durability_flag.equ")
            .Tag("[grade]").Int(10).Tag("[durability]").Int(0).End();
        builder.AddScript("equipment", "charm_without_price.equ")
            .Tag("[grade]").Int(20).Tag("[durability]").Int(100).End();
        builder.AddScript("equipment", "weapon_zero_price.equ")
            .Tag("[grade]").Int(17).Tag("[repair price]").Int(0).Tag("[durability]").Int(35).End();

        var path = Path.Combine(Path.GetTempPath(), $"dfo-repair-kinds-{Guid.NewGuid():N}.pvf");
        try
        {
            File.WriteAllBytes(path, builder.Build());
            using var provider = new PvfArchiveProvider(new PvfContentOptions { ArchivePath = path });
            var source = new PvfEquipmentRepairDefinitionSource(provider);
            Assert.Equal(new EquipmentRepairDefinition(0, 56, 0), await source.GetAsync(9101, default));
            Assert.Equal(new EquipmentRepairDefinition(0, 0, 0), await source.GetAsync(9102, default));
            Assert.Equal(new EquipmentRepairDefinition(0, 10, 0), await source.GetAsync(9103, default));
            Assert.Null(await source.GetAsync(9104, default));
            Assert.Null(await source.GetAsync(9105, default));
        }
        finally { File.Delete(path); }
    }

    [SkippableFact]
    public async Task Observed_sword_and_archive_cost_rate_match_the_live_quote_inputs()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfEquipmentRepairDefinitionSource(provider);
        var sword = await source.GetAsync(101010437, default);
        Assert.NotNull(sword);
        Assert.Equal((1680, 3, (ushort)45),
            (sword.RepairPrice, sword.Grade, sword.MaxDurability));
        var rates = await source.RatesAsync(default);
        Assert.NotNull(rates);
        Assert.Equal(0.08415f, rates.Value.CostRate);
        Assert.Equal(1f, rates.Value.UpgradeRates[0]);
        var nondurableBracelet = await source.GetAsync(100310669, default);
        Assert.NotNull(nondurableBracelet);
        Assert.Equal((0, 7, (ushort)0),
            (nondurableBracelet.RepairPrice, nondurableBracelet.Grade, nondurableBracelet.MaxDurability));
        Assert.Equal(new EquipmentRepairDefinition(0, 56, 0), await source.GetAsync(100330454, default));
        Assert.Equal(new EquipmentRepairDefinition(0, 0, 0), await source.GetAsync(2681000, default));
        Assert.Equal(new EquipmentRepairDefinition(0, 63, 0), await source.GetAsync(400340152, default));
        Assert.Null(await source.GetAsync(400360005, default));
        Assert.Equal(new EquipmentRepairDefinition(261506, 20, 100), await source.GetAsync(400360012, default));
        Assert.Null(await source.GetAsync(int.MaxValue, default));
    }
}
