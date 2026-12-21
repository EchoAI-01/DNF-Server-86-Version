using Dfo.Server.Data.Parties;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Data.Raids;

public sealed record AntonRaidMember(
    SelectedSessionIdentity Session, ReadOnlyMemory<byte> Name, byte Job, byte GrowthType, byte Squad)
{
    public DateTimeOffset? DisconnectedAt { get; init; }
    public DateTimeOffset? RejoinUntil { get; init; }
}

public sealed record AntonRaidRecruitmentSnapshot(
    uint Number, ReadOnlyMemory<byte> Title, IReadOnlyList<AntonRaidMember> Members)
{
    public Guid TeamId { get; init; }
    public Guid? AttemptId { get; init; }
    public long Revision { get; init; }
    public DateTimeOffset? Deadline { get; init; }
    public AntonRaidAccess Access => new(Stage);
    public CharacterId? LeaderCharacterId { get; init; }
    public AntonRaidMember Leader => LeaderCharacterId is { } leader
        ? Members.First(member => member.Session.CharacterId == leader)
        : Members[0];
    public AntonRaidStage Stage { get; init; }
    public byte Phase { get; init; }
    public bool PreparingFromIntermission { get; init; }
}

public sealed record AntonRaidRecruitmentChange(
    uint Number,
    AntonRaidRecruitmentSnapshot? Raid,
    IReadOnlyList<AntonRaidRecruitmentSnapshot> Directory,
    IReadOnlyList<SelectedSessionIdentity> Audience)
{
    public bool PreparationCanceled { get; init; }
    // A returning session receives its own full board. Refresh the remaining observers even for a solo.
    public SelectedSessionIdentity? PresenceChanged { get; init; }
    // Opening and rejoin restore the board. Squad changes only refresh its status groups.
    public AntonRaidCombatSnapshot? Battle { get; init; }
    public IReadOnlyList<PartyNotificationPlan> Squads { get; init; } = [];
}

public sealed record AntonRaidRecruitmentResult(
    bool Succeeded, uint Number, IReadOnlyList<AntonRaidRecruitmentChange> Changes, PartyNotificationPlan Party)
{
    public static AntonRaidRecruitmentResult Refused { get; } = new(false, 0, [], PartyNotificationPlan.Empty);
    public static AntonRaidRecruitmentResult Declined { get; } = new(true, 0, [], PartyNotificationPlan.Empty);
}

public sealed record AntonRaidApproval(
    SelectedSessionIdentity Sender,
    SelectedSessionIdentity Recipient,
    AntonRaidMember Applicant,
    SelectedSessionIdentity Leader,
    uint Number,
    DateTimeOffset ExpiresAt);
