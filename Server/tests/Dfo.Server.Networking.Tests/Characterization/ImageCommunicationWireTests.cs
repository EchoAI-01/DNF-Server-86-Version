using System.Buffers.Binary;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Networking.Tests.Characterization;

[Collection(CharacterizationCollection.Name)]
public sealed class ImageCommunicationWireTests
{
    [PvfFact]
    public async Task Quest2555_video_call_deducts_gold_allows_resummon_completes_and_persists_on_reconnect()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);
        var exp79 = server.Services.GetRequiredService<IExperienceRuleService>().CharacterScale().ExperienceForLevel(79);

        using (var client = await server.EnterWorldAsync("video-call", "video-call-user", "MelvinCaller", ct,
            () => server.ExecuteSqlAsync($"""
                UPDATE characters SET level=79, exp={exp79}, town_id=14, area_id=1 WHERE character_id=1;
                UPDATE character_stats SET carried_gold=50000 WHERE character_id=1;
                INSERT INTO character_invisible_flags(character_id, slot_index, flag_value) VALUES(1, 2554, 1);
                """, ct)))
        {
            // Accept quest 2555 (0x001F: echoed 0x001F + u16 2555)
            var acceptReq = new byte[4];
            BinaryPrimitives.WriteUInt16LittleEndian(acceptReq.AsSpan(0, 2), 0x001F);
            BinaryPrimitives.WriteUInt16LittleEndian(acceptReq.AsSpan(2, 2), 2555);
            await client.SendAsync(0x001F, acceptReq, ct);
            var acceptReply = await client.ReadUntilAsync(f => f.Is(1, 0x001F), ct);
            Assert.Equal(1, acceptReply.Body[0]);

            // First video call (0x01DC, 0B body) with trigger=1 -> deducts 10000 gold (50000 -> 40000)
            await client.SendAsync(0x01DC, [], ct);
            var firstCall = await client.ReadUntilAsync(f => f.Is(1, 0x01DC), ct);
            Assert.Equal(9, firstCall.Body.Length);
            Assert.Equal(1, firstCall.Body[0]);
            Assert.Equal(10000u, BinaryPrimitives.ReadUInt32LittleEndian(firstCall.Body[1..5]));
            Assert.Equal(40000u, BinaryPrimitives.ReadUInt32LittleEndian(firstCall.Body[5..9]));

            // Meet Melvin (0x0021: echoed 0x0021 + u16 2555 + selector 0 + decrement 0) -> trigger becomes 0
            var triggerReq = new byte[6];
            BinaryPrimitives.WriteUInt16LittleEndian(triggerReq.AsSpan(0, 2), 0x0021);
            BinaryPrimitives.WriteUInt16LittleEndian(triggerReq.AsSpan(2, 2), 2555);
            await client.SendAsync(0x0021, triggerReq, ct);
            var triggerReply = await client.ReadUntilAsync(f => f.Is(1, 0x0021), ct);
            Assert.Equal(1, triggerReply.Body[0]);
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(triggerReply.Body[3..7]));

            // Second video call while 2555 is still carried (trigger=0) -> still allowed (40000 -> 30000)
            await client.SendAsync(0x01DC, [], ct);
            var secondCall = await client.ReadUntilAsync(f => f.Is(1, 0x01DC), ct);
            Assert.Equal(9, secondCall.Body.Length);
            Assert.Equal(1, secondCall.Body[0]);
            Assert.Equal(10000u, BinaryPrimitives.ReadUInt32LittleEndian(secondCall.Body[1..5]));
            Assert.Equal(30000u, BinaryPrimitives.ReadUInt32LittleEndian(secondCall.Body[5..9]));

            // Complete quest 2555 (0x0022: echoed 0x0022 + u16 2555 + u16 FFFF + u16 1 + u16 FFFF)
            var finishReq = new byte[10];
            BinaryPrimitives.WriteUInt16LittleEndian(finishReq.AsSpan(0, 2), 0x0022);
            BinaryPrimitives.WriteUInt16LittleEndian(finishReq.AsSpan(2, 2), 2555);
            BinaryPrimitives.WriteUInt16LittleEndian(finishReq.AsSpan(4, 2), ushort.MaxValue);
            BinaryPrimitives.WriteUInt16LittleEndian(finishReq.AsSpan(6, 2), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(finishReq.AsSpan(8, 2), ushort.MaxValue);
            await client.SendAsync(0x0022, finishReq, ct);
            var finishReply = await client.ReadUntilAsync(f => f.Is(1, 0x0022), ct);
            Assert.Equal(1, finishReply.Body[0]);

            // Video call after 2555 is finished -> refused (00 04), gold unchanged
            await client.SendAsync(0x01DC, [], ct);
            var refused = await client.ReadUntilAsync(f => f.Is(1, 0x01DC), ct);
            Assert.Equal(new byte[] { 0, 0x04 }, refused.Body.ToArray());

            // Follow-up quest 2556 (from NPC 2000) can now be accepted
            BinaryPrimitives.WriteUInt16LittleEndian(acceptReq.AsSpan(2, 2), 2556);
            await client.SendAsync(0x001F, acceptReq, ct);
            var nextReply = await client.ReadUntilAsync(f => f.Is(1, 0x001F), ct);
            Assert.Equal(1, nextReply.Body[0]);
        }

        // Reconnect and verify two video-call charges (-20000) + quest 2555 reward (+6480) persisted
        var (mId, ticket) = await server.IssueTicketAsync("video-call-user", ct);
        using var reconnect = await server.ConnectAsync("video-call-reconnect", ct);
        await reconnect.LoginAsync(mId, ticket, ct);
        await reconnect.SelectCharacterAsync(ct);
        var main = Assert.Single(reconnect.Frames, f => f.Is(0, 0x000D) && f.Body[0] == 0);
        Assert.Equal(36480, BinaryPrimitives.ReadInt32LittleEndian(main.Body[11..]));
    }
}
