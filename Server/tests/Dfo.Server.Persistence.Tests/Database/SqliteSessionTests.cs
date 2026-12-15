using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Persistence.Database;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Tests.Database;

/// <summary>The shared writer session: savepoint per use case, batched commits, fail-stop.</summary>
public sealed class SqliteSessionTests : IAsyncLifetime
{
    private static readonly SqliteSessionOptions Batching = SqliteSessionOptions.Default with
    {
        // Long enough that nothing commits on its own while a test looks at the file.
        IdleCommit = TimeSpan.FromMinutes(5),
        MaxBatch = TimeSpan.FromMinutes(5),
        CheckpointIdle = TimeSpan.FromMinutes(5),
    };

    private readonly string path = Path.Combine(Path.GetTempPath(), "session-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly Accessor accessor = new();
    private SqliteDatabase database = null!;

    public Task InitializeAsync()
    {
        database = new SqliteDatabase(path, accessor, Batching);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await database.DisposeAsync();
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
            if (File.Exists(file)) File.Delete(file);
    }

    private async Task UseCaseAsync(Func<CancellationToken, ValueTask> body, bool commit = true)
    {
        var transaction = new DomainTransaction();
        accessor.Current = transaction;
        try
        {
            await body(default);
            if (commit) await transaction.CommitAsync(default);
        }
        finally
        {
            // Like the use case boundary: whatever did not commit is rolled back, which frees the gate.
            await transaction.RollbackAsync();
            accessor.Current = null;
        }
    }

    private ValueTask<int> WriteAsync(string sql) => database.ExecuteAsync(sql, _ => { }, default);

    private ValueTask<long> CountAsync() => database.ReadAsync(async (command, ct) =>
    {
        command.CommandText = "SELECT count(*) FROM session_probe";
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }, default);

    /// <summary>What a connection of its own sees: only batches that committed.</summary>
    private long CountInFile()
    {
        using var outside = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        outside.Open();
        using var command = outside.CreateCommand();
        command.CommandText = "SELECT count(*) FROM session_probe";
        return (long)command.ExecuteScalar()!;
    }

    private async Task CreateProbeAsync()
    {
        await database.Session!.ExclusiveAsync((connection, _) =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE session_probe(id INTEGER PRIMARY KEY)";
            command.ExecuteNonQuery();
            return ValueTask.CompletedTask;
        }, default);
    }

    [Fact]
    public async Task A_committed_use_case_is_visible_to_the_next_one_at_once_and_reaches_the_file_with_its_batch()
    {
        await CreateProbeAsync();
        await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(1)"));
        await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(2)"));

        Assert.Equal(2, await CountAsync());
        Assert.Equal(0, CountInFile());
        Assert.True(database.Session!.HasPendingCommit);

        await database.Session.FlushAsync(default);

        Assert.Equal(2, CountInFile());
        Assert.Equal(1, database.Session.Commits);
        Assert.Equal(2, database.Session.Released);
    }

    [Fact]
    public async Task A_rolled_back_use_case_leaves_the_batch_around_it_intact()
    {
        await CreateProbeAsync();
        await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(1)"));
        await UseCaseAsync(async _ =>
        {
            await WriteAsync("INSERT INTO session_probe VALUES(2)");
            await WriteAsync("INSERT INTO session_probe VALUES(3)");
        }, commit: false);
        await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(4)"));
        await database.Session!.FlushAsync(default);

        Assert.Equal(2, CountInFile());
        Assert.Equal(1, database.Session.Undone);
    }

    [Fact]
    public async Task A_failed_statement_rolls_back_only_its_own_use_case()
    {
        await CreateProbeAsync();
        await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(1)"));
        await Assert.ThrowsAsync<SqliteException>(() => UseCaseAsync(async _ =>
        {
            await WriteAsync("INSERT INTO session_probe VALUES(2)");
            await WriteAsync("INSERT INTO session_probe VALUES(1)");
        }));
        await database.Session!.FlushAsync(default);

        Assert.Equal(1, CountInFile());
    }

