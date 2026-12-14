using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.PremiumContracts;
using Dfo.Server.Application.PremiumContracts;
using Dfo.Server.Application.PremiumContracts.Features;
using Xunit;

namespace Dfo.Server.Application.Tests.PremiumContracts;

public sealed class ContractRegistryTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void Built_in_declarations_preserve_independent_sales_initialization_and_projection()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddPremiumContracts();
        var registry = (ContractRegistry)Assert.Single(services, x => x.ServiceType == typeof(ContractRegistry)).ImplementationInstance!;
        Assert.Equal(new[] { 22, 27, 84, 97 }, registry.ByExpiry.Values.Where(x => x.SoldDirectly).Select(x => x.ExpiryKey).Order());
        Assert.Equal(new[] { 22, 27, 33, 84, 97 }, registry.ByExpiry.Values.Where(x => x.InitializationName != null).Select(x => x.ExpiryKey).Order());
        for (var i = 0; i < 8; ++i) Assert.Equal(580 + i, registry.ForSlot(i).ExpiryKey);
        Assert.Equal(new byte[] { 0, 1, 3, 5, 6 }, registry.DisplayCounters.Select(x => x.Slot));
        Assert.Equal("premium_auto_repair_used", registry.Action(AutoRepairContract.Use).DisplayCounter);
        Assert.Equal(PremiumServiceType.AutoRepair, registry.ForBenefit(PremiumBenefit.AutoRepair));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Production_layout_requires_all_legacy_slots_keys_and_actions()
    {
        var contracts = PremiumContractsRegistration.BuiltIn.ById.Values;
        Assert.Throws<InvalidOperationException>(() =>
            new ContractRegistry(contracts.Where(d => d.Id != FastPotContract.Id)).ValidateServiceLayout());
        Assert.Throws<InvalidOperationException>(() =>
            new ContractRegistry(contracts.Select(d => d.Id == AutoRepairContract.Id
                ? d with { Service = (PremiumServiceType)999 } : d)).ValidateServiceLayout());
        Assert.Throws<InvalidOperationException>(() =>
            PremiumContractsRegistration.Validate(new ContractRegistry(contracts.Select(d => d.Id == AutoRepairContract.Id
                ? d with { Actions = [] } : d))));
        Assert.Throws<InvalidOperationException>(() =>
            PremiumContractsRegistration.Validate(new ContractRegistry(contracts.Select(d => d.Id == DoublePotContract.Id
                ? d with { Actions = [d.Actions.Single() with { DisplayCounter = DoublePotContract.TotalCounter }] } : d))));
        Assert.Throws<InvalidOperationException>(() =>
            PremiumContractsRegistration.Validate(new ContractRegistry(contracts.Select(d => d.Id == AutoHpMpRecoveryContract.Id
                ? d with { Actions = [new(new("extra"), [new("slot4", _ => 1)], "slot4")] } : d))));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Removing_growth_also_removes_its_experience_contribution()
    {
        var builtIn = PremiumContractsRegistration.BuiltIn;
        Assert.Single(builtIn.Experience);
        var registry = new ContractRegistry(builtIn.ById.Values.Where(x => x.Id != GrowthContract.Id));
        Assert.Empty(registry.Experience);
        Assert.DoesNotContain(registry.Contributions, x => x.ImplementationType == typeof(GrowthBossDropBenefits));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Puppet_check_is_reserved_only_when_quest_helper_is_registered()
    {
        var owner = QuestHelperContract.Definition;
        var trial = new ContractDefinition(new("trial"), (PremiumServiceType)120,
            Actions: [new(new("use"), [new(QuestHelperContract.PuppetCheck, _ => 1)])]);

        Assert.Throws<InvalidOperationException>(() => new ContractRegistry([owner, trial]));
        Assert.Throws<InvalidOperationException>(() => new ContractRegistry([trial, owner]));
        Assert.Throws<InvalidOperationException>(() => new ContractRegistry([owner,
            trial with { Actions = [], ReservedCounterKeys = [QuestHelperContract.PuppetCheck] }]));
        var registry = new ContractRegistry([trial]);
        Assert.Single(registry.ById);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Conflicts_are_rejected_before_a_player_is_loaded()
    {
        var first = AutoRepairContract.Definition;
        var other = FreeGoldCardContract.Definition;
        var action = first.Actions.Single();
        void Reject(ContractDefinition invalid) =>
            Assert.Throws<InvalidOperationException>(() => new ContractRegistry([first, invalid]));
        var activation = LetheContract.Definition.Contributions.Single();
        Reject(other with { Contributions = [activation, activation] });
        Reject(other with { Id = first.Id });
        Reject(other with { Service = first.Service });
        Reject(other with { ServiceSlot = 6 });
        Reject(other with { ServiceSlot = 8 });
        Reject(other with { Benefit = first.Benefit });
        Reject(other with { Actions = [action] });
        Reject(other with { ReservedCounterKeys = [" "] });
        Reject(other with { ReservedCounterKeys = ["marker", "marker"] });
        Reject(other with { ReservedCounterKeys = [AutoRepairContract.Counter] });
        Reject(other with { ReservedCounterKeys = [FreeGoldCardContract.Counter] });
        Reject(other with { Actions = [new(new("a"), [], "missing")] });
        Reject(other with { Actions = [new(new("a"), [new("a", null!)])] });
        Reject(other with { Actions = [new(new("a"), []), new(new("a"), [])] });
        Reject(other with { Actions = [new(new("a"), [new("a", _ => 1)], "a"),
            new(new("b"), [new("b", _ => 1)], "b")] });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Slotless_actions_need_no_public_enum_or_service_slot()
    {
        var id = new ContractId("fixture");
        var registry = new ContractRegistry([new(id, (PremiumServiceType)120,
            Actions: [new(new("first"), [new("one", _ => 3)]), new(new("second"), [new("two", _ => 4)])])]);
        Assert.Equal("one", registry.Action(new(id, new("first"))).Counters.Single().Key);
        Assert.Equal("two", registry.Action(new(id, new("second"))).Counters.Single().Key);
        Assert.Empty(registry.DisplayCounters);
    }
}
