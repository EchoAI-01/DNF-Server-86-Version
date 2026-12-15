using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.Characters;
using Microsoft.Extensions.Logging;
namespace Dfo.Server.Application.Characters;

internal sealed class CharacterSkillPointDomainService(
    CharacterSkillFactsReader skills, ICharacterSkillRuleService rules,
    IDomainTransactionAccessor transactions, ILogger<CharacterSkillPointDomainService> logger) : ICharacterSkillPointDomainService
{
    public async ValueTask<CharacterSkillPointLedger?> LedgerAsync(CharacterId characterId, CancellationToken cancellationToken,
        SkillGroup group = SkillGroup.Pve)
    {
        if (await skills.ReadAsync(characterId, group, cancellationToken).ConfigureAwait(false) is not { } facts)
            return null;
        var ledger = rules.GetLedger(facts.Career, facts.Level, facts.Pages, facts.PointBasis);
        if (!ledger.IsComplete)
            logger.LogWarning("Character {CharacterId} has unknown learned skill rules {MissingSkillIds}; ledger is incomplete",
                characterId.Value, string.Join(",", ledger.MissingSkillIds));
        return ledger;
    }

    // Only cache the immutable wire fields. Decisions about spending always read LedgerAsync.
    // Collisions evict an entry, never share a balance. Publish only after commit so a
    // rolled-back skill edit cannot poison a later write with the same revision.
    private sealed record Projection(CharacterId Character, SkillPointVersion Version, CharacterSkillProtocolMirrorState Points);
    private readonly Projection?[] projections = new Projection?[4096];

    public async ValueTask<CharacterSkillProtocolMirrorState?> RemainingAsync(
        CharacterId characterId, CancellationToken cancellationToken)
    {
        var transaction = transactions.Current;
        var version = transaction is null ? null
            : await skills.ReadVersionAsync(characterId, cancellationToken).ConfigureAwait(false);
        var index = (int)((uint)characterId.Value % (uint)projections.Length);
        if (version is not null && Volatile.Read(ref projections[index]) is { } cached
            && cached.Character == characterId && cached.Version == version)
            return cached.Points;

        var ledger = await LedgerAsync(characterId, cancellationToken).ConfigureAwait(false);
        var points = ledger?.ToProtocolMirror();
        if (transaction is { IsReadOnly: false } && version is not null && ledger is { IsComplete: true } && points is not null)
        {
            var entry = new Projection(characterId, version, points);
            transaction.RegisterAfterCommit((this, characterId), _ =>
            {
                Volatile.Write(ref projections[index], entry);
                return ValueTask.CompletedTask;
            });
        }
        return points;
    }
}
