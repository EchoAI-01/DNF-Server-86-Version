using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Networking.Tests.Characterization;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Networking.Tests.Integration;

[Collection(CharacterizationCollection.Name)]
public sealed class SkillCommandCustomizationWireTests
{
    [PvfFact]
    public async Task Customization_and_active_page_reset_are_projected_on_the_next_login()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);
        const string login = "skill-commands";
        using var player = await server.EnterWorldAsync("before-relogin", login, "SkillCommands", ct,
            () => server.ExecuteSqlAsync("""
                INSERT INTO character_skill_builds(character_id,build_id,unlocked)
                    SELECT character_id,0,1 FROM characters WHERE name='SkillCommands'
                    ON CONFLICT(character_id,build_id) DO UPDATE SET unlocked=1;
                INSERT INTO character_skill_builds(character_id,build_id,unlocked)
                    SELECT character_id,1,1 FROM characters WHERE name='SkillCommands'
                    ON CONFLICT(character_id,build_id) DO UPDATE SET unlocked=1;
                INSERT INTO character_skills(character_id,mode,page_index,slot,skill_id,level)
                    SELECT character_id,'pve',0,40,1,1 FROM characters WHERE name='SkillCommands'
                    ON CONFLICT(character_id,mode,page_index,skill_id) DO NOTHING;
                INSERT INTO character_skills(character_id,mode,page_index,slot,skill_id,level)
                    SELECT character_id,'pve',1,41,1,1 FROM characters WHERE name='SkillCommands'
                    ON CONFLICT(character_id,mode,page_index,skill_id) DO NOTHING;
                """, ct));

        var initial = player.Frames.Last(frame => frame.Is(0, 0x0013)).ReadSkillPages();
        var skillState = server.Services.GetRequiredService<ICharacterSkillStateDomainService>();
        var builds = await skillState.BuildsAsync(new(player.WireUserId), ct);
        Assert.True(builds.IsUnlocked(builds.Active), "The wire fixture must have its active build unlocked.");
        Assert.True(initial[0].ContainsKey(1), "The wire fixture must know the skill on the first page.");
        Assert.Equal(new byte[] { 1 }, await SendAsync(player, 0x014b, [1, 1, 0, 2, 0, 8], ct));
        Assert.Equal(new byte[] { 0, 0xfd }, await SendAsync(player, 0x014b, [1, 0xff, 0xff, 1, 8], ct));
        Assert.Equal(new byte[] { 1, 1 }, await SendAsync(player, 0x0104, [0, 0x3e, 0x74, 0x5e, 0x7a], ct));
        Assert.Equal(new byte[] { 1 }, await SendAsync(player, 0x014b, [1, 1, 0, 2, 1, 4], ct));
        Assert.Equal(new byte[] { 1 }, await SendAsync(player, 0x014c, [], ct));

        Assert.Equal(new byte[] { 1 }, await SendAsync(player, 0x0003, [], ct));
        player.Dispose();

        var (mid, ticket) = await server.IssueTicketAsync(login, ct);
        using var relogged = await server.ConnectAsync("after-relogin", ct);
        await relogged.LoginAsync(mid, ticket, ct);
        Assert.Equal(new byte[] { 0, 0xfd }, await SendAsync(relogged, 0x014b, [1, 1, 0, 1, 4], ct));
        Assert.Equal(new byte[] { 0, 0xfd }, await SendAsync(relogged, 0x014c, [], ct));
        await relogged.SelectCharacterAsync(ct);
        var after = relogged.Frames.Last(frame => frame.Is(0, 0x0013)).ReadSkillPages();

        Assert.Equal(new byte[] { 0, 8 }, after[0][1].Keys);
        Assert.Empty(after[1][1].Keys);
        Assert.Equal(initial[0][1].Slot, after[0][1].Slot);
        Assert.Equal(initial[1][1].Slot, after[1][1].Slot);
        Assert.Equal(initial[0][1].Level, after[0][1].Level);
        Assert.Equal(initial[1][1].Level, after[1][1].Level);
    }

    private static async Task<byte[]> SendAsync(WireClient client, ushort type, byte[] body, CancellationToken ct)
    {
        await client.SendAsync(type, body, ct);
        return (await client.ReadUntilAsync(frame => frame.Is(1, type), ct)).Body.ToArray();
    }
}
