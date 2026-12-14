using System.Collections.Frozen;
using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Accounts;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Immutable;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.PremiumContracts;

namespace Dfo.Server.Application.PremiumContracts;

internal sealed record ContractCounter(string Key, Func<IPremiumServiceRuleService, int> Limit, string? FallbackKey = null);
internal sealed record CounterFact(PremiumServiceUsageRow? Row, CounterUsage Usage);

internal sealed record ContractAction(ContractActionId Id, ImmutableArray<ContractCounter> Counters,
    string? DisplayCounter = null,
    Func<IPremiumServiceRuleService, ImmutableArray<CounterFact>, ImmutableArray<ContractDebit>>? OnPurchase = null);

internal sealed record ContractContribution(string? Source, ServiceDescriptor Descriptor)
{
    public static ContractContribution Benefit<TContext, TSource>(string source)
        where TSource : class, IGameplayBenefitSource<TContext> =>
        new(source, ServiceDescriptor.Singleton<IGameplayBenefitSource<TContext>, TSource>());

    public static ContractContribution Activation<T>() where T : class, IContractActivationParticipant =>
        new(null, ServiceDescriptor.Singleton<IContractActivationParticipant, T>());
}

internal delegate GameplayBenefit? ContractExperience(IReadOnlyList<AccountPremiumEntryState> entries,
    DateTimeOffset at, ExperienceEvent occasion, IPremiumServiceRuleService rules);

internal sealed record ContractDefinition(ContractId Id, PremiumServiceType Service,
    int? ServiceSlot = null, string? InitializationName = null, bool SoldDirectly = false,
    PremiumBenefit? Benefit = null, ImmutableArray<ContractAction> Actions = default,
    ImmutableArray<ContractContribution> Contributions = default, ContractExperience? Experience = null,
    ImmutableArray<string> ReservedCounterKeys = default)
{
    public int ExpiryKey => (int)Service;
}

// One immutable index per composition. Player state is never stored in a declaration.
internal sealed class ContractRegistry
{
    private readonly FrozenDictionary<int, ContractDefinition> bySlot;
    private readonly FrozenDictionary<PremiumBenefit, PremiumServiceType> byBenefit;
    private readonly FrozenDictionary<ContractActionKey, ContractAction> byAction;
    public FrozenDictionary<int, ContractDefinition> ByExpiry { get; }
    public FrozenDictionary<ContractId, ContractDefinition> ById { get; }
    public ImmutableArray<ServiceDescriptor> Contributions { get; }
    public FrozenDictionary<Type, PremiumServiceType> Activations { get; }
    public ImmutableArray<ContractExperience> Experience { get; }
    public ImmutableArray<(byte Slot, string Key)> DisplayCounters { get; }

