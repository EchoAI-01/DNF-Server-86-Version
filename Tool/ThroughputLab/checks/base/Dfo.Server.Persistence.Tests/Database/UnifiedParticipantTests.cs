using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Persistence.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Persistence.Tests.Database;

public sealed class UnifiedParticipantTests
{
    private sealed class Context : IDomainTransactionAccessor
    {
        public IDomainTransaction? Current { get; set; }
    }
    private sealed class NoEvents : IInventoryContentsEventDomainService
    {
        public ValueTask RecordAsync(ContainerId container, IReadOnlyCollection<int> changedItemIds, CancellationToken ct)
            => throw new InvalidOperationException("Unexpected inventory change.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Opening_a_store_first_never_skips_write_serialization_or_converts_a_read_to_a_write(int index)
    {
        var path=Path.Combine(Path.GetTempPath(),$"writer-{Guid.NewGuid():N}.db");
        var current=new Context();
        var services=new ServiceCollection();
        services.AddSingleton<IDomainTransactionAccessor>(current);
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<IInventoryContentsEventDomainService>(new NoEvents());
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["Database:Path"]=path,["Database:RoomWrites"]="true",["Database:PreparedCommands"]="true"
        }).Build();
        new PersistenceModule().ConfigureServices(services,config);
        try
        {
            await using var provider=services.BuildServiceProvider();
            var db=provider.GetRequiredService<SqliteDatabase>();
            var store=provider.GetRequiredService<SqliteWriteBuffer>();
            var writer=store.Writer!;
            void Enlist(DomainTransaction tx)
            {
                current.Current=tx;
                switch(index)
                {
                    case 0: provider.GetRequiredService<ICharacterDomainStore>().SessionIn(tx);break;
                    case 1: provider.GetRequiredService<IItemDomainStore>().SessionIn(tx);break;
                    case 2: provider.GetRequiredService<ICreatureDomainStore>().SessionIn(tx);break;
                    case 3: provider.GetRequiredService<IQuestDomainStore>().SessionIn(tx);break;
                    case 4: provider.GetRequiredService<IDarkKnightComboDomainStore>().SessionIn(tx);break;
                }
            }
            var write=new DomainTransaction();
            Enlist(write);
            var first=db.Participant()!;
            Assert.NotNull(first.Bank);
            Assert.Same(first,db.Participant());
            await writer.WaitAsync();
            var command=first.CommandAsync(default).AsTask();
            var completedEarly=command.IsCompleted;
            writer.Release();
            using (var cmd=await command.WaitAsync(TimeSpan.FromSeconds(5)))
            {
                Assert.False(completedEarly);
                Assert.Equal(0,writer.CurrentCount);
                cmd.CommandText="SELECT 1";
                Assert.Equal(1L,await cmd.ExecuteScalarAsync());
            }
            await write.RollbackAsync();
            Assert.Equal(1,writer.CurrentCount);
            var read=new DomainTransaction(readOnly:true);
            Enlist(read);
            using (var cmd=await db.Participant()!.CommandAsync(default))
            {
                Assert.Equal(1,writer.CurrentCount);
                Assert.Equal(SqliteOpenMode.ReadOnly,new SqliteConnectionStringBuilder(cmd.Connection!.ConnectionString).Mode);
            }
            await read.RollbackAsync();
            Assert.Equal(1,writer.CurrentCount);
        }
        finally
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path}.ToString());
            SqliteConnection.ClearPool(db);
            foreach(var suffix in new[]{"","-wal","-shm"})File.Delete(path+suffix);
        }
    }
}
