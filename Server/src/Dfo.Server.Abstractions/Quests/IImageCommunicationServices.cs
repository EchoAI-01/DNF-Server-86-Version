using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Quests;

public enum ImageCommunicationUseStatus
{
    Used,
    NotAllowed,
    InsufficientGold,
}

public readonly record struct ImageCommunicationUseResult(
    ImageCommunicationUseStatus Status,
    int ChargeGold = 0,
    int RemainingGold = 0);

/// <summary>Evaluates whether the image communication device may be used for the carried quests and at what gold cost.</summary>
public interface IImageCommunicationRuleService
{
    /// <summary>Returns the gold charge when at least one configured NPC entry is unlocked by <paramref name="activeQuestIds"/>; otherwise null.</summary>
    int? ResolveChargeGold(IReadOnlySet<int> activeQuestIds);
}

/// <summary>Validates eligibility and deducts the charge gold for a town image communication call (CMD 0x01DC).</summary>
public interface IImageCommunicationDomainService
{
    ValueTask<ImageCommunicationUseResult> UseAsync(SelectedSessionIdentity session, CancellationToken cancellationToken);
}
