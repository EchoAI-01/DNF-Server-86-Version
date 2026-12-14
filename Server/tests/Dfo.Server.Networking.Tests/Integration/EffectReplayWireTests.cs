using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Application.World;
using Dfo.Server.Application.Benefits;
using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game.Dungeons;
using Microsoft.Extensions.DependencyInjection;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Networking.Tests.Characterization;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Networking.Tests.Integration;

/// <summary>
/// AC-009, the A half's item 3 (TASK-31 section 5.3): a client that resends an effect request it already had
/// settled, on the same connection and with the same frame sequence, gets a replay through the real TCP path:
/// no second settlement, no second charge, and the connection stays open.
/// </summary>
/// <remarks>
/// The request is USE_STACKABLE on a lucky star consumable (10002998), the real PVF item
/// <c>LuckyStarRentalWireTests</c> uses: one use credits the account one star and takes one from the stack.
/// The host is <see cref="CharacterizationHost"/>, used as it is. The game protocol cannot put an item into a
/// bag, so the stack comes from the character initialization setting, written once into SQLite before the
/// character is created: that is the server's own way of giving a new character items.
/// </remarks>
[Collection(CharacterizationCollection.Name)]
public sealed class EffectReplayWireTests
{
    private const int LuckyStar = 10002998;
    private const ushort UseStackable = 0x002C;

