using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Data.Accounts;

namespace Dfo.Server.Application.PremiumContracts;

internal readonly record struct TermChange(long Expected, long Next);

internal static class ContractTermRuleService
{
    // The archive contains legacy ordinary types without a server-side effect.
    internal static bool CanExtend(PremiumServiceType service) =>
        service != PremiumServiceType.BlackDiamond && ((int)service is >= 1 and <= 127
            || Enum.IsDefined(service));

    internal static bool IsActive(IReadOnlyList<AccountPremiumEntryState> entries, PremiumServiceType service,
        DateTimeOffset at) => entries.Any(x => x.PremiumType == (int)service && x.ExpiresAtUnixSeconds > at.ToUnixTimeSeconds());

    internal static TermChange? Decide(long previous, TimeSpan duration, DateTimeOffset at)
    {
        if (duration.Ticks <= 0 || duration.Ticks % TimeSpan.TicksPerSecond != 0) return null;
        return new(previous, checked(Math.Max(previous, at.ToUnixTimeSeconds()) + duration.Ticks / TimeSpan.TicksPerSecond));
    }
}
