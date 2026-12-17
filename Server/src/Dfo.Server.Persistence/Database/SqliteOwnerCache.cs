using System.Text;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Database;

/// <summary>Whose rows a table's row belongs to, as the cache tells them apart.</summary>
internal enum SqliteOwnerKind : byte
{
    /// <summary>No owner: any change to the table counts for every reader of it.</summary>
    None = 0,
    Character = 1,
    Account = 2,
    Event = 3,
}

/// <summary>
/// Whose rows a read is about, and anything else its statement is bound with.
/// </summary>
/// <remarks>
/// A read keyed this way promises that every row it takes from a table holding this kind of owner
/// belongs to <see cref="Id"/>, and that <see cref="Id"/>, <see cref="Number"/> and
/// <see cref="Text"/> are all its statement is bound with. Both are what make a change to someone
/// else's rows unable to change its answer, and both are for the caller to keep: the cache cannot
/// see what a statement is bound with.
/// </remarks>
internal readonly record struct SqliteOwner(SqliteOwnerKind Kind, long Id, long Number = 0, string? Text = null)
{
    public static SqliteOwner Character(long id) => new(SqliteOwnerKind.Character, id);

    public static SqliteOwner Account(long id) => new(SqliteOwnerKind.Account, id);

    public static SqliteOwner Event(long id) => new(SqliteOwnerKind.Event, id);

    /// <summary>The same owner, read with one more value bound.</summary>
    public SqliteOwner With(long number) => this with { Number = number };

    /// <summary>The same owner, read with one more value bound.</summary>
    public SqliteOwner With(string text) => this with { Text = text };
}

/// <summary>
/// What the executor has read through the ledger, kept until a row it came from changes.
/// </summary>
/// <remarks>
/// <para>
/// Most of what the executor does is read, and most of its reads ask again what an earlier one
/// already answered: the characters in a town are each read whole whenever someone arrives. A read
/// keyed by its owner is answered here while no row it could have come from has changed since.
/// </para>
/// <para>
/// Knowing what changed is the whole difficulty, and it is not left to the code that writes.
/// Temporary triggers on the ledger's connection report every row any statement changes there --
/// including rows changed by the schema's own triggers -- with the owner columns of the row before
/// and after. The ledger's connection is the only one that writes while the executor runs, so
/// nothing changes that the cache does not hear of. Item rows hold no owner of their own; theirs is
/// the one whose slot holds them.
/// </para>
/// <para>
/// What a statement reads is asked of SQLite when it is prepared, not declared beside it. A table
/// that holds the read's kind of owner invalidates only that owner's reads; any other table
/// invalidates every read of it.
/// </para>
/// <para>
/// A use case that rolls back takes back changes the cache already heard of, and a read in between
/// saw them; the changes it made are reported again as it rolls back, so such a read is not kept.
/// </para>
/// <para>
/// A row that many statements read column by column is better kept whole than answered statement by
/// statement; the cache also tells such rows when they change (see <see cref="SqliteResidentRow"/>).
/// </para>
/// <para>
/// Everything here runs on the executor while it holds the ledger, so nothing is locked.
/// </para>
/// </remarks>
internal sealed class SqliteOwnerCache : IDisposable
{
    /// <summary>Answers kept before the cache starts over; a bound, not a target.</summary>
    private const int EntryLimit = 200_000;

    private readonly string connectionString;
    private readonly Dictionary<string, int> tableIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<OwnerKinds> tableKinds = [];
    /// <summary>Statements by their text.</summary>
    private readonly Dictionary<string, Statement> statements = new(StringComparer.Ordinal);

    /// <summary>
    /// Statements by the string instance that carried them, asked first: the statements read here
    /// are constants, so this avoids hashing a long text on every read. Bounded because a caller may
    /// build its text anew each time.
    /// </summary>
    private readonly Dictionary<string, Statement> instances = new(ReferenceEqualityComparer.Instance);

    private const int InstanceLimit = 4096;
    private readonly Dictionary<EntryKey, Entry> entries = new();
    private readonly Dictionary<(int Table, SqliteOwnerKind Kind, long Id), long> ownerChanges = new();
    private readonly List<(int Table, SqliteOwnerKind Kind, long Id)> pendingChanges = [];
    private long[] tableChanges = [];
    private readonly Dictionary<object, SqliteResidentTable> residents = new(ReferenceEqualityComparer.Instance);
    private SqliteResidentTable?[] residentByTable = [];
    /// <summary>When any row a character, or an account, holds last changed; see <see cref="StampOf"/>.</summary>
    private readonly Dictionary<long, long> characterChanged = new();
    private readonly Dictionary<long, long> accountChanged = new();
    /// <summary>When the cache last forgot everything, which every owner's rows may have changed by.</summary>
    private long forgotten;
    private long clock;
    private SqliteConnection? probe;

