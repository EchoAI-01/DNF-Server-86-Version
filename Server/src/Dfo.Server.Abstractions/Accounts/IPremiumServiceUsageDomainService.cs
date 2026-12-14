using Dfo.Server.Abstractions.PremiumContracts;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Accounts;

public interface IPremiumServiceUsageDomainService
{
    DateTimeOffset CurrentPeriodStart { get; }
    ValueTask<IReadOnlyList<CharacterPremiumUsageSlotState>> ReadAsync(CharacterId id, CancellationToken token);
    ValueTask<IReadOnlyList<CharacterPremiumUsageSlotState>> ReadAtAsync(CharacterId id, DateTimeOffset at, CancellationToken token);
    ValueTask<ContractUsageView> ReadActionAsync(ContractSubject subject, ContractActionKey action, DateTimeOffset at, CancellationToken ct);
    ValueTask<bool> TryUseAsync(ContractSubject subject, ContractActionKey action, CancellationToken ct);
    ValueTask<ContractConsumption?> DecideAsync(ContractSubject subject, ContractActionKey action, DateTimeOffset at, CancellationToken ct);
    ValueTask ApplyAsync(ContractSubject subject, ContractActionKey action, ContractConsumption decision, CancellationToken ct);
    ValueTask OnPurchasedAsync(ContractSubject subject, IEnumerable<PremiumServiceType> services, CancellationToken ct);
}
