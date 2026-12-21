using Dfo.Server.Data.Characters;

namespace Dfo.Server.Data.Raids;

public enum AntonRaidStage : byte
{
    Recruiting = 0,
    Preparing = 1,
    Attacking = 2,
    Settling = 3,
    Completed = 4,
    Break = 5,
    Failed = 6,
}

public readonly record struct AntonRaidDeadline(Guid Instance, uint Number, long Generation, DateTimeOffset At);

/// <summary>A null character omits the identity of a member awaiting rejoin.</summary>
public sealed record AntonRaidTicket(CharacterId? Character, long Count, bool Ready);

public enum AntonRaidSquadSignal { Settings, Invite, Accept }

/// <summary>Stage gates shared by team commands and the read-only raid board.
/// Caller, location, ticket and squad checks are applied after these gates.</summary>
public readonly record struct AntonRaidAccess(AntonRaidStage Stage)
{
    public bool CanRecruit => Stage is AntonRaidStage.Recruiting or AntonRaidStage.Break;
    public bool CanPrepare => Stage is AntonRaidStage.Recruiting or AntonRaidStage.Break;
    public bool CanPlanSquads => Stage == AntonRaidStage.Recruiting;
    public bool CanMoveSquads => Stage is AntonRaidStage.Attacking or AntonRaidStage.Break;
    public bool CanManageTeam => CanRecruit || Stage is AntonRaidStage.Attacking or AntonRaidStage.Settling;
    public bool Closing => Stage is AntonRaidStage.Completed or AntonRaidStage.Failed;
}
