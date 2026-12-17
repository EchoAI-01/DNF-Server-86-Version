using Dfo.Server.Persistence.Database;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Tests.Database;

public sealed class OutsideReadLeaseTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"dfo-standalone-{Guid.NewGuid():N}.db");

    private void Write(string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task Stable_query_reuses_a_command_and_sees_concurrent_commit_after_reader_finishes()
    {
        using var db = new SqliteDatabase(path, TestRequired.TransactionScope());
        db.UsePreparedCommands();
        Write("CREATE TABLE lab_count(value INT); INSERT INTO lab_count VALUES(1)");
        const string sql = "SELECT value + @delta FROM lab_count";
        SqliteCommand? prior = null;
        ValueTask<long> Query(int d) => db.ReadAsync<long>(async (cmd, ct) =>
        {
            Assert.Equal(0,cmd.Parameters.Count);
            Assert.Null(cmd.Transaction);
            if (cmd.CommandText != sql) cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@delta", d);
            if (prior is not null) Assert.Same(prior, cmd);
            prior = cmd;
            return (long)(await cmd.ExecuteScalarAsync(ct))!;
        },default,sql);
        Assert.Equal(3,await Query(2));
        Write("UPDATE lab_count SET value=40");
        Assert.Equal(43,await Query(3));
        var handle = prior!.Connection!;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await db.ReadAsync<int>((_,_) => ValueTask.FromResult(0), new CancellationToken(true), sql));
        Assert.Equal(System.Data.ConnectionState.Closed, handle.State);
    }

    [Fact]
    public async Task Standalone_cannot_mutate_data_even_when_given_writable_delegate()
    {
        using var db = new SqliteDatabase(path, TestRequired.TransactionScope());
        db.UsePreparedCommands();
        Write("CREATE TABLE lab_count(value INT); INSERT INTO lab_count VALUES(4)");
        var error = await Assert.ThrowsAsync<SqliteException>(() => db.ReadAsync<int>(async (cmd, ct) =>
        {
            cmd.CommandText = "UPDATE lab_count SET value=99";
            return await cmd.ExecuteNonQueryAsync(ct);
        }, default, "SELECT 1").AsTask());
        Assert.Equal(8, error.SqliteErrorCode);
        Assert.Equal(4, await db.ReadAsync<long>(async (cmd,ct) =>
        {
            cmd.CommandText = "SELECT value FROM lab_count";
            return (long)(await cmd.ExecuteScalarAsync(ct))!;
        }, default));
    }

    [Fact]
    public async Task Delegate_with_ad_hoc_sql_borrows_only_handle_and_nested_reads_get_different_handles()
    {
        using var db = new SqliteDatabase(path, TestRequired.TransactionScope());
        db.UsePreparedCommands();
        SqliteCommand? old = null;
        SqliteConnection? handle = null;
        for (var i=0; i<2; i++)
            Assert.Equal(2, await db.ReadAsync<long>(async (cmd,ct) =>
            {
                Assert.Equal(string.Empty,cmd.CommandText);
                if (handle is not null)
                {
                    Assert.Same(handle,cmd.Connection);
                    Assert.NotSame(old,cmd);
                }
                old = cmd;
                handle = cmd.Connection;
                cmd.CommandText = "SELECT 2";
                await using var r=await cmd.ExecuteReaderAsync(ct);
                Assert.True(await r.ReadAsync(ct));
                Assert.NotSame(handle,await db.ReadAsync((other,_)=>ValueTask.FromResult(other.Connection),ct));
                return r.GetInt64(0);
            },default));
    }

    [Fact]
    public void Read_handle_cache_bound_is_four_inactive_handles_and_disposal_discards_late_returns()
    {
        using var db = new SqliteDatabase(path, TestRequired.TransactionScope());
        using var bank = new StatementBank(db.ConnectionString);
        var many = Enumerable.Range(0,8).Select(_ => bank.Take(true)).ToArray();
        foreach(var take in many) take.Connection.Open();
        foreach(var take in many.Take(7)) bank.Return(take,true,true);
        Assert.Equal(4,many.Take(7).Count(x=>x.Connection.State==System.Data.ConnectionState.Open));
        bank.Dispose();
        bank.Return(many[7],true,true);
        Assert.All(many,x=>Assert.Equal(System.Data.ConnectionState.Closed,x.Connection.State));
        Assert.Throws<ObjectDisposedException>(()=>bank.Take(true));
    }

    public void Dispose()
    {
        foreach (var mode in new[] { SqliteOpenMode.ReadWriteCreate, SqliteOpenMode.ReadOnly })
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode }.ToString());
            SqliteConnection.ClearPool(connection);
        }
        foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(path + suffix);
    }
}
