using Dfo.Server.Testing;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Schema;
using Dfo.Server.Persistence.Characters;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Tests.Characters;

public sealed class CharacterExperienceStoragePolicyTests
{
    [Fact]
    public async Task LegacyRowsNormalizeAndAnySqlWriteIsConstrainedToDerivedLevelsAndCappedExperience()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dfo-experience-policy-{Guid.NewGuid():N}.db");
        try
        {
            var scope = TestRequired.TransactionScope();
            var database = new SqliteDatabase(path, scope);
            using var link = new SqliteConnection(database.ConnectionString);
            await link.OpenAsync();
            void Sql(string text)
            {
                using var command = link.CreateCommand();
                command.CommandText = text;
                command.ExecuteNonQuery();
            }
            Sql("INSERT INTO accounts(account_id,m_id) VALUES(1,'cap'); INSERT INTO characters(character_id,account_id,name,level,exp,slot_index) VALUES(1,1,'cap',86,3347,0),(2,1,'low',50,-1,1)");
            var policy = new CharacterExperienceStoragePolicy(database);
            var scale = new CharacterExperienceScale([100,250,450,700]);
            await policy.InstallAsync(scale, default);
            var table = new SqliteCharacterTable(database);
            var capped = await table.FindProgressAsync(new(1), default);
            Assert.Equal(5, capped!.Level);
            Assert.Equal(700, capped.Experience);
            var low = await table.FindProgressAsync(new(2), default);
            Assert.Equal(1, low!.Level);
            Assert.Equal(0, low.Experience);
            Assert.Throws<SqliteException>(() => Sql("UPDATE characters SET exp=701 WHERE character_id=1"));
            Assert.Throws<SqliteException>(() => Sql("UPDATE characters SET exp=-1 WHERE character_id=1"));
            Assert.Throws<SqliteException>(() => Sql("INSERT INTO characters(account_id,name,level,exp,slot_index) VALUES(1,'bad',5,701,2)"));
            Assert.Throws<SqliteException>(() => Sql("UPDATE characters SET exp=0.5 WHERE character_id=1"));
            Sql("UPDATE characters SET level=86,exp=120 WHERE character_id=1");
            Sql("UPDATE characters SET level=86 WHERE character_id=1");
            var changed = await table.FindProgressAsync(new(1), default);
            Assert.Equal(2, changed!.Level);
            Assert.Equal(120, changed.Experience);
            Assert.Equal(2, (await table.ReadByAccountAsync(new(1), default))[0].Level);
            Assert.Equal(2, (await table.FindStandingAsync(new(1), default))!.Level);
            Assert.Equal(86, (await table.FindStandingAsync(new(1), default))!.CareerChange.HighestLevel);
            Sql("UPDATE characters SET exp=460 WHERE character_id=2; UPDATE characters SET exp=0 WHERE character_id=2;");
            Assert.Equal(50, (await table.FindStandingAsync(new(2), default))!.CareerChange.HighestLevel);
            Sql("INSERT INTO characters(character_id,account_id,name,exp,slot_index) VALUES(3,1,'fresh',460,3); "
                + "UPDATE characters SET exp=0 WHERE character_id=3;");
            Assert.Equal(4, (await table.FindStandingAsync(new(3), default))!.CareerChange.HighestLevel);
            await policy.InstallAsync(scale, default);
            Assert.Equal(changed, await table.FindProgressAsync(new(1), default));
            var points = await table.FindSkillPointVersionAsync(new(1), default);
            await TestGameplay.RunAsync(async () =>
            {
                await using var tx = scope.Begin();
                Assert.Equal(1, await table.SetExperienceAsync(new(1), changed, 249, default));
                Assert.Equal(0, await table.SetExperienceAsync(new(1), changed, 200, default));
                await tx.CommitAsync(default);
            });
            Assert.Equal(points, await table.FindSkillPointVersionAsync(new(1), default));
            Sql("UPDATE characters SET exp=250 WHERE character_id=1");
            Assert.Equal(points! with { Level = 3 }, await table.FindSkillPointVersionAsync(new(1), default));
            Sql("UPDATE characters SET bonus_tp=1,bonus_sp=7,grow_type=2,job=1,active_skill_build=1 WHERE character_id=1");
            Assert.Equal(points with { Level = 3, BonusTp = 1, BonusSp = 7, GrowType = 2, Job = 1, ActiveBuild = 1 },
                await table.FindSkillPointVersionAsync(new(1), default));
        }
        finally
        {
            SqliteConnection.ClearPool(new SqliteConnection($"Data Source={path}"));
            File.Delete(path);
        }
    }
}
