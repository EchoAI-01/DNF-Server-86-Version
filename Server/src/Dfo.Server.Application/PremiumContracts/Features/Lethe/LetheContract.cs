using System.Collections.Immutable;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.PremiumContracts;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal static class LetheContract
{
    internal static readonly ContractId Id = new("lethe");
    internal static readonly ContractDefinition Definition = new(Id, PremiumServiceType.LetheContract,
        InitializationName: "遗忘之契约", SoldDirectly: false,
        Contributions: [ContractContribution.Activation<LetheActivation>()]);

    internal static ValueTask<bool> IsActiveAsync(IAccountPremiumServices account, CancellationToken ct) =>
        account.IsActiveAsync(Definition.Service, ct);
}

internal sealed class LetheActivation(ILetheContractDomainService snapshots) : IContractActivationParticipant
{
    public ValueTask<ImmutableArray<byte>> CapturePagesAsync(ContractSubject subject, CancellationToken ct) =>
        snapshots.EnsureCapturedOnActivationAsync(subject.Account, subject.Character, ct);
}
