using Dfo.Server.Abstractions.Pvp;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.Pvp;

internal sealed class PvpGradeGrantDomainService(IPvpRecordDomainStore records, IPvpSettlementRuleService rules)
    : IPvpGradeGrantDomainService
{
    public async ValueTask<bool> TryGrantAsync(CharacterId character, int amount, CancellationToken ct)
    {
        var record = await records.ReadAsync(character, ct).ConfigureAwait(false);
        if (amount <= 0 || record.Grade >= rules.MaximumGrade) return false;
        var current = record.Experience ?? rules.LowerBound(record.Grade);
        if (current < rules.LowerBound(record.Grade) || current >= rules.UpperBound(record.Grade)) return false;
        var next = Math.Min(current + amount, rules.LowerBound(rules.MaximumGrade));
        await records.UpdateGradeAsync(character, rules.GradeOf(next), next, ct).ConfigureAwait(false);
        return true;
    }
}
