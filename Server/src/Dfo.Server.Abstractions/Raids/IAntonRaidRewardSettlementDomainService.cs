using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Raids;

public sealed record AntonRaidRewardSettlementSeed(Guid Instance, uint Number, byte Phase, bool Succeeded,
    int DeathCount, DateTimeOffset StartedAt, DateTimeOffset EndedAt,
    IReadOnlyList<CharacterId> Audience, IReadOnlyList<AntonRaidRewardParticipant> Eligible)
{
    // Reward ownership survives disconnects. Only viewers receiving the movie can report its end.
    public IReadOnlyList<CharacterId>? MovieViewers { get; init; }
}

public enum AntonRaidRewardStage
{
    Result,
    Cards,
    SquadDelay,
    SquadItems,
    Delivering,
    Displaying,
    Finishing,
    Complete,
}

public sealed record AntonRaidRewardCard(CharacterId Character, AntonRaidRewardKind Kind, byte Slot, byte Flags,
    AntonRaidRewardItem Item);

public sealed record AntonRaidRewardSnapshot(AntonRaidRewardSettlementSeed Seed, byte Rank, AntonRaidRewardStage Stage,
    IReadOnlyList<AntonRaidRewardCard> Revealed)
{
    public IReadOnlyList<AntonRaidRewardCard> FinalCards { get; init; } = [];
}

public enum AntonRaidRewardAdvanceKind { CardsOpened, CardsAutoSelected, SquadItemsShown, Deliver, Finish }

public sealed record AntonRaidRewardAdvance(AntonRaidRewardAdvanceKind Kind, AntonRaidRewardSnapshot Snapshot,
    IReadOnlyList<AntonRaidRewardCard> Revealed, IReadOnlyList<AntonRaidRewardGrant> Grants, int MissingMovieReports = 0);

public enum AntonRaidMovieEvent { WindowOpened, WindowClosed, Disconnected, Replaying }

public sealed record AntonRaidMovieResult(AntonRaidRewardSnapshot Snapshot, bool OpenedNow, int Pending, bool Prompt);

public sealed record AntonRaidRewardSelection(bool Accepted, AntonRaidRewardSnapshot? Snapshot = null,
    AntonRaidRewardCard? Reveal = null, AntonRaidRewardGrant? Grant = null);

public readonly record struct AntonRaidRewardDeadline(Guid Instance, byte Phase, DateTimeOffset At);

public interface IAntonRaidRewardSettlementDomainService
{
    AntonRaidRewardSnapshot? Begin(AntonRaidRewardSettlementSeed seed, DateTimeOffset now);
    AntonRaidRewardSnapshot? Find(Guid instance, byte phase);
    void ObserveMovie(Guid instance, byte phase, CharacterId character, AntonRaidMovieEvent signal, DateTimeOffset now);
    AntonRaidMovieResult? FinishMovie(Guid instance, byte phase, CharacterId character, byte flag, DateTimeOffset now);
    AntonRaidRewardSelection Select(Guid instance, byte phase, CharacterId character, byte type, byte slot, DateTimeOffset now);
    IReadOnlyList<AntonRaidRewardDeadline> Deadlines();
    AntonRaidRewardAdvance? Advance(AntonRaidRewardDeadline expected, DateTimeOffset now);
    void RecordSquadReveal(Guid instance, byte phase, DateTimeOffset now);
    void MarkDelivered(Guid instance, byte phase, DateTimeOffset now);
    bool Complete(Guid instance, byte phase);
    void Forget(Guid instance);
}
