using Dfo.Pvf.Schema;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Protocol.Game.PvpBattle;
using Dfo.Server.Protocol.Game.QuestClearCoupon;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed partial class StackableActionOpeningTests
{
    private static readonly byte[] DuelBookBody = Convert.FromHexString("04000000000000480000000000000000000000");

    [PvfTheory]
    [InlineData(1121, 0, null, 1000, 0)]
    [InlineData(1122, 0, 2000, 12000, 1)]
    [InlineData(1123, 1, null, 112000, 4)]
    [InlineData(1123, 19, 5648999, 5649000, 20)]
    public async Task Duel_book_grants_grade_experience_once_without_a_match(
        int item, int grade, int? before, int expected, int nextGrade)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.Sql($"UPDATE character_pvp_record SET grade={grade},grade_experience={before?.ToString() ?? "NULL"},win=3,lose=2,win_streak=1,peak_win_streak=2,rating_grade=2 WHERE character_id=1");
        await host.Seed(4, item, 2);
        var content = host.Services.GetRequiredService<IStackableActionDefinitionSource>();
        var definition = await content.GetAsync(item, default);
        await Send(host, 1, DuelBookBody);
        var archive = host.Services.GetRequiredService<PvfArchiveProvider>().Archive;
        var document = PvfDocument.Open(archive, $"stackable/pvp_point{item - 1120}.stk").AtRoot();
        if (!document.TryRead(PvfField.Int32("[add pvp exp]", optional: true), out var configured))
        {
            // A stock PVF has no grant and must never spend the book.
            AssertAck(host, 4, 72, false);
            Assert.Equal(2, host.Count(item));
            return;
        }
        Assert.Equal(configured, definition?.PvpExperience);
        AssertAck(host, 4, 72, true);
        for (var i = 0; i < 2; i++)
        {
            var record = Assert.Single(host.Sender.Messages.OfType<PvpRecordMessage>()).Record;
            Assert.Equal(expected, record.Experience);
            Assert.Equal(nextGrade, record.Grade);
            Assert.Equal(1, host.Count(item));
            Assert.Equal(1, host.Scalar($"SELECT COUNT(*) FROM character_pvp_record WHERE grade={nextGrade} AND grade_experience={expected} AND win=3 AND lose=2 AND win_streak=1 AND rating_grade=2"));
            Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM pvp_matches"));
            if (i == 0)
            {
                host.Sender.Messages.Clear();
                await Send(host, 1, DuelBookBody);
                Assert.DoesNotContain(host.Sender.Messages, x => x is QuestClearCouponResponse);
            }
        }
    }

    [PvfFact]
    public async Task Duel_book_inventory_failure_rolls_back_the_grade_and_experience()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        await host.Seed(4, 1123, 1);
        host.Sql("CREATE TRIGGER fail_book BEFORE DELETE ON item_slots WHEN OLD.id=1123 BEGIN SELECT RAISE(ABORT,'cost'); END;");
        await Send(host, 1, DuelBookBody);
        AssertAck(host, 4, 72, false);
        Assert.Equal(1, host.Count(1123));
        Assert.Equal(1, host.Scalar("SELECT COUNT(*) FROM character_pvp_record WHERE grade=0 AND grade_experience IS NULL"));
        Assert.DoesNotContain(host.Sender.Messages, x => x is PvpRecordMessage);
    }

    [PvfTheory]
    [InlineData(10006267, 0, 0)]
    [InlineData(1121, 20, 0)]
    [InlineData(1122, 0, 1)]
    [InlineData(10093363, 0, 0)]
    public async Task Duel_book_rejects_mileage_wrong_sources_top_grade_and_packet_amount(int item, int grade, byte operand)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.Sql($"UPDATE character_pvp_record SET grade={grade} WHERE character_id=1");
        await host.Seed(4, item, 1);
        var body = DuelBookBody.ToArray();
        body[11] = operand;
        await Send(host, 1, body);
        AssertAck(host, 4, 72, false);
        Assert.Equal(1, host.Count(item));
        Assert.Equal(1, host.Scalar($"SELECT COUNT(*) FROM character_pvp_record WHERE grade={grade} AND grade_experience IS NULL"));
    }
}
