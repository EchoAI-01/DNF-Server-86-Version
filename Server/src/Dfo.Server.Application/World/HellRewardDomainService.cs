using Dfo.Server.Abstractions.World;
using Dfo.Server.Abstractions.Content;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.World;

internal sealed class HellRewardDomainService(IHellRewardRuleService rules,
    IMonsterDropDomainService drops,
    ILogger<HellRewardDomainService> logger, Inventory.PotionBuffDomainService potions, TimeProvider clock) : IHellRewardDomainService
{
    public async ValueTask<HellActorReward> FreezeActorAsync(int code, MonsterDropContext context, CancellationToken token)
    {
        var eligible = rules.EligibleForGroupReward(code, context.SourceType == Dfo.Server.Abstractions.Content.IndependentDropSourceType.APC);
        var loot = new List<RolledDrop>(await drops.GenerateIndependentAsync(code, context, token).ConfigureAwait(false));
        foreach (var participant in context.Participants)
            loot.AddRange(await drops.GeneratePersonalAsync(code, participant.CharacterId, context, token).ConfigureAwait(false));
        return new(loot.ToArray(), eligible);
    }

    public async ValueTask<IReadOnlyList<RolledDrop>> FreezeGroupAsync(HellGroupRewardContext context, CancellationToken token)
    {
        // The group has one shared equipment roll. Apply the strongest participant once at freeze time.
        var at = clock.GetUtcNow();
        var bonus = 0;
        foreach (var member in context.Drop.Participants)
            foreach (var potion in await potions.ActiveAsync(member.CharacterId, at, token).ConfigureAwait(false))
                if (potion.Row.Kind == PotionBuffKind.Epic) bonus = Math.Max(bonus, potion.Amount);
        context = context with { EpicBonusPercent = bonus };
        var loot = await rules.DrawGroupAsync(context, token).ConfigureAwait(false);
        logger.LogInformation("Hell group reward frozen: Run={RunId} Dungeon={DungeonId} Cell={Cell} Group={GroupIndex} HellDifficulty={HellDifficulty} Equipment={EquipmentCount} Pieces={PieceCount}",
            context.Drop.RunId, context.Drop.DungeonId, context.Drop.Cell, context.GroupIndex, context.HellDifficulty,
            loot.Count(x => x.Kind == DropItemKind.Equipment), loot.Count(x => x.Kind == DropItemKind.Stackable));
        return loot;
    }
}
