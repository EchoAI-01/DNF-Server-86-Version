using Dfo.Server.Application.Transactions;
using Dfo.Server.Persistence.Auction;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Dfo.Server.Persistence.Tests.Auction;

/// <summary>The one-row preset keeps its optimistic revision and survives reopen.</summary>
public sealed class SqliteAuctionRestockConfigurationStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"dfo-auction-settings-{Guid.NewGuid():N}");
    private readonly string path;
    private readonly DomainTransactionScope scope = TestRequired.TransactionScope();

    public SqliteAuctionRestockConfigurationStoreTests()
    {
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, "settings.db");
        _ = new SqliteDatabase(path, scope);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public async Task Save_is_optimistic_and_the_document_round_trips_after_reopen() => await TestGameplay.RunAsync(async () =>
    {
        var at = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
        await TestUseCase.RunAsync(scope, async () =>
        {
            var store = new SqliteAuctionRestockConfigurationStore(new SqliteDatabase(path, scope));
            Assert.Null(await store.ReadAsync(default));
            Assert.True(await store.SaveAsync(0, "{\"enabled\":true}", at, "gm-one", default));
            var stored = Assert.IsType<Dfo.Server.Data.Auction.AuctionRestockStoredDocument>(await store.ReadAsync(default));
            Assert.Equal(1, stored.Revision);
            Assert.Equal("{\"enabled\":true}", stored.Input);
            Assert.Equal(at, stored.UpdatedAt);
            Assert.Equal("gm-one", stored.UpdatedBy);

            Assert.False(await store.SaveAsync(0, "{\"enabled\":false}", at.AddMinutes(1), "gm-two", default));
            Assert.True(await store.SaveAsync(1, "{\"enabled\":false}", at.AddMinutes(2), "gm-two", default));
        });
        var reopened = new SqliteAuctionRestockConfigurationStore(new SqliteDatabase(path, scope));
        var latest = Assert.IsType<Dfo.Server.Data.Auction.AuctionRestockStoredDocument>(await reopened.ReadAsync(default));
        Assert.Equal(2, latest.Revision);
        Assert.Equal("gm-two", latest.UpdatedBy);
        Assert.Equal(at.AddMinutes(2), latest.UpdatedAt);
    });
}
