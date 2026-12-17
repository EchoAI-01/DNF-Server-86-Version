using Dfo.Server.Persistence.Database;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Tests.Database;

public sealed class PreparedLeaseReadTests : IDisposable
{
    private const string Due = "SELECT (SELECT COUNT(*) FROM domain_event_deliveries WHERE subscriber_id=@s) + (SELECT value FROM lab_count)";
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
    public async Task Standalone_dispatch_query_observes_new_commits_without_borrowing_the_current_use_case()
    {
        using var db = new SqliteDatabase(path, TestRequired.TransactionScope());
        db.UsePreparedCommands();
        Write("CREATE TABLE lab_count(value INT); INSERT INTO lab_count VALUES(4)");
        SqliteCommand? prior = null;
        ValueTask<long> ReadAsync(string subscriber, CancellationToken ct = default) =>
            db.ReadAsync<long>(async (command, token) =>
            {
                Assert.Null(command.Transaction);
                Assert.Equal(0, command.Parameters.Count);
                prior = command;
                if (command.CommandText != Due) command.CommandText = Due;
                command.Parameters.AddWithValue("@s", subscriber);
                return (long)(await command.ExecuteScalarAsync(token))!;
            }, ct, Due);
        Assert.Equal(4, await ReadAsync("a"));
        var old = prior;
        Write("UPDATE lab_count SET value=9");
        Assert.Equal(9, await ReadAsync("b"));
        if (Environment.GetEnvironmentVariable("LAB_DUE") == "1") Assert.Same(old, prior);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadAsync("c", cancelled.Token).AsTask());
        Assert.Equal(9, await ReadAsync("d"));
        if (Environment.GetEnvironmentVariable("LAB_DUE") == "1") Assert.NotSame(old, prior);
    }

    [Fact]
    public async Task Busy_reader_is_exclusive_and_a_failed_reader_never_returns_as_clean()
    {
        using var db = new SqliteDatabase(path, TestRequired.TransactionScope());
        db.UsePreparedCommands();
        Write("CREATE TABLE lab_count(value INT); INSERT INTO lab_count VALUES(1)");
        var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource<SqliteConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = db.ReadAsync<bool>(async (command, ct) =>
        {
            if (command.CommandText != Due) command.CommandText = Due;
            command.Parameters.AddWithValue("@s", "a");
            await using var reader = await command.ExecuteReaderAsync(ct);
            Assert.True(await reader.ReadAsync(ct));
            ready.SetResult(command.Connection!);
            await wait.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return true;
        }, default, Due).AsTask();
        var active = await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var second = await db.ReadAsync((command, ct) => ValueTask.FromResult(command.Connection!), default, Due);
            Assert.NotSame(active, second);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                db.ReadAsync<bool>((command, ct) => throw new InvalidDataException("reader failed"), default, Due).AsTask());
            if (Environment.GetEnvironmentVariable("LAB_DUE") == "1")
                Assert.Equal(System.Data.ConnectionState.Closed, second.State);
        }
        finally { wait.SetResult(); }
        Assert.True(await slow);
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
