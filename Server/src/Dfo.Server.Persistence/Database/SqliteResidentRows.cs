using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Database;

/// <summary>
/// One character's row of a table, kept in memory for as long as the ledger lives and overwritten in
/// place whenever it has to be read again.
/// </summary>
/// <remarks>
/// <para>
/// Several statements ask about different columns of the same row, and every change to the row made
/// each of their kept answers stale at once, so one change cost one read per statement and an answer
/// built anew for each. A resident row is read whole, once per change, into the same object; what is
/// built from it is built again only when a column it was built from holds something else.
/// </para>
/// <para>
/// Whether the fields are current is one flag, cleared when the cache hears the row changed, taken
/// back or may have been changed by another connection, and set again only by a read that no change
/// interrupted. The new values themselves always come from reading the row, never from the change:
/// a statement can fail after its triggers ran and still leave the row as it was.
/// </para>
/// <para>
/// The object never leaves the persistence layer: a read hands its caller a value projected from it,
/// so nothing outside can hold the fields while they are overwritten. Everything here runs on the
/// executor while it holds the ledger.
/// </para>
/// </remarks>
internal abstract class SqliteResidentRow
{
    protected SqliteResidentRow(long id)
    {
        this.Id = id;
        this.Load = this.LoadAsync;
    }

    /// <summary>The character the row belongs to.</summary>
    public long Id { get; }

    /// <summary>Whether the table holds the row at all, as last read.</summary>
    public bool Exists { get; private set; }

    /// <summary>Whether the fields still say what the table holds.</summary>
    internal bool Valid { get; set; }

    /// <summary>Reads the row into this object; built once, so reading again allocates no delegate.</summary>
    internal Func<SqliteCommand, CancellationToken, ValueTask<bool>> Load { get; }

    /// <summary>Overwrites the fields with the row <paramref name="reader"/> is on, dropping whatever was
    /// built from a field whose value changed.</summary>
    protected abstract void Fill(SqliteDataReader reader);

    /// <summary>The table no longer holds the row: drops everything built from it.</summary>
    protected abstract void Clear();

    private async ValueTask<bool> LoadAsync(SqliteCommand command, CancellationToken cancellationToken)
    {
        command.Parameters.AddWithValue("@cid", this.Id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            this.Fill(reader);
            this.Exists = true;
        }
        else
        {
            this.Clear();
            this.Exists = false;
        }
        return this.Exists;
    }
}

/// <summary>Which table a kind of resident row mirrors, and how it is read.</summary>
/// <param name="Table">The table; it must name its rows' character in <c>character_id</c>.</param>
/// <param name="Statement">Reads one character's row, bound by <c>@cid</c> and nothing else.</param>
/// <param name="Create">A row for a character, before anything is read into it.</param>
internal sealed record SqliteResidentShape<TRow>(string Table, string Statement, Func<long, TRow> Create)
    where TRow : SqliteResidentRow;

/// <summary>The rows of one table kept resident, by character.</summary>
internal sealed class SqliteResidentTable
{
    /// <summary>Rows kept before the table starts over; a bound, not a target.</summary>
    private const int RowLimit = 100_000;

    private readonly Dictionary<long, SqliteResidentRow> rows = new();

    /// <summary>The character's row, made on first use and not yet read.</summary>
    public TRow Row<TRow>(SqliteResidentShape<TRow> shape, long id)
        where TRow : SqliteResidentRow
    {
        if (this.rows.TryGetValue(id, out var kept)) return (TRow)kept;
        if (this.rows.Count >= RowLimit) this.rows.Clear();
        var row = shape.Create(id);
        this.rows.Add(id, row);
        return row;
    }

    /// <summary>The character's row changed; it is read again before it is used.</summary>
    public void Changed(long id)
    {
        if (this.rows.TryGetValue(id, out var row)) row.Valid = false;
    }

    /// <summary>Any row may have changed.</summary>
    public void ChangedAll()
    {
        foreach (var row in this.rows.Values) row.Valid = false;
    }
}
