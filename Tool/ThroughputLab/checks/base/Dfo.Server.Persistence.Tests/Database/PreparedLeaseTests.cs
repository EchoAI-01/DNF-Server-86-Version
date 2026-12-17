using Dfo.Server.Persistence.Database;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Tests.Database;

public sealed class PreparedLeaseTests : IDisposable
{
    private readonly string db = Path.Combine(Path.GetTempPath(), $"dfo-lease-{Guid.NewGuid():N}.db");

    private StatementBank Open() => new(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());

    [Fact]
    public void Statement_reuse_is_scoped_to_an_idle_connection_and_never_aliases_a_reader()
    {
        using var bank = Open();
        var link = bank.Take(false);
        link.Connection.Open();
        SqliteCommand previous;
        using (var tx = link.Connection.BeginTransaction(deferred: true))
        {
            using var a = link.Get("SELECT @p;", tx);
            previous = a.Value;
            previous.Parameters.AddWithValue("@p", 53);
            using var reader = previous.ExecuteReader();
            Assert.True(reader.Read());
            using var b = link.Get("SELECT @p;", tx);
            Assert.NotSame(previous, b.Value);
            Assert.Same(tx, b.Value.Transaction);
            b.Value.Parameters.AddWithValue("@p", 72);
            Assert.Equal(72L, b.Value.ExecuteScalar());
            Assert.Equal(53, reader.GetInt32(0));
            reader.Close();
            tx.Commit();
        }
        Assert.Empty(previous.Parameters.Cast<SqliteParameter>());
        Assert.Null(previous.Transaction);
        bank.Return(link, false, true);
        var next = bank.Take(false);
        Assert.Same(link, next);
        using (var tx = next.Connection.BeginTransaction(deferred: true))
        {
            using var c = next.Get("SELECT @p;", tx);
            Assert.Empty(c.Value.Parameters.Cast<SqliteParameter>());
            Assert.Same(tx, c.Value.Transaction);
            c.Value.Parameters.AddWithValue("@p", DBNull.Value);
            Assert.Same(DBNull.Value, c.Value.ExecuteScalar());
            tx.Commit();
        }
        bank.Return(next, false, true);
    }

    [Fact]
    public void Rollback_discards_the_writer_and_preserves_an_existing_read_snapshot()
    {
        using var bank = Open();
        var first = bank.Take(false);
        first.Connection.Open();
        using (var init = first.Connection.CreateCommand())
        {
            init.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE sample(id INT PRIMARY KEY); INSERT INTO sample VALUES (1);";
            init.ExecuteNonQuery();
        }
        bank.Return(first, false, true);
        var reader = bank.Take(true);
        Assert.NotSame(first, reader);
        reader.Connection.Open();
        using (var view = reader.Connection.BeginTransaction(deferred: true))
        {
            using (var select = reader.Get("SELECT id FROM sample;", view))
                Assert.Equal(1L, select.Value.ExecuteScalar());
            var writer = bank.Take(false);
            Assert.Same(first, writer);
            using (var tx = writer.Connection.BeginTransaction())
            {
                using var update = writer.Get("UPDATE sample SET id = 2;", tx);
                Assert.Equal(1, update.Value.ExecuteNonQuery());
                tx.Commit();
            }
            bank.Return(writer, false, true);
            using (var select = reader.Get("SELECT id FROM sample;", view))
                Assert.Equal(1L, select.Value.ExecuteScalar());
            view.Commit();
        }
        bank.Return(reader, true, true);
        var bad = bank.Take(false);
        using (var tx = bad.Connection.BeginTransaction())
        {
            using var update = bad.Get("UPDATE sample SET id = 3;", tx);
            Assert.Equal(1, update.Value.ExecuteNonQuery());
            tx.Rollback();
        }
        bank.Return(bad, false, false);
        Assert.Equal(System.Data.ConnectionState.Closed, bad.Connection.State);
        var replacement = bank.Take(false);
        Assert.NotSame(bad, replacement);
        bank.Return(replacement, false, false);
        var good = bank.Take(true);
        Assert.Same(reader, good);
        using (var view = good.Connection.BeginTransaction(deferred: true))
        {
            using var select = good.Get("SELECT id FROM sample;", view);
            Assert.Equal(2L, select.Value.ExecuteScalar());
            using var write = good.Get("UPDATE sample SET id=99;", view);
            Assert.Throws<SqliteException>(() => write.Value.ExecuteNonQuery());
            view.Rollback();
        }
        bank.Return(good, true, false);
    }

    [Fact]
    public void Late_returns_do_not_reopen_a_disposed_pool()
    {
        var bank = Open();
        var writer = bank.Take(false);
        writer.Connection.Open();
        bank.Dispose();
        bank.Return(writer, false, true);
        Assert.Equal(System.Data.ConnectionState.Closed, writer.Connection.State);
        Assert.Throws<ObjectDisposedException>(() => bank.Take(false));
    }

    public void Dispose()
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(db + suffix);
    }
}
