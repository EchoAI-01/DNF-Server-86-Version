using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfImageCommunicationContentSourceTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void Parses_charge_and_npc_quest_requirements()
    {
        var definition = PvfImageCommunicationContentSource.Parse([
            Section("[image communication]"),
            Section("[charge]", 10000),
            Section("[summon time]", 20000),
            Section("[npc]"),
            Section("[npc index]", 2000),
            Section("[npc pos]", 5, 55),
            Section("[require quest]", 2555),
            Section("[/npc]"),
            Section("[npc]"),
            Section("[npc index]", 2001),
            Section("[require quest]", 2588, 2589),
            Section("[/npc]"),
            Section("[npc]"),
            Section("[npc index]", 2002),
            Section("[/npc]"),
            Section("[/image communication]"),
        ]);

        Assert.Equal(10000, definition.ChargeGold);
        Assert.Equal(3, definition.Npcs.Count);
        Assert.Equal(2000, definition.Npcs[0].NpcIndex);
        Assert.Equal([2555], definition.Npcs[0].RequiredQuestIds);
        Assert.Equal(2001, definition.Npcs[1].NpcIndex);
        Assert.Equal([2588, 2589], definition.Npcs[1].RequiredQuestIds);
        Assert.Equal(2002, definition.Npcs[2].NpcIndex);
        Assert.Empty(definition.Npcs[2].RequiredQuestIds);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Rejects_missing_charge_negative_charge_unterminated_or_duplicate_npc()
    {
        Assert.Throws<InvalidDataException>(() => PvfImageCommunicationContentSource.Parse([
            Section("[npc]"),
            Section("[npc index]", 2000),
            Section("[/npc]"),
        ]));

        Assert.Throws<InvalidDataException>(() => PvfImageCommunicationContentSource.Parse([
            Section("[charge]", -1),
            Section("[npc]"),
            Section("[npc index]", 2000),
            Section("[/npc]"),
        ]));

        Assert.Throws<InvalidDataException>(() => PvfImageCommunicationContentSource.Parse([
            Section("[charge]", 10000),
            Section("[npc]"),
            Section("[npc index]", 2000),
        ]));

        Assert.Throws<InvalidDataException>(() => PvfImageCommunicationContentSource.Parse([
            Section("[charge]", 10000),
            Section("[npc]"),
            Section("[npc index]", 2000),
            Section("[/npc]"),
            Section("[npc]"),
            Section("[npc index]", 2000),
            Section("[/npc]"),
        ]));
    }

    [SkippableFact]
    public void Reads_a21_imagecommunication_etc_from_archive()
    {
        var options = new PvfContentOptions();
        Skip.If(options.ResolveArchivePath() is null, "Script.pvf unavailable; set PVF_ARCHIVE_PATH.");
        using var provider = new PvfArchiveProvider(options);
        var definition = new PvfImageCommunicationContentSource(provider).GetDefinition();

        Assert.Equal(10000, definition.ChargeGold);
        Assert.Contains(definition.Npcs, npc => npc.NpcIndex == 2000 && npc.RequiredQuestIds.SequenceEqual([2555]));
        Assert.Contains(definition.Npcs, npc => npc.NpcIndex == 2001 && npc.RequiredQuestIds.SequenceEqual([2588]));
    }

    private static PvfSection Section(string name, params int[] values) =>
        new(name, values.Select(value => new PvfToken(PvfTokenKind.Int32, value)).ToArray());
}
