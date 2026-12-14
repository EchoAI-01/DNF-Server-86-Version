using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.PremiumContracts;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Benefits;
using Dfo.Server.Application.PremiumContracts;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Dfo.Server.Application.Tests.PremiumContracts;

[Trait("Category", "Unit")]
public sealed class PluginTrialTests
{
    private const PremiumServiceType ActionService = (PremiumServiceType)120;
    private const PremiumServiceType BenefitService = (PremiumServiceType)121;
    private const string DrawCounter = "plugin_trial_draw";
    private const string RepairCounter = "plugin_trial_repair";
    private const string BenefitSource = "plugin-trial-quest-contract";
    private const string BenefitKey = "plugin-trial-quest-materials";
    private static readonly ContractSubject Subject = new(new(1), new(1));
    private static readonly ContractId ActionContractId = new("plugin-trial-actions");
    private static readonly ContractActionKey Draw = new(ActionContractId, new("draw"));
    private static readonly ContractActionKey Repair = new(ActionContractId, new("repair"));
    private static readonly ContractDefinition ActionContract = new(ActionContractId, ActionService,
        Actions: [new(Draw.Action, [new(DrawCounter, _ => 255)]),
                  new(Repair.Action, [new(RepairCounter, _ => 2)])]);
    private static readonly ContractDefinition BenefitContract = new(new(BenefitSource), BenefitService,
        Contributions: [ContractContribution.Benefit<AccountId, TrialQuestDropBenefits>(BenefitSource)]);

