using System.Buffers.Binary;
using Dfo.Server.Abstractions.Activities;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Application.Quests;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.ImageCommunication;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Quests;

public sealed class ImageCommunicationTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void Rule_service_matches_any_entry_whose_required_quests_are_all_carried()
    {
        var rules = new ImageCommunicationRuleService(new StubContent(new(10000, [
            new(2000, [2555]),
            new(2001, [2588]),
        ])));

        Assert.Null(rules.ResolveChargeGold(new HashSet<int>()));
        Assert.Null(rules.ResolveChargeGold(new HashSet<int> { 2554 }));
        Assert.Equal(10000, rules.ResolveChargeGold(new HashSet<int> { 2555 }));
        Assert.Equal(10000, rules.ResolveChargeGold(new HashSet<int> { 2588 }));
        Assert.Equal(10000, rules.ResolveChargeGold(new HashSet<int> { 1016, 2555, 2588 }));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Codec_matches_a21_empty_request_and_two_u32_success_or_two_byte_refusal()
    {
        var decoder = new ImageCommunicationUseDecoder();
        var metadata = new GameMessageMetadata(1, 0x01DC, 0, 1);

        var valid = Assert.IsType<ImageCommunicationUseRequest>(decoder.Decode(metadata, []));
        Assert.True(valid.ValidBody);

        var invalid = Assert.IsType<ImageCommunicationUseRequest>(decoder.Decode(metadata, [0x01]));
        Assert.False(invalid.ValidBody);

        var encoder = new ImageCommunicationUseReplyEncoder();
        var ok = Assert.Single(encoder.Encode(new ImageCommunicationUseReply(0, 10000, 40000)));
        Assert.True(Is(ok, 1, 0x01DC));
        Assert.Equal(new byte[] { 1, 0x10, 0x27, 0x00, 0x00, 0x40, 0x9C, 0x00, 0x00 }, ok[15..]);

        var poor = Assert.Single(encoder.Encode(new ImageCommunicationUseReply(0x0A)));
        Assert.True(Is(poor, 1, 0x01DC));
        Assert.Equal(new byte[] { 0, 0x0A }, poor[15..]);
    }

    [Theory]
    [InlineData(2555, 1)]
    [InlineData(2555, 0)]
    [InlineData(2588, 1)]
    public async Task Deducts_charge_gold_and_replies_with_charge_and_remaining_gold(int questId, int triggerValue)
    {
        using var fixture = CreateFixture();
        fixture.Sql("UPDATE character_stats SET carried_gold=50000 WHERE character_id=1");
        fixture.Sql($"INSERT INTO character_active_quests(character_id, slot, quest_id, trigger_value) VALUES(1, 0, {questId}, {triggerValue})");

        await SendAsync(fixture, 1);

        Assert.Equal(40000, fixture.Gold);
        var reply = Assert.Single(fixture.Sender.Outbound.Frames);
        Assert.True(Is(reply, 1, 0x01DC));
        Assert.Equal(9, reply.Length - 15);
        Assert.Equal(1, reply[15]);
        Assert.Equal(10000u, BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(16, 4)));
        Assert.Equal(40000u, BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(20, 4)));
    }

    [Fact]
    public async Task Refuses_with_0x0A_when_gold_is_insufficient_and_preserves_gold()
    {
        using var fixture = CreateFixture();
        fixture.Sql("UPDATE character_stats SET carried_gold=9999 WHERE character_id=1");
        fixture.Sql("INSERT INTO character_active_quests(character_id, slot, quest_id, trigger_value) VALUES(1, 0, 2555, 1)");

        await SendAsync(fixture, 1);

        Assert.Equal(9999, fixture.Gold);
        var reply = Assert.Single(fixture.Sender.Outbound.Frames);
        Assert.True(Is(reply, 1, 0x01DC));
        Assert.Equal(new byte[] { 0, 0x0A }, reply[15..]);
    }

    [Fact]
    public async Task Refuses_without_deducting_gold_when_no_required_quest_is_active_or_body_is_nonempty()
    {
        using var fixture = CreateFixture();
        fixture.Sql("UPDATE character_stats SET carried_gold=50000 WHERE character_id=1");

        await SendAsync(fixture, 1);
        Assert.Equal(50000, fixture.Gold);
        Assert.Equal(new byte[] { 0, 0x04 }, Assert.Single(fixture.Sender.Outbound.Frames)[15..]);

        fixture.Sql("INSERT INTO character_active_quests(character_id, slot, quest_id, trigger_value) VALUES(1, 0, 2555, 1)");
        await SendAsync(fixture, 2, [0x01]);
        Assert.Equal(50000, fixture.Gold);
        Assert.Equal(new byte[] { 0, 0x04 }, fixture.Sender.Outbound.Frames.Last()[15..]);
    }

    [Fact]
    public async Task Refuses_when_character_holds_a_conflicting_dungeon_activity()
    {
        using var fixture = CreateFixture(services =>
            services.AddSingleton<ICharacterActivityAdmission>(new ConflictingAdmission(CharacterActivity.OrdinaryDungeon)));
        fixture.Sql("UPDATE character_stats SET carried_gold=50000 WHERE character_id=1");
        fixture.Sql("INSERT INTO character_active_quests(character_id, slot, quest_id, trigger_value) VALUES(1, 0, 2555, 1)");

        await SendAsync(fixture, 1);

        Assert.Equal(50000, fixture.Gold);
        var reply = Assert.Single(fixture.Sender.Outbound.Frames);
        Assert.True(Is(reply, 1, 0x01DC));
        Assert.Equal(new byte[] { 0, 0x04 }, reply[15..]);
    }

    private static ShopFixture CreateFixture(Action<IServiceCollection>? extra = null) =>
        new(services =>
        {
            services.AddSingleton<IImageCommunicationContentSource>(new StubContent(new(10000, [
                new(2000, [2555]),
                new(2001, [2588]),
            ])));
            extra?.Invoke(services);
        });

    private static ValueTask SendAsync(ShopFixture fixture, ushort sequence, byte[]? body = null) =>
        EffectRequestTransport.SendRaw(fixture, new GameMessageMetadata(1, 0x01DC, 0, sequence), body ?? []);

    private static bool Is(byte[] frame, byte family, ushort type) =>
        frame[0] == family && BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)) == type;

    private sealed class StubContent(ImageCommunicationDefinition definition) : IImageCommunicationContentSource
    {
        public ImageCommunicationDefinition GetDefinition() => definition;
    }

    private sealed class ConflictingAdmission(CharacterActivity activity) : ICharacterActivityAdmission
    {
        public CharacterActivity? Conflict(ActivityAdmission action, Data.World.SelectedSessionIdentity session) =>
            action == ActivityAdmission.ImageCommunication ? activity : null;
    }
}
