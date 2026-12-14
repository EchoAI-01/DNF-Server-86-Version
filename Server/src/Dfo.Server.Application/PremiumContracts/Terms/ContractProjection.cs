using Dfo.Server.Data.Accounts;

namespace Dfo.Server.Application.PremiumContracts;

public static class ContractProjection
{
    // Static codecs share the fixed service layout checked at composition.
    public static int? ServiceSlot(this AccountPremiumEntryState entry) =>
        PremiumContractsRegistration.BuiltIn.ByExpiry.GetValueOrDefault(entry.PremiumType)?.ServiceSlot;

    public static IEnumerable<AccountPremiumEntryState> ActiveAt(this AccountEntitlementEntryState snapshot, DateTimeOffset at)
    {
        var now = at.ToUnixTimeSeconds();
        return snapshot.Premiums.Where(entry => entry.ExpiresAtUnixSeconds > now);
    }
}