    [Fact]
    public async Task A_batch_of_only_rolled_back_use_cases_does_not_keep_the_write_lock()
    {
        await CreateProbeAsync();
        await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(1)"), commit: false);

        using var outside = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false, DefaultTimeout = 1 }.ToString());
        outside.Open();
        using var command = outside.CreateCommand();
        command.CommandText = "INSERT INTO session_probe VALUES(9)";
        Assert.Equal(1, command.ExecuteNonQuery());
        Assert.False(database.Session!.HasPendingCommit);
    }

    [Fact]
    public async Task A_refused_commit_takes_its_savepoint_back_before_the_next_use_case_runs()
    {
        await CreateProbeAsync();
        var reports = new List<string>();
        var previous = SqliteSession.OnLost;
        SqliteSession.OnLost = (message, _) => reports.Add(message);
        try
        {
            var refused = new SqliteDatabaseParticipant(database.ConnectionString);
            refused.Facet(new object(), _ => new Staged());
            await using (var insert = await refused.CommandAsync(default))
            {
                insert.CommandText = "INSERT INTO session_probe VALUES(2)";
                await insert.ExecuteNonQueryAsync();
            }
            // Committed without a prepare: refused. The gate goes back, so nothing of it may stay open
            // for whoever takes the gate next, and the rollback that follows has nothing left to undo.
            await Assert.ThrowsAsync<InvalidOperationException>(() => refused.CommitAsync(default).AsTask());
            await refused.RollbackAsync(default);

            await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(3)"));
            await database.Session!.FlushAsync(default);
        }
        finally { SqliteSession.OnLost = previous; }

        Assert.Empty(reports);
        Assert.Equal(1, CountInFile());
    }

    [Fact]
    public async Task A_read_only_use_case_reads_one_snapshot_and_cannot_write()
    {
        await CreateProbeAsync();
        var reader = new SqliteDatabaseParticipant(database.ConnectionString, readOnly: true);
        async Task<long> CountAsync()
        {
            await using var count = await reader.CommandAsync(default);
            count.CommandText = "SELECT count(*) FROM session_probe";
            return (long)(await count.ExecuteScalarAsync())!;
        }

        SqliteException? refusal;
        long before, after;
        try
        {
            before = await CountAsync();
            using (var outside = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                outside.Open();
                using var insert = outside.CreateCommand();
                insert.CommandText = "INSERT INTO session_probe VALUES(7)";
                insert.ExecuteNonQuery();
            }
            after = await CountAsync();
            await using var write = await reader.CommandAsync(default);
            write.CommandText = "INSERT INTO session_probe VALUES(8) RETURNING id";
            refusal = await Record.ExceptionAsync(() => write.ExecuteScalarAsync()) as SqliteException;
        }
        finally { await reader.RollbackAsync(default); }

        Assert.Equal(0, before);
        Assert.Equal(0, after);
        Assert.Equal(8, refusal?.SqliteErrorCode);
        // The next use case writes as usual.
        await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(9)"));
        await database.Session!.FlushAsync(default);
        Assert.Equal(2, CountInFile());
    }

    /// <summary>A facet that always has something staged, so a commit without a prepare is refused.</summary>
    private sealed class Staged : ISqliteStoreFacet
    {
        public bool HasStagedWork => true;
        public ValueTask FlushAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public void Discard() { }
    }

    [Fact]
    public async Task An_unresolved_deferred_foreign_key_fails_its_own_use_case_and_spares_the_batch()
    {
        await database.Session!.ExclusiveAsync((connection, _) =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE session_probe(id INTEGER PRIMARY KEY);
                CREATE TABLE session_child(id INTEGER PRIMARY KEY,
                    parent INTEGER REFERENCES session_probe(id) DEFERRABLE INITIALLY DEFERRED);
                """;
            command.ExecuteNonQuery();
            return ValueTask.CompletedTask;
        }, default);
        await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(1)"));

        var error = await Assert.ThrowsAsync<SqliteException>(() =>
            UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_child VALUES(1, 7)")));
        Assert.Equal(787, error.SqliteExtendedErrorCode);

        await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_child VALUES(2, 1)"));
        await database.Session.FlushAsync(default);

        Assert.Equal(1, CountInFile());
        Assert.Equal(1, database.Session.Commits);
    }

    [Fact]
    public async Task Under_constant_writing_the_wal_starts_over_once_it_outgrows_its_limit()
    {
        await database.DisposeAsync();
        database = new SqliteDatabase(path, accessor, Batching with
        {
            MaxBatch = TimeSpan.FromMilliseconds(10),
            CheckpointWalBytes = 256 << 10,
            CheckpointInterval = TimeSpan.Zero,
        });
        await database.Session!.ExclusiveAsync((connection, _) =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE session_blob(id INTEGER PRIMARY KEY, body BLOB)";
            command.ExecuteNonQuery();
            return ValueTask.CompletedTask;
        }, default);

        // 400 rows of 64 KiB: without starting over, the WAL would end past 25 MiB.
        var body = new byte[64 << 10];
        long largest = 0;
        for (var i = 0; i < 400; i++)
        {
            var id = i;
            await UseCaseAsync(async _ => await database.ExecuteAsync("INSERT INTO session_blob VALUES(@id, @body)",
                p => { p.AddWithValue("@id", id); p.AddWithValue("@body", body); }, default));
            if (File.Exists(path + "-wal")) largest = Math.Max(largest, new FileInfo(path + "-wal").Length);
            if (i % 20 == 0) await Task.Delay(5);
        }

        Assert.True(largest < 12 << 20, $"the WAL reached {largest} bytes");
        Assert.True(database.Session.Rewinds > 0);
    }

    [Fact]
    public async Task Disposing_the_database_commits_what_is_pending()
    {
        await CreateProbeAsync();
        await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(1)"));
        Assert.Equal(0, CountInFile());

        await database.DisposeAsync();
        database = new SqliteDatabase(path, accessor, Batching);

        Assert.Equal(1, CountInFile());
    }

    [Fact]
    public async Task The_batch_commits_on_its_own_once_the_session_is_idle()
    {
        await database.DisposeAsync();
        database = new SqliteDatabase(path, accessor, Batching with { IdleCommit = TimeSpan.FromMilliseconds(5) });
        await CreateProbeAsync();
        await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(1)"));

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (database.Session!.HasPendingCommit && DateTime.UtcNow < deadline) await Task.Delay(5);

        Assert.Equal(1, CountInFile());
    }

    [Fact]
    public async Task A_statement_is_prepared_once_however_often_it_runs()
    {
        await CreateProbeAsync();
        await UseCaseAsync(async _ =>
        {
            for (var id = 1; id <= 50; id++)
                await database.ExecuteAsync("INSERT INTO session_probe VALUES(@id)", p => p.AddWithValue("@id", id), default);
        });
        var prepared = database.Session!.Prepared;
        await UseCaseAsync(async _ =>
        {
            for (var id = 51; id <= 100; id++)
                await database.ExecuteAsync("INSERT INTO session_probe VALUES(@id)", p => p.AddWithValue("@id", id), default);
        });

        Assert.Equal(prepared, database.Session.Prepared);
        Assert.Equal(100, await CountAsync());
    }

    [Fact]
    public async Task Reads_and_writes_from_one_call_site_keep_their_command_and_parameters_apart()
    {
        await CreateProbeAsync();
        await UseCaseAsync(async ct =>
        {
            foreach (var id in new[] { 7, 8, 9 })
                await database.WriteAsync(async (command, token) =>
                {
                    command.CommandText = "INSERT INTO session_probe VALUES(@id)";
                    command.Parameters.AddWithValue("@id", id);
                    await command.ExecuteNonQueryAsync(token);
                }, ct);
        });

        var ids = await database.ReadAllAsync("SELECT id FROM session_probe ORDER BY id", _ => { }, r => r.GetInt32(0), default);
        Assert.Equal([7, 8, 9], ids);
    }

    [Fact]
    public async Task Losing_the_outer_transaction_stops_the_session_instead_of_carrying_on()
    {
        var reports = new List<string>();
        var previous = SqliteSession.OnLost;
        SqliteSession.OnLost = (message, _) => reports.Add(message);
        try
        {
            await CreateProbeAsync();
            await UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(1)"));
            // Something rolls back the whole batch behind the session's back.
            await Assert.ThrowsAnyAsync<Exception>(() => UseCaseAsync(async _ => await WriteAsync("ROLLBACK")));

            Assert.NotEmpty(reports);
            await Assert.ThrowsAsync<InvalidOperationException>(() => UseCaseAsync(async _ => await WriteAsync("INSERT INTO session_probe VALUES(2)")));
        }
        finally { SqliteSession.OnLost = previous; }
    }

    private sealed class Accessor : IDomainTransactionAccessor { public IDomainTransaction? Current { get; set; } }
}
