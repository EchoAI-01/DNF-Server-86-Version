using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Data.Channel;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Characters;

/// <summary>
/// How each character in a town is shown to others, kept between the arrivals that show it.
/// </summary>
/// <remarks>
/// <para>
/// Everyone in a town is drawn for each character that arrives there, and drawing one meant reading
/// it whole from a dozen stores. What is kept here is the part of that drawing that follows from what
/// is stored; the live position, dungeon and disguise are put on again at every reading.
/// </para>
/// <para>
/// A kept view is used while two things hold. The stamp of its character and account has not moved
/// (see <see cref="Abstractions.Persistence.IStoredOwnerChanges"/>), so whatever the character or
/// its account has had written since -- what it wears, its level, its guild membership -- shows at
/// once. And it is younger than <see cref="Lifetime"/>, which is all that bounds what changes without
/// either of them writing: fatigue coming back, a premium, name tag or medal running out, a daily
/// quota resetting, a guild renamed by someone else. Others may see those up to that late.
/// </para>
/// <para>
/// One slot per character, overwritten in place when the view is built again. Used only on the
/// executor, where the stamp exists.
/// </para>
/// </remarks>
internal sealed class TownParticipantViews
{
    /// <summary>How long a view is shown before it is built again however little was written.</summary>
    internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(1);

    /// <summary>Slots kept before the expired ones are dropped; a bound, not a target.</summary>
    private const int SlotLimit = 4096;

    private readonly Dictionary<CharacterId, Slot> slots = new();

    /// <summary>The view kept for <paramref name="session"/>, if it is still current at
    /// <paramref name="now"/> and nothing stored for it has changed since <paramref name="stamp"/>.</summary>
    public Stored? Find(SelectedSessionIdentity session, long stamp, DateTimeOffset now) =>
        this.slots.TryGetValue(session.CharacterId, out var slot)
        && slot.Session == session && slot.Stamp == stamp && now - slot.BuiltAt < Lifetime
            ? slot.View
            : null;

    /// <summary>Keeps <paramref name="view"/>, built from what was stored at <paramref name="stamp"/>
    /// and as of <paramref name="builtAt"/>.</summary>
    public void Keep(SelectedSessionIdentity session, long stamp, DateTimeOffset builtAt, Stored view)
    {
        GameplayWriteAssertion.Writing("TownParticipantViews.Keep");
        if (!this.slots.TryGetValue(session.CharacterId, out var slot))
        {
            if (this.slots.Count >= SlotLimit) this.DropExpired(builtAt);
            this.slots.Add(session.CharacterId, slot = new Slot());
        }
        slot.Session = session;
        slot.Stamp = stamp;
        slot.BuiltAt = builtAt;
        slot.View = view;
    }

    private void DropExpired(DateTimeOffset now)
    {
        foreach (var (character, slot) in this.slots)
        {
            if (now - slot.BuiltAt >= Lifetime) this.slots.Remove(character);
        }
        if (this.slots.Count >= SlotLimit) this.slots.Clear();
    }

    /// <summary>The part of a character's view that follows from what is stored.</summary>
    /// <param name="Character">The character as stored, before its live position.</param>
    /// <param name="Public">Its public state before its live dungeon and disguise.</param>
    internal sealed record Stored(
        ActiveCharacterState Character,
        ChannelEntryIdentity Channel,
        CharacterPublicEntryState Public,
        IReadOnlyList<InventoryItemState> Equipment,
        IReadOnlyList<CharacterPetRuntimeState> Pets);

    private sealed class Slot
    {
        public SelectedSessionIdentity? Session;
        public long Stamp;
        public DateTimeOffset BuiltAt;
        public Stored? View;
    }
}
