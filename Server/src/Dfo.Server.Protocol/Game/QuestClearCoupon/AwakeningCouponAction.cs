using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Settlement;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.QuestClearCoupon;

internal sealed class AwakeningCouponAction(IAwakeningCouponSettlementDomainService coupons,
    ICharacterQuestLogDomainService logs, IMirrorAradQuestDomainService mirror,
    ISelectedCharacterCurrentViewDomainService views, IQuestOfferRefreshDomainService offers,
    ICharacterVisibleSessionDomainService visibility, ICommandProjections projections,
    TimeProvider clock, ILogger<AwakeningCouponAction> logger) : IQuestClearCouponAction
{
    internal const uint First = 118;
    internal const uint Second = 120;
    public string Name => "AwakeningCoupon";
    public IReadOnlyCollection<uint> Actions => [First, Second];
    private sealed record Settled(QuestClearCouponResult Result) : QuestClearCouponSettlement;

    public async ValueTask<QuestClearCouponSettlement> UseAsync(QuestClearCouponLine line,
        IEffectFootprintRecorder footprint, CancellationToken ct) =>
        new Settled(await coupons.UseAsync(line.Session, line.Source,
            line.Request.Action == First ? AwakeningCouponStage.First : AwakeningCouponStage.Second,
            clock.GetUtcNow(), footprint, ct).ConfigureAwait(false));

    public async ValueTask<bool> ProjectAsync(QuestClearCouponLine line, QuestClearCouponSettlement settled, CancellationToken ct)
    {
        var session = line.Session;
        var result = ((Settled)settled).Result;
        logger.LogInformation("Awakening coupon action={Action} character={CharacterId} completed={Quests}",
            line.Request.Action, session.CharacterId, string.Join(',', result.CompletedQuestIds));
        var log = logs.LogOf(session.AccountId, session.CharacterId);
        var cleared = await log.ClearedAsync(ct).ConfigureAwait(false);
        var carried = await log.CarriedAsync(ct).ConfigureAwait(false);
        var merged = await mirror.MergeAsync(session.CharacterId, new(carried), ct).ConfigureAwait(false);
        var following = QuestClearCouponProjection.FromLog(cleared, merged.Quests).ToList();
        var current = await views.TryLoadAsync(session, ct).ConfigureAwait(false);
        if (current is not null)
        {
            following.Add(new SkillStateMessage(current.CharacterEntry.Skills));
            var level = current.Character.Progression.Level;
            current = await offers.RefreshAsync(current, session.AccountId, session.CharacterId, level, ct).ConfigureAwait(false);
            following.Add(new AvailableQuestListMessage(level, current.World.Content.AvailableQuests));
        }
        await line.CompleteAsync(projections, result.Inventory, following, ct).ConfigureAwait(false);
        await projections.ProjectAsync(new NotificationAudience.TheseSessions(visibility.Resolve(session)),
            new CharacterUserStateRefresh(session), ct).ConfigureAwait(false);
        return true;
    }
}
