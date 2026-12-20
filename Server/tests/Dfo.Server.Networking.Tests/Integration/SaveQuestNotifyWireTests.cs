using System.Buffers.Binary;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Networking.Tests.Characterization;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Networking.Tests.Integration;

[Collection(CharacterizationCollection.Name)]
public sealed class SaveQuestNotifyWireTests
{
    private const ushort SaveQuestNotify = 0x01FB;

    [PvfFact]
    public async Task Save_quest_notify_persists_slot_order_replays_on_reentry_isolates_characters_and_clears()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);

        var allQuests = await server.Services.GetRequiredService<IQuestDefinitionSource>().GetAllAsync(ct);
        var sampleIds = allQuests
            .Where(q => q.QuestId > 0)
            .Select(q => q.QuestId)
            .OrderByDescending(id => id)
            .Take(4)
            .ToArray();
        Assert.Equal(4, sampleIds.Length);
        Assert.True(sampleIds[0] > sampleIds[1] && sampleIds[1] > sampleIds[2] && sampleIds[2] > sampleIds[3]);

        var credentials = await server.RegisterAndIssueTicketAsync("quest-notify-wire", ct);
        using var player = await server.ConnectAsync("quest-notify", ct);
        await player.LoginAsync(credentials.MId, credentials.Ticket, ct);
        await player.CreateCharacterAsync("TrackerOne", ct);
        await player.CreateCharacterAsync("TrackerTwo", ct);

        // Select character 1: initially all 4 tracking slots are 0.
        await player.SelectCharacterAsync(ct, rosterIndex: 0);
        var charOneId = player.WireUserId;
        Assert.Equal([0, 0, 0, 0], ReadAckNotifySlots(player.Frames.Last(frame => frame.Is(1, 0x0004)).Body));

        // Send 3 quests in descending ID order; expect fire-and-forget (no CMD 0x01FB reply).
        var beforeSave = player.Frames.Count();
        await player.SendAsync(SaveQuestNotify, BuildBody(sampleIds[0], sampleIds[1], sampleIds[2]), ct);
        await player.FenceAsync(ct);
        Assert.DoesNotContain(player.Frames.Skip(beforeSave), frame => frame.Is(1, SaveQuestNotify));
        Assert.Equal([sampleIds[0], sampleIds[1], sampleIds[2]], await ReadStoredNotifyAsync(server, charOneId, ct));

        // Switch to character 2: must see empty tracking slots (character isolation).
        await player.SendAsync(0x0007, [], ct);
        await player.FenceAsync(ct);
        await player.SelectCharacterAsync(ct, rosterIndex: 1);
        var charTwoId = player.WireUserId;
        Assert.NotEqual(charOneId, charTwoId);
        Assert.Equal([0, 0, 0, 0], ReadAckNotifySlots(player.Frames.Last(frame => frame.Is(1, 0x0004)).Body));
        Assert.Empty(await ReadStoredNotifyAsync(server, charTwoId, ct));

        // Re-select character 1: must replay exact reverse-ID slot order.
        await player.SendAsync(0x0007, [], ct);
        await player.FenceAsync(ct);
        await player.SelectCharacterAsync(ct, rosterIndex: 0);
        Assert.Equal(charOneId, player.WireUserId);
        Assert.Equal(
            [sampleIds[0], sampleIds[1], sampleIds[2], 0],
            ReadAckNotifySlots(player.Frames.Last(frame => frame.Is(1, 0x0004)).Body));

        // Save 4 quests (upper bound), then send an unknown quest ID and ensure previous 4 remain intact.
        await player.SendAsync(SaveQuestNotify, BuildBody(sampleIds), ct);
        await player.SendAsync(SaveQuestNotify, BuildBody(99_999_999), ct);
        await player.FenceAsync(ct);
        Assert.Equal(sampleIds, await ReadStoredNotifyAsync(server, charOneId, ct));

        // Clear all tracked quests (count = 0) and confirm relog replays all zeros.
        await player.SendAsync(SaveQuestNotify, [0x00], ct);
        await player.FenceAsync(ct);
        Assert.Empty(await ReadStoredNotifyAsync(server, charOneId, ct));

        await player.SendAsync(0x0007, [], ct);
        await player.FenceAsync(ct);
        await player.SelectCharacterAsync(ct, rosterIndex: 0);
        Assert.Equal([0, 0, 0, 0], ReadAckNotifySlots(player.Frames.Last(frame => frame.Is(1, 0x0004)).Body));
    }

    private static byte[] BuildBody(params int[] questIds)
    {
        var body = new byte[1 + (questIds.Length * sizeof(int))];
        body[0] = checked((byte)questIds.Length);
        for (var i = 0; i < questIds.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1 + (i * sizeof(int)), 4), questIds[i]);
        return body;
    }

    private static int[] ReadAckNotifySlots(ReadOnlySpan<byte> ackBody)
    {
        var premiumCount = ackBody[17];
        var offset = 18 + (premiumCount * 9) + 4 + (30 * 6);
        var slots = new int[4];
        for (var i = 0; i < 4; i++)
            slots[i] = BinaryPrimitives.ReadInt32LittleEndian(ackBody.Slice(offset + (i * 4), 4));
        return slots;
    }

    private static async Task<int[]> ReadStoredNotifyAsync(
        CharacterizationHost server, ushort characterId, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(
            $"Data Source={server.DatabasePath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT quest_id FROM character_quest_notify_selections WHERE character_id=$id ORDER BY slot_index";
        command.Parameters.AddWithValue("$id", characterId);
        var ids = new List<int>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            ids.Add(reader.GetInt32(0));
        return [.. ids];
    }
}