    public SqliteOwnerCache(string connectionString) => this.connectionString = connectionString;

    public long Hits { get; private set; }

    public long Misses { get; private set; }

    public long Stale { get; private set; }

    public long Changes { get; private set; }

    /// <summary>Resident rows used without reading them.</summary>
    public long ResidentHits { get; private set; }

    /// <summary>Resident rows read, because they were new or had changed.</summary>
    public long ResidentReads { get; private set; }

    /// <summary>
    /// Has the ledger's connection report every row change to this cache: a function the triggers
    /// call, and the triggers, one set per table in the file.
    /// </summary>
    /// <remarks>
    /// One call per row image, carrying every owner the row names, since each call out of SQLite
    /// costs more than the trigger around it. An update reports the row as it was, and again as it
    /// is only when it moved to another owner.
    /// </remarks>
    public void Attach(SqliteConnection link)
    {
        link.CreateFunction("dfo_owner_changed",
            (long table, long? character, long? account, long? occasion, long scope, long? scoped) =>
            {
                this.Changed((int)table, character, account, occasion, (SqliteOwnerKind)scope, scoped);
                return 0L;
            }, isDeterministic: false);

        var tables = new List<(string Name, List<string> Columns)>();
        using (var list = link.CreateCommand())
        {
            list.CommandText =
                "SELECT m.name, p.name FROM main.sqlite_master m JOIN pragma_table_info(m.name) p "
                + "WHERE m.type='table' AND m.name NOT LIKE 'sqlite_%' ORDER BY m.name, p.cid";
            using var reader = list.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.GetString(0);
                if (tables.Count == 0 || tables[^1].Name != name) tables.Add((name, []));
                tables[^1].Columns.Add(reader.GetString(1));
            }
        }

        var script = new StringBuilder();
        foreach (var (name, columns) in tables)
        {
            var id = this.tableKinds.Count;
            this.tableIds[name] = id;
            var owners = new List<string>();
            var kinds = OwnerKinds.None;
            string? character = null, account = null, occasion = null;
            if (columns.Contains("character_id")) { kinds |= OwnerKinds.Character; character = "character_id"; owners.Add(character); }
            if (columns.Contains("account_id")) { kinds |= OwnerKinds.Account; account = "account_id"; owners.Add(account); }
            if (columns.Contains("event_id")) { kinds |= OwnerKinds.Event; occasion = "event_id"; owners.Add(occasion); }
            var scoped = columns.Contains("owner_scope") && columns.Contains("owner_id");
            if (scoped) { kinds |= OwnerKinds.Character | OwnerKinds.Account; owners.Add("owner_scope"); owners.Add("owner_id"); }
            // An item names no owner; it belongs to whoever's slot holds it.
            var held = name == "items";
            if (held) kinds |= OwnerKinds.Character | OwnerKinds.Account;
            this.tableKinds.Add(kinds);

            string Report(string row) => held
                ? $"SELECT dfo_owner_changed({id}, NULL, NULL, NULL, {ScopeKind("s.owner_scope")}, s.owner_id) "
                  + $"FROM (SELECT 1) LEFT JOIN main.item_slots s ON s.core_uid={row}.item_uid;"
                : $"SELECT dfo_owner_changed({id}, {Column(row, character)}, {Column(row, account)}, {Column(row, occasion)}, "
                  + $"{(scoped ? ScopeKind(row + ".owner_scope") : "0")}, {(scoped ? row + ".owner_id" : "NULL")});";
            var moved = owners.Count == 0 || held
                ? null
                : string.Join(" OR ", owners.Select(column => $"NEW.\"{column}\" IS NOT OLD.\"{column}\""));
            var after = moved is null ? "" : Report("NEW").TrimEnd(';') + $" WHERE {moved};";
            script.Append($"CREATE TEMP TRIGGER \"dfo_owner_{name}_insert\" AFTER INSERT ON main.\"{name}\" BEGIN {Report("NEW")} END;");
            script.Append($"CREATE TEMP TRIGGER \"dfo_owner_{name}_update\" AFTER UPDATE ON main.\"{name}\" BEGIN {Report("OLD")}{after} END;");
            script.Append($"CREATE TEMP TRIGGER \"dfo_owner_{name}_delete\" AFTER DELETE ON main.\"{name}\" BEGIN {Report("OLD")} END;");
        }
        this.tableChanges = new long[this.tableKinds.Count];
        this.residentByTable = new SqliteResidentTable?[this.tableKinds.Count];
        using var create = link.CreateCommand();
        create.CommandText = script.ToString();
        create.ExecuteNonQuery();

        static string Column(string row, string? column) => column is null ? "NULL" : $"{row}.\"{column}\"";