    [Fact]
    public async Task Account_renewal_preserves_independent_character_quotas_until_exact_expiry()
    {
        using var shop = CreateShopWithPlugins();
        var account = shop.Services.GetRequiredService<IPremiumServiceDomainService>().For(Subject.Account);
        var usage = shop.Services.GetRequiredService<IPremiumServiceUsageDomainService>();
        var scope = shop.Services.GetRequiredService<DomainTransactionScope>();
        var counters = shop.Services.GetRequiredService<IPremiumServiceUsageTable>();
        var start = shop.Clock.GetUtcNow();
        var duration = TimeSpan.FromMinutes(10);
        var firstExpiry = start.Add(duration);
        var renewedExpiry = firstExpiry.Add(duration);

        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            await using var tx = scope.Begin();
            Assert.Equal(new AccountPremiumEntryState((int)ActionService, firstExpiry.ToUnixTimeSeconds()),
                await account.ExtendAsync(ActionService, duration, default));
            await tx.CommitAsync(default);
        });

        shop.Clock.Advance(TimeSpan.FromMinutes(2));
        var at = shop.Clock.GetUtcNow();
        // Start from a persisted quota to exercise the last legal debit and attempted overflow.
        shop.Sql($"""
            INSERT INTO character_daily_counters(character_id,counter_key,value,last_consumed_at)
            VALUES(1,'{DrawCounter}',254,{at.ToUnixTimeMilliseconds()});
            """);

        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            await using var tx = scope.Begin();
            Assert.Equal(new AccountPremiumEntryState((int)ActionService, renewedExpiry.ToUnixTimeSeconds()),
                await account.ExtendAsync(ActionService, duration, default));

            Assert.True(await usage.TryUseAsync(Subject, Repair, default));
            var draw = await usage.ReadActionAsync(Subject, Draw, at, default);
            Assert.Equal(1, draw.Available);
            Assert.Equal(new CounterUsage(DrawCounter, 254, 255), Assert.Single(draw.Counters));

            Assert.True(await usage.TryUseAsync(Subject, Draw, default));
            Assert.False(await usage.TryUseAsync(Subject, Draw, default));
            var repair = await usage.ReadActionAsync(Subject, Repair, at, default);
            Assert.Equal(1, repair.Available);
            Assert.Equal(new CounterUsage(RepairCounter, 1, 2), Assert.Single(repair.Counters));

            Assert.True(await usage.TryUseAsync(Subject, Repair, default));
            Assert.False(await usage.TryUseAsync(Subject, Repair, default));
            await tx.CommitAsync(default);
        });

        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            Assert.Contains(new AccountPremiumEntryState((int)ActionService, renewedExpiry.ToUnixTimeSeconds()),
                await account.ReadAsync(default));
            Assert.Equal(new PremiumServiceUsageRow(255, at),
                await counters.ReadAsync(Subject.Character, DrawCounter, default));
            Assert.Equal(new PremiumServiceUsageRow(2, at),
                await counters.ReadAsync(Subject.Character, RepairCounter, default));
            Assert.Equal(ContractDenial.Exhausted, (await usage.ReadActionAsync(Subject, Draw, at, default)).Denial);
            Assert.Equal(ContractDenial.Exhausted, (await usage.ReadActionAsync(Subject, Repair, at, default)).Denial);

            var unused = new ContractSubject(Subject.Account, new(2));
            var beforeExpiry = await usage.ReadActionAsync(unused, Repair, renewedExpiry.AddSeconds(-1), default);
            Assert.Equal(2, beforeExpiry.Available);
            shop.Clock.Advance(renewedExpiry - at);

            await using var tx = scope.Begin();
            var expired = await usage.ReadActionAsync(unused, Repair, renewedExpiry, default);
            Assert.Equal(2, expired.Remaining);
            Assert.Equal(0, expired.Available);
            Assert.Equal(ContractDenial.Inactive, expired.Denial);
            Assert.Null(await usage.DecideAsync(unused, Draw, renewedExpiry, default));
            Assert.False(await usage.TryUseAsync(unused, Draw, default));
            Assert.False(await usage.TryUseAsync(unused, Repair, default));
            await tx.CommitAsync(default);
            Assert.Null(await counters.ReadAsync(unused.Character, DrawCounter, default));
            Assert.Null(await counters.ReadAsync(unused.Character, RepairCounter, default));
        });
    }

    [Fact]
    public async Task Replaying_a_debit_is_rejected_and_rollback_reverts_the_term_and_quota()
    {
        using var shop = CreateShopWithPlugins();
        var account = shop.Services.GetRequiredService<IPremiumServiceDomainService>().For(Subject.Account);
        var usage = shop.Services.GetRequiredService<IPremiumServiceUsageDomainService>();
        var scope = shop.Services.GetRequiredService<DomainTransactionScope>();
        var counters = shop.Services.GetRequiredService<IPremiumServiceUsageTable>();
        var at = shop.Clock.GetUtcNow();

        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            await using (scope.Begin())
            {
                await account.ExtendAsync(ActionService, TimeSpan.FromMinutes(10), default);
                var decision = await usage.DecideAsync(Subject, Repair, at, default);
                Assert.NotNull(decision);
                Assert.Null(await counters.ReadAsync(Subject.Character, RepairCounter, default));

                await usage.ApplyAsync(Subject, Repair, decision, default);
                Assert.Equal(new PremiumServiceUsageRow(1, at),
                    await counters.ReadAsync(Subject.Character, RepairCounter, default));
                await Assert.ThrowsAsync<InvalidOperationException>(
                    async () => await usage.ApplyAsync(Subject, Repair, decision, default));
            }

            Assert.DoesNotContain(await account.ReadAsync(default), entry => entry.PremiumType == (int)ActionService);
            Assert.Null(await counters.ReadAsync(Subject.Character, RepairCounter, default));
        });

        Assert.Equal(0, shop.Scalar("SELECT COUNT(*) FROM domain_events WHERE event_type='usage-quota.changed'"));
    }

    [Fact]
    public async Task Benefit_contribution_is_resolved_once_and_uses_the_query_time()
    {
        using var shop = CreateShopWithPlugins();
        var registry = shop.Services.GetRequiredService<ContractRegistry>();
        Assert.Same(ActionContract, registry.ById[ActionContract.Id]);
        Assert.Same(BenefitContract, registry.ByExpiry[(int)BenefitService]);
        Assert.Single(shop.Services.GetServices<IGameplayBenefitSource<AccountId>>().OfType<TrialQuestDropBenefits>());

        var expiry = await ExtendBenefitAsync(shop);
        var query = shop.Services.GetRequiredService<GameplayBenefitsQuery<AccountId>>();
        var accountScope = GameplayBenefitScope.For(Subject.Account);
        var active = await query.ReadAtAsync(Subject.Account, expiry.AddSeconds(-1), default, accountScope);
        var declaration = Assert.Single(active.Declarations, batch => batch.Source == BenefitSource);
        var entry = Assert.Single(active.Active, item => item.Source == BenefitSource);
        Assert.Equal(accountScope, declaration.Scope);
        Assert.Equal(BenefitKey, entry.Benefit.Key);
        Assert.Single(active.Effects<QuestHelperDropBenefit>());

        var expired = await query.ReadAtAsync(Subject.Account, expiry, default, accountScope);
        Assert.Empty(Assert.Single(expired.Declarations, batch => batch.Source == BenefitSource).Benefits);
        Assert.Empty(expired.Effects<QuestHelperDropBenefit>());
    }

    [Fact]
    public async Task New_container_without_the_plugins_has_no_trial_actions_or_benefit_source()
    {
        using var shop = new ShopFixture();
        var registry = shop.Services.GetRequiredService<ContractRegistry>();
        Assert.False(registry.ById.ContainsKey(ActionContractId));
        Assert.False(registry.ByExpiry.ContainsKey((int)BenefitService));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.Action(Draw));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.Action(Repair));
        Assert.Empty(shop.Services.GetServices<IGameplayBenefitSource<AccountId>>().OfType<TrialQuestDropBenefits>());

        var expiry = await ExtendBenefitAsync(shop);
        var snapshot = await shop.Services.GetRequiredService<GameplayBenefitsQuery<AccountId>>().ReadAtAsync(
            Subject.Account, expiry.AddSeconds(-1), default, GameplayBenefitScope.For(Subject.Account));
        Assert.DoesNotContain(snapshot.Declarations, batch => batch.Source == BenefitSource);
        Assert.Empty(snapshot.Effects<QuestHelperDropBenefit>());
    }

    [Fact]
    public void Composition_registers_each_contribution_once_and_rejects_duplicate_sources()
    {
        var builtIns = PremiumContractsRegistration.BuiltIn.ById.Values;
        var registry = new ContractRegistry([.. builtIns, ActionContract, BenefitContract]);
        var services = new ServiceCollection();
        services.AddPremiumContracts(registry);
        Assert.Same(registry, Assert.Single(services, service => service.ServiceType == typeof(ContractRegistry))
            .ImplementationInstance);
        var source = Assert.Single(services, service => service.ImplementationType == typeof(TrialQuestDropBenefits));
        Assert.Equal(typeof(IGameplayBenefitSource<AccountId>), source.ServiceType);
        Assert.Equal(ServiceLifetime.Singleton, source.Lifetime);

        var duplicate = BenefitContract with { Id = new("plugin-trial-conflict"), Service = (PremiumServiceType)122 };
        Assert.Throws<InvalidOperationException>(() => new ContractRegistry(
            [.. builtIns, ActionContract, BenefitContract, duplicate]));
        var sameSource = BenefitContract with
        {
            Contributions = [ContractContribution.Benefit<AccountId, TrialQuestDropBenefits>(
                Application.PremiumContracts.Features.QuestHelperDropBenefits.Source)]
        };
        Assert.Throws<InvalidOperationException>(() => new ContractRegistry([.. builtIns, sameSource]));
    }

    private static ShopFixture CreateShopWithPlugins()
    {
        var builtIn = PremiumContractsRegistration.BuiltIn;
        var registry = new ContractRegistry([.. builtIn.ById.Values, ActionContract, BenefitContract]);
        return new ShopFixture(services =>
        {
            // The fixture has already composed the built-ins, including their service descriptors.
            services.RemoveAll<ContractRegistry>();
            foreach (var contribution in builtIn.Contributions)
                Assert.True(services.Remove(contribution));
            services.AddPremiumContracts(registry);
        });
    }

    private static async Task<DateTimeOffset> ExtendBenefitAsync(ShopFixture shop)
    {
        var account = shop.Services.GetRequiredService<IPremiumServiceDomainService>().For(Subject.Account);
        var scope = shop.Services.GetRequiredService<DomainTransactionScope>();
        var entry = await TestGameplay.RunAsync(shop.Services, async () =>
        {
            await using var tx = scope.Begin();
            var extended = await account.ExtendAsync(BenefitService, TimeSpan.FromMinutes(10), default);
            await tx.CommitAsync(default);
            return extended;
        });
        return DateTimeOffset.FromUnixTimeSeconds(entry.ExpiresAtUnixSeconds);
    }

    private sealed class TrialQuestDropBenefits(IPremiumServiceDomainService premiums) : IGameplayBenefitSource<AccountId>
    {
        public async ValueTask<GameplayBenefitBatch> DescribeAsync(AccountId account, DateTimeOffset at, CancellationToken ct)
        {
            var terms = await premiums.For(account).ReadAtAsync(at, ct);
            return new(BenefitSource, GameplayBenefitScope.For(account),
                ContractTermRuleService.IsActive(terms, BenefitService, at)
                    ? [new(BenefitKey, "Trial quest material bonus", 0, new QuestHelperDropBenefit())]
                    : []);
        }
    }
}
