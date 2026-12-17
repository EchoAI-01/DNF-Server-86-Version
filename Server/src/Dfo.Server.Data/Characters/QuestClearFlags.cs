using System.Collections.ObjectModel;

namespace Dfo.Server.Data.Characters;

/// <summary>A character's quest clear flags: the flag of each quest that has one set, by quest id.</summary>
/// <remarks>
/// The client takes them as one table of <see cref="TableLength"/> bytes indexed by quest id, yet a
/// character has set few of them, and most readers of a character never send the table. So the set
/// flags are what is kept, and the table is made for the message that carries it.
/// </remarks>
public sealed class QuestClearFlags
{
    public const int TableLength = 30_000;

    private readonly ReadOnlyDictionary<int, int> set;
    private byte[]? table;

    private QuestClearFlags(Dictionary<int, int> set) => this.set = new(set);

    public static QuestClearFlags Empty { get; } = new([]);

    /// <summary>
    /// The flags as stored. A later flag for the same quest replaces an earlier one, as writing them
    /// into the table in order would, and a zero flag is no flag.
    /// </summary>
    public static QuestClearFlags From(IReadOnlyList<(int QuestId, byte Value)> flags)
    {
        ArgumentNullException.ThrowIfNull(flags);
        var set = new Dictionary<int, int>(flags.Count);
        for (var index = 0; index < flags.Count; index++)
        {
            var (questId, value) = flags[index];
            ArgumentOutOfRangeException.ThrowIfNegative(questId, nameof(flags));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(questId, TableLength, nameof(flags));
            if (value == 0)
                set.Remove(questId);
            else
                set[questId] = value;
        }
        return set.Count == 0 ? Empty : new(set);
    }

    /// <summary>The flags a client table holds.</summary>
    public static QuestClearFlags FromTable(ReadOnlySpan<byte> table)
    {
        var set = new Dictionary<int, int>();
        for (var questId = 0; questId < table.Length; questId++)
            if (table[questId] != 0)
                set[questId] = table[questId];
        return set.Count == 0 ? Empty : new(set);
    }

    /// <summary>Each set flag by quest id.</summary>
    public IReadOnlyDictionary<int, int> Set => set;

    /// <summary>
    /// The client's table, made on the first ask and shared after it, as the table a character's
    /// state used to carry was. Nothing writes into it.
    /// </summary>
    public byte[] Table => table ??= ToTable();

    /// <summary>A table of the caller's own.</summary>
    public byte[] ToTable()
    {
        var table = new byte[TableLength];
        foreach (var (questId, value) in set)
            table[questId] = (byte)value;
        return table;
    }
}