        static string ScopeKind(string scope) =>
            $"CASE {scope} WHEN 'character' THEN {(int)SqliteOwnerKind.Character} WHEN 'account' THEN {(int)SqliteOwnerKind.Account} ELSE 0 END";
    }

    /// <summary>The answer kept for <paramref name="statement"/> read for <paramref name="owner"/>, if
    /// nothing it was read from has changed since.</summary>
    public bool TryGet<TResult>(string statement, SqliteOwner owner, out TResult value)
    {
        if (this.Find(statement) is { } known
            && this.entries.TryGetValue(new EntryKey(known, owner), out var entry))
        {
            // Nothing found is an answer too, kept as null.
            if (this.IsCurrent(known, owner, entry.Clock)
                && (entry.Value is TResult || (entry.Value is null && default(TResult) is null)))
            {
                this.Hits++;
                value = (TResult)entry.Value!;
                return true;
            }
            this.Stale++;
        }
        else
            this.Misses++;
        value = default!;
        return false;
    }

    /// <summary>The clock a read starting now is stamped with.</summary>
    public long Now => this.clock;

    /// <summary>Keeps what <paramref name="statement"/> answered for <paramref name="owner"/>, read
    /// from rows as they were at <paramref name="readAt"/>.</summary>
    public void Keep<TResult>(string statement, SqliteOwner owner, long readAt, TResult value)
    {
        // A change during the read itself leaves its answer describing two moments.
        if (this.clock != readAt) return;
        if (this.Find(statement) is not { } known)
        {
            this.statements.Add(statement, known = new Statement(this.TablesReadBy(statement)));
            this.Remember(statement, known);
        }
        if (this.entries.Count >= EntryLimit) this.Clear();
        this.entries[new EntryKey(known, owner)] = new Entry(readAt, value);
    }

    /// <summary>Forgets every answer kept: something changed that the cache did not hear of.</summary>
    /// <remarks>The clock still moves, so a read under way is not kept either. Resident rows stay, to
    /// be read again into the same objects.</remarks>
    public void Forget()
    {
        this.Clear();
        foreach (var table in this.residentByTable) table?.ChangedAll();
        this.forgotten = ++this.clock;
    }

    /// <summary>
    /// A mark that grows whenever a row held by the character or by the account changes, in any table,
    /// or is taken back.
    /// </summary>
    /// <remarks>
    /// Every change takes a new tick of one clock, so the largest of the three only stays put while
    /// none of them moves. What a caller builds from such rows can be kept until the mark grows.
    /// </remarks>
    public long StampOf(long character, long account) =>
        Math.Max(this.forgotten, Math.Max(
            this.characterChanged.GetValueOrDefault(character), this.accountChanged.GetValueOrDefault(account)));

    /// <summary>The rows of <paramref name="shape"/>'s table kept resident; one shape per table.</summary>
    public SqliteResidentTable Resident<TRow>(SqliteResidentShape<TRow> shape)
        where TRow : SqliteResidentRow
    {
        if (this.residents.TryGetValue(shape, out var kept)) return kept;
        if (!this.tableIds.TryGetValue(shape.Table, out var table)
            || !Holds(this.tableKinds[table], SqliteOwnerKind.Character))
            throw new InvalidOperationException($"Table {shape.Table} names no character to keep its rows by.");
        if (this.residentByTable[table] is not null)
            throw new InvalidOperationException($"The rows of {shape.Table} are already kept in another shape.");
        kept = new SqliteResidentTable();
        this.residents.Add(shape, kept);
        this.residentByTable[table] = kept;
        return kept;
    }

    /// <summary>A resident row was used as it stood.</summary>
    public void ResidentHit() => this.ResidentHits++;

    /// <summary>A resident row was read again.</summary>
    public void ResidentRead() => this.ResidentReads++;

    /// <summary>Where a savepoint begins in the record of changes it may take back.</summary>
    public int Mark() => this.pendingChanges.Count;

    /// <summary>The savepoint begun at <paramref name="mark"/> was rolled back: what it changed is
    /// reported again, so nothing read while it stood is kept.</summary>
    public void RolledBack(int mark)
    {
        for (var i = mark; i < this.pendingChanges.Count; i++)
        {
            var (table, kind, id) = this.pendingChanges[i];
            this.Record(table, kind, id);
        }
        this.pendingChanges.RemoveRange(mark, this.pendingChanges.Count - mark);
    }

    /// <summary>No savepoint is open any more, so no change can be taken back.</summary>
    public void Settled() => this.pendingChanges.Clear();

    private Statement? Find(string statement)
    {
        if (this.instances.TryGetValue(statement, out var known)) return known;
        if (!this.statements.TryGetValue(statement, out known)) return null;
        this.Remember(statement, known);
        return known;
    }

    private void Remember(string statement, Statement known)
    {
        if (this.instances.Count >= InstanceLimit) this.instances.Clear();
        this.instances[statement] = known;
    }

    /// <summary>Drops every answer and, with them, every change: none can be older than an answer
    /// kept from now on.</summary>
    private void Clear()
    {
        this.entries.Clear();
        this.ownerChanges.Clear();
        Array.Clear(this.tableChanges);
    }

    private void Changed(int table, long? character, long? account, long? occasion, SqliteOwnerKind scope, long? scoped)
    {
        this.Changes++;
        this.Report(table, SqliteOwnerKind.None, 0);
        if (character is { } c) this.Report(table, SqliteOwnerKind.Character, c);
        if (account is { } a) this.Report(table, SqliteOwnerKind.Account, a);
        if (occasion is { } e) this.Report(table, SqliteOwnerKind.Event, e);
        if (scope != SqliteOwnerKind.None && scoped is { } o) this.Report(table, scope, o);
    }

    private void Report(int table, SqliteOwnerKind kind, long id)
    {
        this.Record(table, kind, id);
        this.pendingChanges.Add((table, kind, id));
    }

    /// <remarks>Also where a resident row hears it changed, whether by a write or by taking one back.</remarks>
    private void Record(int table, SqliteOwnerKind kind, long id)
    {
        var now = ++this.clock;
        if (kind == SqliteOwnerKind.None) this.tableChanges[table] = now;
        else
        {
            this.ownerChanges[(table, kind, id)] = now;
            if (kind == SqliteOwnerKind.Character)
            {
                this.residentByTable[table]?.Changed(id);
                this.Moved(this.characterChanged, id, now);
            }
            else if (kind == SqliteOwnerKind.Account)
                this.Moved(this.accountChanged, id, now);
        }
    }

    /// <summary>Bounded like the answers: starting over counts as forgetting, which every mark has
    /// to move past.</summary>
    private void Moved(Dictionary<long, long> owners, long id, long now)
    {
        if (owners.Count >= EntryLimit && !owners.ContainsKey(id))
        {
            this.characterChanged.Clear();
            this.accountChanged.Clear();
            this.forgotten = now;
        }
        owners[id] = now;
    }

    private bool IsCurrent(Statement statement, SqliteOwner owner, long readAt)
    {
        foreach (var table in statement.Tables)
        {
            if (Holds(this.tableKinds[table], owner.Kind))
            {
                if (this.ownerChanges.TryGetValue((table, owner.Kind, owner.Id), out var changed) && changed > readAt)
                    return false;
            }
            else if (this.tableChanges[table] > readAt)
                return false;
        }
        return true;
    }

    /// <summary>The tables <paramref name="statement"/> reads, as SQLite reports them while preparing it.</summary>
    /// <remarks>Prepared on a connection of the cache's own, never run, so asking costs the ledger nothing.</remarks>
    private int[] TablesReadBy(string statement)
    {
        if (this.probe is null)
        {
            var link = new SqliteConnection(new SqliteConnectionStringBuilder(this.connectionString) { Mode = SqliteOpenMode.ReadOnly }.ToString());
            link.Open();
            this.probe = link;
        }
        var read = new HashSet<int>();
        var handle = this.probe.Handle!;
        SQLitePCL.raw.sqlite3_set_authorizer(handle, (_, action, table, _, _, _) =>
        {
            if (action == SQLitePCL.raw.SQLITE_READ && this.tableIds.TryGetValue(table.utf8_to_string(), out var id))
                read.Add(id);
            return SQLitePCL.raw.SQLITE_OK;
        }, null);
        try
        {
            var rest = statement;
            while (!string.IsNullOrWhiteSpace(rest))
            {
                var code = SQLitePCL.raw.sqlite3_prepare_v2(handle, rest, out var prepared, out var tail);
                using (prepared)
                {
                    if (code != SQLitePCL.raw.SQLITE_OK)
                        throw new InvalidOperationException(
                            $"The cache could not tell what a statement reads: {SQLitePCL.raw.sqlite3_errmsg(handle).utf8_to_string()}");
                }
                rest = tail;
            }
        }
        finally
        {
            SQLitePCL.raw.sqlite3_set_authorizer(handle, (SQLitePCL.delegate_authorizer?)null, null);
        }
        return [.. read];
    }

    public void Dispose()
    {
        this.probe?.Dispose();
        this.probe = null;
    }

    private static bool Holds(OwnerKinds kinds, SqliteOwnerKind kind) =>
        kind != SqliteOwnerKind.None && (kinds & (OwnerKinds)(1 << (int)kind)) != 0;

    [Flags]
    private enum OwnerKinds : byte
    {
        None = 0,
        Character = 1 << 1,
        Account = 1 << 2,
        Event = 1 << 3,
    }

    private sealed class Statement(int[] tables)
    {
        public int[] Tables { get; } = tables;
    }

    private readonly record struct EntryKey(Statement Statement, SqliteOwner Owner);

    private readonly record struct Entry(long Clock, object? Value);
}