    public ContractRegistry(IEnumerable<ContractDefinition> definitions)
    {
        var ids = new Dictionary<ContractId, ContractDefinition>();
        var expiries = new Dictionary<int, ContractDefinition>();
        var slots = new Dictionary<int, ContractDefinition>();
        var benefits = new Dictionary<PremiumBenefit, PremiumServiceType>();
        var actions = new Dictionary<ContractActionKey, ContractAction>();
        var counters = new HashSet<string>(StringComparer.Ordinal);
        var display = new Dictionary<byte, string>();
        var contributions = new Dictionary<(Type, Type), ServiceDescriptor>();
        var sources = new HashSet<(Type, string)>();
        var activations = new Dictionary<Type, PremiumServiceType>();
        var experience = ImmutableArray.CreateBuilder<ContractExperience>();
        foreach (var definition in definitions)
        {
            var id = definition.Id;
            InvalidOperationException Invalid(string field) => new($"Invalid or duplicate contract {id.Value}: {field}.");
            if (string.IsNullOrWhiteSpace(id.Value) || !ids.TryAdd(id, definition)) throw Invalid("identity");
            if (definition.ExpiryKey <= 0 || definition.Service is PremiumServiceType.BlackDiamond
                or PremiumServiceType.PrivateStoreLicense or PremiumServiceType.AuctionCoupon
                || !expiries.TryAdd(definition.ExpiryKey, definition)) throw Invalid("expiry key");
            if (definition.ServiceSlot is { } slot)
            {
                if (slot is < 0 or >= 8 || !slots.TryAdd(slot, definition) || definition.SoldDirectly
                    || definition.ExpiryKey <= 127) throw Invalid("service slot");
            }
            else if (definition.ExpiryKey > 127) throw Invalid("ordinary premium type");
            if (definition.Benefit is { } benefit && !benefits.TryAdd(benefit, definition.Service))
                throw Invalid("benefit");
            if (definition.Experience is { } contribute) experience.Add(contribute);
            if (!definition.Contributions.IsDefaultOrEmpty)
            {
                var activation = false;
                foreach (var (source, contribution) in definition.Contributions)
                {
                    var service = contribution.ServiceType;
                    var isActivation = service == typeof(IContractActivationParticipant);
                    var isBenefit = service.IsConstructedGenericType
                        && service.GetGenericTypeDefinition() == typeof(IGameplayBenefitSource<>);
                    if ((!isBenefit && !isActivation) || (activation && isActivation)
                        || contribution.IsKeyedService || contribution.Lifetime != ServiceLifetime.Singleton
                        || contribution.ImplementationType is not { IsAbstract: false } implementation
                        || !service.IsAssignableFrom(implementation)
                        || !contributions.TryAdd((service, implementation), contribution))
                        throw Invalid($"contribution {service.Name}");
                    if (isActivation)
                    {
                        activations.Add(implementation, definition.Service);
                        activation = true;
                    }
                    else if (string.IsNullOrWhiteSpace(source) || !sources.Add((service, source)))
                        throw Invalid($"benefit source {source}");
                }
            }
            if (!definition.ReservedCounterKeys.IsDefaultOrEmpty)
            {
                foreach (var key in definition.ReservedCounterKeys)
                    if (string.IsNullOrWhiteSpace(key) || !counters.Add(key))
                        throw Invalid($"reserved counter {key}");
            }
            if (definition.Actions.IsDefaultOrEmpty) continue;
            foreach (var action in definition.Actions)
            {
                if (string.IsNullOrWhiteSpace(action.Id.Value) || !actions.TryAdd(new(id, action.Id), action))
                    throw Invalid("action");
                if (action.Counters.IsDefault || action.Counters.IsEmpty && action.OnPurchase is not null)
                    throw Invalid("counter declarations");
                var preceding = new HashSet<string>(StringComparer.Ordinal);
                foreach (var counter in action.Counters)
                {
                    if (string.IsNullOrWhiteSpace(counter.Key) || counter.Limit is null || !counters.Add(counter.Key)
                        || counter.FallbackKey is { } fallback && !preceding.Contains(fallback))
                        throw Invalid($"counter {counter.Key}");
                    preceding.Add(counter.Key);
                }
                if (action.DisplayCounter is { } key &&
                    (definition.ServiceSlot is not { } index || !action.Counters.Any(c => c.Key == key)
                     || !display.TryAdd(checked((byte)index), key))) throw Invalid("display counter");
            }
        }
        Activations = activations.ToFrozenDictionary();
        Experience = experience.ToImmutable();
        Contributions = [.. contributions.Values];
        ById = ids.ToFrozenDictionary();
        ByExpiry = expiries.ToFrozenDictionary();
        bySlot = slots.ToFrozenDictionary();
        byBenefit = benefits.ToFrozenDictionary();
        byAction = actions.ToFrozenDictionary();
        DisplayCounters = [.. display.OrderBy(x => x.Key).Select(x => (x.Key, x.Value))];
    }

    // The legacy A21 service layout is fixed. Only the production composition requires all eight slots.
    internal void ValidateServiceLayout()
    {
        for (var slot = 0; slot < 8; slot++)
        {
            if (!bySlot.TryGetValue(slot, out var definition) || definition.ExpiryKey != 580 + slot)
                throw new InvalidOperationException($"Missing or mismatched A21 contract slot {slot}.");
        }
    }

    internal void RequireDisplay(ContractActionKey key, string counter, int count)
    {
        if (!byAction.TryGetValue(key, out var action) || action.DisplayCounter != counter || action.Counters.Length != count)
            throw new InvalidOperationException($"Missing required A21 action or counters for {key}.");
    }

    public ContractDefinition ForSlot(int slot) => bySlot.TryGetValue(slot, out var contract)
        ? contract : throw new ArgumentOutOfRangeException(nameof(slot));
    public PremiumServiceType ForBenefit(PremiumBenefit benefit) => byBenefit.TryGetValue(benefit, out var service)
        ? service : throw new ArgumentOutOfRangeException(nameof(benefit));
    public ContractAction Action(ContractActionKey key) => byAction.TryGetValue(key, out var action)
        ? action : throw new ArgumentOutOfRangeException(nameof(key));
}
