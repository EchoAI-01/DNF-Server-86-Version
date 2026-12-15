using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Microsoft.Extensions.Logging;

using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Protocol.Game.QuestAcceptance;

/// <summary>
/// Takes the quest on, answers with what it opened at, and refreshes the offer list.
/// </summary>
/// <remarks>
/// After acknowledgement, an accepted quest refreshes the offer list from current character
/// progression, career and quest-log facts. The refreshed list follows in the existing frame order.
///
/// <b>Answering at all is what matters most here.</b> Before this existed the client sent the
/// request, waited, and sent it again: the two acceptances observed live arrived twice each.
/// </remarks>
public sealed record GameAcceptQuestCommand(NetworkDispatchContext Dispatch, AcceptQuestRequest Input) : IProtocolCommand<QuestAcceptOutcome>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}
public sealed class GameAcceptQuestCommandHandler(
    ICharacterDomainService characters,
    ISelectedSessionDomainService selectedSessions,
    ICommandWorkUnits units,
    IGameCommandOutbox outbox,
    IQuestOfferRefreshDomainService offers,
    ILogger<GameAcceptQuestCommandHandler> logger,
    IQuestAcceptanceDomainService acceptance,
    IStoryBookDomainService storyBooks,
    ICommandProjections projections,
    TimeProvider clock)
    : ICommandHandler<GameAcceptQuestCommand, QuestAcceptOutcome>
{
    public async ValueTask<QuestAcceptOutcome> HandleAsync(CommandExecutionContext execution, GameAcceptQuestCommand command, CancellationToken cancellationToken)
    {
        var context = command.Dispatch;
        var message = command.Input;
        if (!selectedSessions.TryGetInWorld(context.Connection.ConnectionId, out var session))
        {
            // No character in the world on this connection, so there is nothing to carry the quest.
            // Refused rather than ignored: silence is what made the client repeat itself.
            logger.LogWarning(
                "Accept quest {ConnectionId}: quest {Quest} with no character in the world",
                context.Connection.ConnectionId, message.QuestId);
            await AnswerAsync(
                context,
                new AcceptQuestAcknowledgement(
                    false, message.QuestId, 0, [], (byte)QuestAcceptRefusal.Unknown),
                cancellationToken).ConfigureAwait(false);
            return QuestAcceptOutcome.Refuse(message.QuestId, QuestAcceptRefusal.Unknown);
        }

        if (await storyBooks.IsChapterAsync(message.QuestId, cancellationToken).ConfigureAwait(false))
            return await AcceptStoryBookAsync(execution, command, session, cancellationToken).ConfigureAwait(false);

        var outcome = await units.WriteAsync(execution, new("AcceptQuest", [new(session, context.Connection, message.Metadata)]),
            (_, token) => AcceptAsync(new(session.AccountId, session.CharacterId, message.QuestId), token),
            cancellationToken).ConfigureAwait(false);

        logger.LogInformation(
            "Accept quest {ConnectionId} account={Account}: quest={Quest} {Verdict} trigger={Trigger} items={Items}",
            context.Connection.ConnectionId,
            session.AccountId,
            message.QuestId,
            outcome.Accepted ? "accepted" : $"refused({outcome.Refusal})",
            outcome.InitialTrigger,
            outcome.Items.Count);

        await AnswerAsync(
            context,
            new AcceptQuestAcknowledgement(
                outcome.Accepted,
                outcome.QuestId,
                outcome.InitialTrigger,
                outcome.Items,
                (byte)(outcome.Refusal ?? QuestAcceptRefusal.Unknown)),
            cancellationToken).ConfigureAwait(false);

        if (!outcome.Accepted)
            return outcome;

        if (outcome.AccountMaterials is { Count: > 0 } accountMaterials)
        {
            await outbox.RegisterExplicitAsync(
                context.Connection.ConnectionId,
                new GameExplicitMessageDelivery(
                    [GameInventoryDelivery.VirtualResourceNotification(
                        [.. accountMaterials.Select(material => new InventoryRuntimeValueState(
                            material.SlotIndex,
                            material.ItemId,
                            material.Value))],
                        DateTimeOffset.UtcNow)],
                    []),
                cancellationToken).ConfigureAwait(false);
        }

        if (outcome.QuestProgress is { } progress)
        {
            var projected = progress.Quests.OrderBy(quest => quest.Slot)
                .Select(quest => new AcceptedQuestProgressState(
                    checked((ushort)quest.QuestId),
                    unchecked((uint)quest.TriggerValue)))
                .ToArray();
            await outbox.RegisterExplicitAsync(
                context.Connection.ConnectionId,
                new GameExplicitMessageDelivery(
                    [new AcceptedQuestProgressMessage(projected)], []),
                cancellationToken).ConfigureAwait(false);
        }

        // An accepted quest must disappear immediately, even if its other prerequisites still hold.
        if (!selectedSessions.IsInWorld(session))
            return outcome;
        var currentProgress = await characters.Get(session.CharacterId).ProgressAsync(cancellationToken).ConfigureAwait(false);
        if (currentProgress is null)
            return outcome;
        var available = await offers.ReadAvailableAsync(
            session.AccountId, session.CharacterId, currentProgress.Level, cancellationToken).ConfigureAwait(false);
        if (selectedSessions.IsInWorld(session))
            await outbox.RegisterExplicitAsync(
                context.Connection.ConnectionId,
                new GameExplicitMessageDelivery([new AvailableQuestListMessage(currentProgress.Level, available)], []),
                cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    private async ValueTask<QuestAcceptOutcome> AcceptStoryBookAsync(CommandExecutionContext execution,
        GameAcceptQuestCommand command, SelectedSessionIdentity session, CancellationToken ct)
    {
        var context = command.Dispatch;
        var questId = command.Input.QuestId;
        var actor = new SelectedSessionRecipient(session, context.Connection, command.Input.Metadata);
        var result = await units.WriteAsync(execution,
            new("AcceptStoryBookChapter", [actor], Footprint: CommandFootprintMode.NonRequest),
            async (unit, token) =>
            {
                try
                {
                    return await storyBooks.AcceptAsync(session, questId, clock.GetUtcNow(), unit.Footprint, token)
                        .ConfigureAwait(false);
                }
                catch (OpeningRejectedException rejection) when (!TransactionOutcomeUncertainException.Contains(rejection))
                {
                    unit.RequireRollback();
                    logger.LogInformation("Story book chapter {QuestId} refused for character={CharacterId}: {Reason}",
                        questId, session.CharacterId, rejection.Message);
                    return StoryBookAcceptance.Refuse(QuestAcceptanceRefusal.NotAcceptable);
                }
            }, ct).ConfigureAwait(false);

        if (result.Refusal is { } refusal)
        {
            var code = WireCodeFor(refusal);
            await AnswerAsync(context, new(false, questId, 0, [], (byte)code), ct).ConfigureAwait(false);
            return QuestAcceptOutcome.Refuse(questId, code);
        }

        var inventory = result.Inventory ?? throw new InvalidOperationException("An accepted story chapter needs its inventory receipt.");
        storyBooks.Disarm(session);
        var snapshot = new StoryBook.StoryBookInfoMessage(await storyBooks.ReadAsync(session.AccountId, ct).ConfigureAwait(false));
        var answer = new AcceptQuestAcknowledgement(true, questId, result.InitialTrigger, [], 0);
        await projections.ProjectAsync(new NotificationAudience.TheseSessions([session]),
            new OpeningCompleted(inventory, [answer], FollowingMessages: [snapshot]), ct).ConfigureAwait(false);
        logger.LogInformation("Story book chapter {QuestId} accepted for character={CharacterId}", questId, session.CharacterId);
        return new(true, questId, result.InitialTrigger, []);
    }

    private ValueTask AnswerAsync(
        NetworkDispatchContext context,
        AcceptQuestAcknowledgement acknowledgement,
        CancellationToken cancellationToken) =>
        outbox.RegisterExplicitAsync(
            context.Connection.ConnectionId,
            new GameExplicitMessageDelivery([acknowledgement], []),
            cancellationToken);

    internal async ValueTask<QuestAcceptOutcome> AcceptAsync(
        QuestAcceptanceInput command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var accepted = await acceptance.AcceptAsync(
            command.AccountId, command.CharacterId, command.QuestId, cancellationToken).ConfigureAwait(false);
        if (accepted.Refusal is { } refusal)
            return QuestAcceptOutcome.Refuse(command.QuestId, WireCodeFor(refusal));

        var placed = new List<AcceptedQuestItem>(accepted.Items.Count);
        var accountChanges = new List<InventoryRuntimeValueState>();
        foreach (var item in accepted.Items)
        {
            placed.Add(new(checked((ushort)ItemGrantWireProjection.Index(item)), (uint)item.Snapshot.ItemId, (uint)item.Count));
            if (ItemGrantWireProjection.Shared(item) is { } shared) accountChanges.Add(shared);
        }
        return new QuestAcceptOutcome(
            true, command.QuestId, accepted.InitialTrigger, placed,
            QuestProgress: accepted.QuestProgress,
            AccountMaterials: accountChanges);
    }

    private static QuestAcceptRefusal WireCodeFor(QuestAcceptanceRefusal refusal) => refusal switch
    {
        QuestAcceptanceRefusal.NotAcceptable => QuestAcceptRefusal.Unknown,
        QuestAcceptanceRefusal.AlreadyCarried => QuestAcceptRefusal.AlreadyActive,
        QuestAcceptanceRefusal.AlreadyCleared => QuestAcceptRefusal.AlreadyActive,
        QuestAcceptanceRefusal.NoFreeSlot => QuestAcceptRefusal.ActiveListFull,
        QuestAcceptanceRefusal.ManagedByAchievement => QuestAcceptRefusal.Unknown,
        QuestAcceptanceRefusal.UnsupportedObjective => QuestAcceptRefusal.Unknown,
        QuestAcceptanceRefusal.NoRoomForItems => QuestAcceptRefusal.NoRoomForItems,
        _ => throw new ArgumentOutOfRangeException(
            nameof(refusal), refusal, "No code was decided for this refusal."),
    };
}
