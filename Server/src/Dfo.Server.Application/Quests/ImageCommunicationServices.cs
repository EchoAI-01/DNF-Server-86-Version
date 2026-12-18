using Dfo.Server.Abstractions.Activities;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Quests;

/// <summary>
/// Matches A21 client <c>0x011F40D0</c>: an entry in <c>etc/imagecommunication.etc</c> is selectable when every
/// quest listed under its <c>[require quest]</c> is currently carried (regardless of trigger value).
/// </summary>
internal sealed class ImageCommunicationRuleService(IImageCommunicationContentSource content)
    : IImageCommunicationRuleService
{
    public int? ResolveChargeGold(IReadOnlySet<int> activeQuestIds)
    {
        ArgumentNullException.ThrowIfNull(activeQuestIds);
        var definition = content.GetDefinition();
        if (definition.ChargeGold < 0 || definition.Npcs.Count == 0)
            return null;

        foreach (var npc in definition.Npcs)
        {
            if (npc.RequiredQuestIds.All(activeQuestIds.Contains))
                return definition.ChargeGold;
        }

        return null;
    }
}

internal sealed class ImageCommunicationDomainService(
    ICharacterDomainService characters,
    ICharacterQuestLogDomainService questLogs,
    ICharacterActivityAdmission activityAdmission,
    IImageCommunicationRuleService rules,
    IDomainTransactionAccessor transactions) : IImageCommunicationDomainService
{
    public async ValueTask<ImageCommunicationUseResult> UseAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken)
    {
        if (transactions.Current is not { IsReadOnly: false })
            throw new InvalidOperationException("Image communication use requires a write transaction.");

        if (activityAdmission.Conflict(ActivityAdmission.ImageCommunication, session) is not null)
            return new(ImageCommunicationUseStatus.NotAllowed);

        var carried = await questLogs
            .LogOf(session.AccountId, session.CharacterId)
            .CarriedAsync(cancellationToken)
            .ConfigureAwait(false);
        var activeQuestIds = carried.Select(quest => quest.QuestId).ToHashSet();

        if (rules.ResolveChargeGold(activeQuestIds) is not { } chargeGold)
            return new(ImageCommunicationUseStatus.NotAllowed);

        if (await characters.Get(session.CharacterId).TrySpendGoldAsync(chargeGold, cancellationToken)
                .ConfigureAwait(false) is not { } remainingGold)
            return new(ImageCommunicationUseStatus.InsufficientGold);

        return new(ImageCommunicationUseStatus.Used, chargeGold, remainingGold);
    }
}
