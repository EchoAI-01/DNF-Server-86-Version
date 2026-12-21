using System.Buffers.Binary;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Networking.Runtime;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class SkillPointBookIntegrationTests
{
    private const int Sp20Book = 1038;

    [Fact]
    public async Task Sp20_book_uses_001e_consumes_one_adds_twenty_sp_and_replays_without_double_grant()
    {
        using var fixture = SpBookFixture();
        await fixture.Host.Seed(5, Sp20Book, 2);
        var counter = new GameInboundFrameCounter();

        await Send(fixture, counter);

        Assert.Equal(1, fixture.Host.Count(Sp20Book));
        Assert.Equal(20, fixture.Host.Scalar("SELECT bonus_sp FROM characters WHERE character_id=1"));
        Assert.Equal(0, fixture.Host.Scalar("SELECT bonus_tp FROM characters WHERE character_id=1"));
        var frames = fixture.Host.Sender.Messages.Select(fixture.Encode).ToArray();
        Assert.Equal(Convert.FromHexString("010500FF0000000000000000"), frames[0][15..]);
        Assert.Contains(frames.Skip(1), f => Type(f) == 0x000E);
        var experience = Assert.Single(frames.Skip(1), f => Type(f) == 0x0025);
        Assert.Equal((ushort)120, BinaryPrimitives.ReadUInt16LittleEndian(experience.AsSpan(15 + 0x09)));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(experience.AsSpan(15 + 0x0D)));
        var skillInfo = Assert.Single(frames.Skip(1), f => Type(f) == 0x0013);
        Assert.Equal((ushort)120, BinaryPrimitives.ReadUInt16LittleEndian(skillInfo.AsSpan(15)));

        await Send(fixture, counter);

        Assert.Equal(1, fixture.Host.Count(Sp20Book));
        Assert.Equal(20, fixture.Host.Scalar("SELECT bonus_sp FROM characters WHERE character_id=1"));
        var replay = Assert.Single(fixture.Host.Sender.Batches);
        Assert.DoesNotContain(replay.Frames, f => f[0] == 1 && Type(f) == 0x001E);
        var replayExperience = Assert.Single(replay.Frames, f => Type(f) == 0x0025);
        Assert.Equal((ushort)120,
            BinaryPrimitives.ReadUInt16LittleEndian(replayExperience.AsSpan(15 + 0x09)));
    }

    [SkippableTheory]
    [InlineData(1031, 85, 5, 0, true)]
    [InlineData(1038, 85, 20, 0, true)]
    [InlineData(1204, 85, 0, 1, true)]
    [InlineData(1205, 85, 0, 5, true)]
    [InlineData(80003, 85, 5, 0, true)]
    [InlineData(1204, 49, 0, 0, false)]
    [InlineData(1205, 49, 0, 0, false)]
    public async Task Real_pvf_sp_and_tp_books_follow_their_declared_level_rules(
        int item, byte level, int sp, int tp, bool allowed)
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PVF_ARCHIVE_PATH")),
            "PVF_ARCHIVE_PATH is not available.");
        using var fixture = new CeraShopFixture(useArchive: true,
            configure: services => UseBonusAwarePoints(services));
        fixture.Host.SetLevel(level);
        fixture.Host.Sql("INSERT INTO character_condition(character_id,pc_room_state) VALUES(1,0)");
        await fixture.Host.Seed(5, item, 2);

        await Send(fixture, new());

        Assert.Equal(allowed ? 1 : 2, fixture.Host.Count(item));
        Assert.Equal(allowed ? sp : 0, fixture.Host.Scalar("SELECT bonus_sp FROM characters WHERE character_id=1"));
        Assert.Equal(allowed ? tp : 0, fixture.Host.Scalar("SELECT bonus_tp FROM characters WHERE character_id=1"));
        var frames = fixture.Host.Sender.Messages.Select(fixture.Encode).ToArray();
        Assert.Equal(allowed ? (byte)1 : (byte)0, frames[0][15]);
        if (!allowed)
        {
            Assert.Equal((byte)14, frames[0][16]);
            return;
        }
        var experience = Assert.Single(frames.Skip(1), f => Type(f) == 0x0025);
        Assert.Equal((ushort)(100 + sp), BinaryPrimitives.ReadUInt16LittleEndian(experience.AsSpan(15 + 0x09)));
        Assert.Equal((ushort)tp, BinaryPrimitives.ReadUInt16LittleEndian(experience.AsSpan(15 + 0x0D)));
        var skillInfo = Assert.Single(frames.Skip(1), f => Type(f) == 0x0013);
        Assert.Equal((ushort)(100 + sp), BinaryPrimitives.ReadUInt16LittleEndian(skillInfo.AsSpan(15)));
    }

    [Fact]
    public async Task Bonus_point_write_failure_rolls_back_the_book_and_returns_a_failure_ack()
    {
        using var fixture = SpBookFixture();
        await fixture.Host.Seed(5, Sp20Book, 2);
        fixture.Host.Sql("CREATE TRIGGER fail_bonus_points BEFORE UPDATE OF bonus_sp ON characters BEGIN SELECT RAISE(ABORT,'forced'); END;");

        await Send(fixture, new());

        Assert.Equal(2, fixture.Host.Count(Sp20Book));
        Assert.Equal(0, fixture.Host.Scalar("SELECT bonus_sp FROM characters WHERE character_id=1"));
        var response = fixture.Encode(fixture.Host.Sender.Messages[0]);
        Assert.Equal(Convert.FromHexString("0002"), response[15..]);
    }

    private static CeraShopFixture SpBookFixture()
    {
        var fixture = new CeraShopFixture(configure: services =>
        {
            services.AddSingleton<IItemUseRuleDefinitionSource>(
                new FakeItemUseRules((Sp20Book, ItemUseRules.Potion(cooldownMilliseconds: 0))));
            UseBonusAwarePoints(services);
        });
        fixture.Content.Placements[Sp20Book] = new(2, 100,
            new(BusinessInventorySpace.Consumable, 0, 55));
        fixture.Host.SetLevel(85);
        return fixture;
    }

    private static void UseBonusAwarePoints(IServiceCollection services) =>
        services.AddSingleton<ICharacterSkillPointDomainService>(sp =>
            new BonusAwarePoints(sp.GetRequiredService<ICharacterEntryTable>()));

    private static ushort Type(byte[] frame) => BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1));

    private static async Task Send(CeraShopFixture fixture, GameInboundFrameCounter counter)
    {
        var registration = fixture.Host.Services.GetServices<GameMessageDecoderRegistration>()
            .Single(x => x.Selector == 1 && x.Type == 0x001E);
        var decoder = (IGameMessageDecoder)fixture.Host.Services.GetRequiredService(registration.DecoderType);
        var (ordinal, fresh) = counter.Observe(1);
        byte[] body = [5, 0];
        var metadata = new GameMessageMetadata(1, 0x001E, 0, 1)
        {
            InboundOrdinal = ordinal,
            SequenceIsFresh = fresh,
        }.WithRawBody(body);
        var request = decoder.Decode(metadata, body)!;
        await fixture.Host.Services.GetRequiredService<INetworkMessageDispatcher>()
            .DispatchAsync(new(fixture.Host.Connection), request, default);
    }

    private sealed class BonusAwarePoints(ICharacterEntryTable entries) : ICharacterSkillPointDomainService
    {
        public async ValueTask<CharacterSkillPointLedger?> LedgerAsync(CharacterId id, CancellationToken ct,
            SkillGroup group = SkillGroup.Pve)
        {
            var bonus = await entries.FindBonusPointsAsync(id, ct);
            if (bonus is null) return null;
            var sp = 100 + bonus.BonusSp;
            var tp = bonus.BonusTp;
            return new CharacterSkillPointLedger(sp, sp, tp, tp, []);
        }

        public async ValueTask<CharacterSkillProtocolMirrorState?> RemainingAsync(CharacterId id, CancellationToken ct) =>
            (await LedgerAsync(id, ct))?.ToProtocolMirror();
    }
}