    [PvfFact]
    public async Task Random_disguise_replay_keeps_the_committed_model_and_charges_once()
    {
        const int item = 10002384;
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);
        await server.ExecuteSqlAsync(
            "INSERT INTO initialization_settings(kind,revision,input,updated_at,updated_by) VALUES('character',1," +
            $"'{{\"Level\":1,\"PersonalCargoLevel\":8,\"Items\":[{{\"ItemId\":{item},\"Count\":2}}]}}',0,'CostumeWire');", ct);
        var (account, ticket) = await server.RegisterAndIssueTicketAsync("costume-wire", ct);
        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(IPAddress.Loopback, server.GamePort, ct);
        using var player = new WireClient("costume", tcp);
        await player.LoginAsync(account, ticket, ct);
        await player.CreateCharacterAsync("costumes", ct);
        await player.SelectCharacterAsync(ct);
        await player.SendAsync(0x0023, Convert.FromHexString("DA01EA00056800"), ct);
        await player.FenceAsync(ct);
        var body = new byte[11];
        BinaryPrimitives.WriteInt16LittleEndian(body, Stack(server, item).Slot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(7), item);
        await player.SendAsync(UseStackable, body, ct);
        var sequence = SequenceOf(player);
        await player.ReadUntilAsync(frame => frame.Is(1, UseStackable), ct);
        await player.FenceAsync(ct);
        var session = server.Services.GetRequiredService<ISelectedSessionDomainService>().FindByCharacter(new(1))!;
        var disguises = server.Services.GetRequiredService<ITownDisguiseDomainService>();
        var clock = server.Services.GetRequiredService<TimeProvider>();
        var chosen = Assert.IsType<TownDisguiseAppearance>(disguises.ActiveDisguiseOf(session, clock.GetUtcNow()));
        Assert.Contains(chosen, new TownDisguiseAppearance[]
            { new(TownDisguiseModelKind.Monster, 64703), new(TownDisguiseModelKind.Creature, 191) });
        Assert.Equal(1, Stack(server, item).Count);
        await tcp.GetStream().WriteAsync(Frame(UseStackable, sequence, body), ct);
        await player.FenceAsync(ct);
        Assert.Equal(1, Stack(server, item).Count);
        Assert.Equal(chosen, disguises.ActiveDisguiseOf(session, clock.GetUtcNow()));
    }

    [PvfFact]
    public async Task Fixed_buff_and_counted_potions_refresh_once_at_their_own_settlement()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var host = await CharacterizationHost.StartAsync(null, ct);
        T Get<T>() where T : notnull => host.Services.GetRequiredService<T>();
        const int capsule = 10003676;
        await host.ExecuteSqlAsync(
            "INSERT INTO initialization_settings(kind,revision,input,updated_at,updated_by) VALUES('character',1," +
            $"'{{\"Level\":70,\"PersonalCargoLevel\":8,\"Items\":[{{\"ItemId\":{capsule},\"Count\":2}}," +
            "{\"ItemId\":10092889,\"Count\":1},{\"ItemId\":10092901,\"Count\":1}]}',0,'MatchWire');", ct);
        using var player = await host.EnterWorldAsync("match", "match-wire", "MatchHero", ct);
        await player.SendAsync(0x0023, Convert.FromHexString("DA01EA00056800"), ct);
        await player.FenceAsync(ct);
        var body = new byte[19];
        BinaryPrimitives.WriteInt16LittleEndian(body, Stack(host, capsule).Slot);
        body[7] = 111;
        var start = player.Frames.Count();
        await player.SendAsync(0x0204, body, ct);
        await player.FenceAsync(ct);
        var added = Assert.Single(player.Frames.Skip(start), f => f.Is(0, 0x01E8));
        Assert.Equal(1023, BinaryPrimitives.ReadInt32LittleEndian(added.Body[1..]));
        Assert.Equal(1, Stack(host, capsule).Count);
        foreach (var (item, id, count) in new[] { (10092889, 235, 5), (10092901, 241, 1) })
        {
            start = player.Frames.Count();
            var use = new byte[11];
            BinaryPrimitives.WriteInt16LittleEndian(use, Stack(host, item).Slot);
            BinaryPrimitives.WriteInt32LittleEndian(use.AsSpan(7), item);
            await player.SendAsync(UseStackable, use, ct);
            await player.FenceAsync(ct);
            var grant = Assert.Single(player.Frames.Skip(start), f => f.Is(0, 0x01E8));
            Assert.Equal(id, BinaryPrimitives.ReadInt32LittleEndian(grant.Body[1..]));
            Assert.Equal(count, BinaryPrimitives.ReadInt32LittleEndian(grant.Body[5..]));
            Assert.Equal(0, Stack(host, item, allowEmpty: true).Count);
        }
        start = player.Frames.Count();

        var cell = new MazeCell(0, 0);
        var layout = new DungeonLayout(33, 0, 1, 1, cell, cell, 4801, 9,
            new Dictionary<MazeCell, DungeonCellDefinition> { [cell] = DungeonCellDefinition.Fixed(4801) });
        var runId = DungeonRunId.New();
        var actor = new DungeonCellActorState(1, new(1, 20, 3), false, false, []);
        await TestGameplay.RunAsync(host.Services, () => TestUseCase.RunAsync(host.Services, async () =>
        {
            var query = Get<GameplayBenefitsQuery<DungeonCellCreationContext>>();
            var context = new DungeonCellCreationContext(runId, layout, cell, 4801, 0, Get<TimeProvider>().GetUtcNow(),
                [new(new(1), new(1), 0, true)]);
            var batch = await query.ReadAsync(context, ct, GameplayBenefitScope.Global, DropBenefitScopes.Run(runId));
            var roll = Assert.Single(batch.Effects<BossPotionRoll>());
            Assert.Equal(200, roll.Percent);
            actor = actor with { BossPotionHolders = roll.Holders };
            return true;
        }));
        var selected = Get<ISelectedSessionDomainService>().FindByCharacter(new(1))!;
        await TestGameplay.RunAsync(host.Services, () => TestUseCase.RunAsync(host.Services, () =>
            ValueTask.FromResult(Get<IDungeonRunEntryDomainService>().PreparePartyEntry([new(new(1), new(1), 0, true)],
                layout, 0, new(cell, 4801, 1, [actor], []), runId, Get<TimeProvider>().GetUtcNow()))));
        await TestGameplay.RunAsync(host.Services, () =>
        {
            Get<DungeonRunDeliveryRegistry>().Register(runId, [selected]);
            return Task.CompletedTask;
        });
        await player.SendAsync(0x0025, new byte[8], ct);
        await player.FenceAsync(ct);
        var death = new byte[62];
        BinaryPrimitives.WriteUInt32LittleEndian(death, actor.Sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4), player.WireUserId);
        await player.SendAsync(0x0027, death, ct);
        await player.FenceAsync(ct);
        var bossRemoved = Assert.Single(player.Frames.Skip(start), f => f.Is(0, 0x01E9));
        Assert.Equal(241, BinaryPrimitives.ReadInt32LittleEndian(bossRemoved.Body[1..]));
        start = player.Frames.Count();
        var result = Convert.FromHexString("0000000101000000000032320200000001000000000000002E6E0000302000002E6E0000483D0000090000000000000000EA8508F3");
        await player.SendAsync(0x002E, result, ct);
        await player.FenceAsync(ct);
        Assert.True(Get<IDungeonRunQueryDomainService>().Find(new CharacterId(1))?.IsSettled);
        var removed = Assert.Single(player.Frames.Skip(start), f => f.Is(0, 0x01E9));
        Assert.Equal(1023, BinaryPrimitives.ReadInt32LittleEndian(removed.Body[1..]));
        var update = Assert.Single(player.Frames.Skip(start), f => f.Is(0, 0x01E8));
        Assert.Equal(235, BinaryPrimitives.ReadInt32LittleEndian(update.Body[1..]));
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(update.Body[5..]));
        await player.SendAsync(0x002E, result, ct);
        await player.FenceAsync(ct);
        Assert.Single(player.Frames.Skip(start), f => f.Is(0, 0x01E9));
        Assert.Single(player.Frames.Skip(start), f => f.Is(0, 0x01E8));
    }

    [PvfFact]
    public async Task Selecting_restores_the_persisted_grade_and_use_replaces_it_once()
    {
        const int item = 10008223;
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        // Only the test host attaches a separate, inventory-free event reward to this transaction.
        await using var server = await CharacterizationHost.StartAsync(new CharacterizationOptions
        {
            Decorate = services => services.Decorate<IApplyEffectsDomainService>((_, inner) => new BonusGift(inner))
        }, ct);
        await server.ExecuteSqlAsync(
            "INSERT INTO initialization_settings(kind,revision,input,updated_at,updated_by) VALUES('character',1," +
            $"'{{\"Level\":1,\"PersonalCargoLevel\":8,\"Items\":[{{\"ItemId\":{item},\"Count\":2}}]}}',0,'PotionWire');", ct);
        var (account, ticket) = await server.RegisterAndIssueTicketAsync("potion-wire", ct);
        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(IPAddress.Loopback, server.GamePort, ct);
        using var player = new WireClient("potion", tcp);
        await player.LoginAsync(account, ticket, ct);
        await player.CreateCharacterAsync("potions", ct);
        await server.ExecuteSqlAsync(
            $"INSERT INTO character_potion_buffs SELECT character_id,5,{item},1107,{DateTimeOffset.UtcNow.AddDays(1).UtcTicks} FROM characters WHERE name='potions';", ct);
        await player.SelectCharacterAsync(ct);
        var restored = Assert.Single(player.Frames, frame => frame.Is(0, 0x01E8) &&
            BinaryPrimitives.ReadInt32LittleEndian(frame.Body[1..]) == 1107);
        Assert.Equal(17, restored.Body.Length);
        var seen = player.Frames.Count();
        var body = new byte[11];
        BinaryPrimitives.WriteInt16LittleEndian(body, Stack(server, item).Slot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(7), item);
        await player.SendAsync(UseStackable, body, ct);
        var sequence = SequenceOf(player);
        await player.ReadUntilAsync(frame => frame.Is(1, UseStackable), ct);
        await player.FenceAsync(ct);
        var gift = Assert.Single(player.Frames.Skip(seen), frame => frame.Is(0, 0x032D));
        Assert.Equal(4, gift.Body.Length);
        Assert.Equal(10003418, BinaryPrimitives.ReadInt32LittleEndian(gift.Body));
        var delta = player.Frames.Skip(seen).Where(frame => frame.Is(0, 0x01E8) || frame.Is(0, 0x01E9)).ToArray();
        Assert.Equal(2, delta.Length);
        Assert.True(delta[0].Is(0, 0x01E9));
        Assert.Equal(1107, BinaryPrimitives.ReadInt32LittleEndian(delta[0].Body[1..]));
        Assert.True(delta[1].Is(0, 0x01E8));
        Assert.InRange(BinaryPrimitives.ReadInt32LittleEndian(delta[1].Body[1..]), 1106, 1108);
        await tcp.GetStream().WriteAsync(Frame(UseStackable, sequence, body), ct);
        await player.FenceAsync(ct);
        Assert.Equal(1, Stack(server, item).Count);
        Assert.Equal(2, player.Frames.Skip(seen).Count(frame => frame.Is(0, 0x01E8) || frame.Is(0, 0x01E9)));
        Assert.Single(player.Frames.Skip(seen), frame => frame.Is(0, 0x032D));
    }

    private sealed class BonusGift(IApplyEffectsDomainService inner) : IApplyEffectsDomainService
    {
        public ValueTask<ApplyEffectsResult> ApplyAsync(EffectExecutionContext context,
            IReadOnlyList<DomainEffect> effects, CancellationToken ct) =>
            inner.ApplyAsync(context, effects.Any(effect => effect is GrantPotionBuffEffect)
                ? [.. effects, new GrantAutoUseSpecialBuffEffect(10003418)] : effects, ct);
    }

    [PvfFact]
    public async Task Resending_a_committed_effect_request_on_the_same_connection_replays_without_a_second_charge_and_keeps_the_connection()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        await using var server = await CharacterizationHost.StartAsync(null, timeout.Token);
        await server.ExecuteSqlAsync(
            "INSERT INTO initialization_settings(kind,revision,input,updated_at,updated_by) VALUES('character',1," +
            $"'{{\"Level\":1,\"PersonalCargoLevel\":8,\"Items\":[{{\"ItemId\":{LuckyStar},\"Count\":2}}]}}',0,'EffectReplayWireTests');",
            timeout.Token);
        var (mId, ticket) = await server.RegisterAndIssueTicketAsync("effect-replay", timeout.Token);
        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(IPAddress.Loopback, server.GamePort, timeout.Token);
        using var player = new WireClient("player", tcp);
        await player.LoginAsync(mId, ticket, timeout.Token);
        await player.CreateCharacterAsync("replayer", timeout.Token);
        await player.SelectCharacterAsync(timeout.Token);
        var (slot, before) = Stack(server);
        Assert.Equal(2, before);
        Assert.Equal(0, LuckyStars(server));
        var body = new byte[11];
        BinaryPrimitives.WriteInt16LittleEndian(body, slot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(7), LuckyStar);

        await player.SendAsync(UseStackable, body, timeout.Token);
        var sequence = SequenceOf(player);
        var answered = await player.ReadUntilAsync(frame => frame.Is(0x01, UseStackable), timeout.Token);
        await player.FenceAsync(timeout.Token);
        Assert.Equal(1, Stack(server).Count);
        Assert.Equal(1, LuckyStars(server));

        // The same request again, with the sequence it first went out with: the client resending a request
        // whose answer it did not see.
        var seen = player.Frames.Count();
        await tcp.GetStream().WriteAsync(Frame(UseStackable, sequence, body), timeout.Token);
        await player.FenceAsync(timeout.Token);
        var replayed = player.Frames.Skip(seen).ToArray();

        Assert.DoesNotContain(replayed, frame => frame.Is(0x01, UseStackable));
        Assert.Contains(replayed, frame => frame.IsNoti);
        Assert.Equal(1, Stack(server).Count);
        Assert.Equal(1, LuckyStars(server));
        Assert.True(answered.Body.Length > 0);
        await player.SendAsync(0x0003, [], timeout.Token);
        var exit = await player.ReadUntilAsync(frame => frame.Is(0x01, 0x0003), timeout.Token);
        Assert.Equal([1], exit.Body.ToArray());
        Assert.False(player.IsClosed);
    }

    /// <summary>The sequence of the frame <paramref name="client"/> sent last; the client keeps it private.</summary>
    private static ushort SequenceOf(WireClient client)
    {
        var field = typeof(WireClient).GetField("sequence", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return (ushort)field.GetValue(client)!;
    }

    private static byte[] Frame(ushort type, ushort sequence, byte[] body)
    {
        var frame = new byte[14 + body.Length];
        frame[0] = 0x01;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1), type);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(3), checked((uint)frame.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(12), sequence);
        body.CopyTo(frame.AsSpan(14));
        return frame;
    }

    private static (short Slot, int Count) Stack(CharacterizationHost server, int item = LuckyStar, bool allowEmpty = false)
    {
        using var connection = new SqliteConnection($"Data Source={server.DatabasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT s.slot_index, s.count FROM item_slots s JOIN items i ON s.core_uid=i.item_uid " +
            "WHERE s.owner_scope='character' AND s.list_type=0 AND substr(hex(i.item_core),3,8)='" +
            Convert.ToHexString(BitConverter.GetBytes(item)) + "'";
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            Assert.True(allowEmpty, $"Item {item} is not in the bag");
            return default;
        }
        var stack = (checked((short)reader.GetInt64(0)), checked((int)reader.GetInt64(1)));
        Assert.False(reader.Read(), "the requested item is in more than one slot");
        return stack;
    }

    private static long LuckyStars(CharacterizationHost server)
    {
        using var connection = new SqliteConnection($"Data Source={server.DatabasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT lucky_star FROM accounts";
        return Convert.ToInt64(command.ExecuteScalar());
    }
}
