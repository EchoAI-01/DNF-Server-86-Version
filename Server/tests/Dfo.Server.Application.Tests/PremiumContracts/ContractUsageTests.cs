using System.Reflection;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.PremiumContracts;
using Dfo.Server.Application.PremiumContracts;
using Dfo.Server.Application.PremiumContracts.Features;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.PremiumContracts;

[Trait("Category", "Unit")]
public sealed class ContractUsageTests
{
    private static readonly ContractSubject Subject = new(new(1), new(1));
    private static readonly ContractActionKey Action = AutoRepairContract.Use;
    private const string QuotaEvents = "SELECT COUNT(*) FROM domain_events WHERE event_type='usage-quota.changed'";

    [Fact]
    public async Task Auto_repair_reads_remaining_exhaustion_reset_and_expiry_at_the_requested_time()
    {
        using var shop = new ShopFixture();
        var at = shop.Clock.GetUtcNow();
        var expiry = at.AddDays(2);
        GrantAutoRepair(shop, expiry);
        shop.Sql($"""
            INSERT INTO character_daily_counters(character_id,counter_key,value,last_consumed_at)
            VALUES(1,'{AutoRepairContract.Counter}',5,{at.ToUnixTimeMilliseconds()});
            """);
        var usage = shop.Services.GetRequiredService<IPremiumServiceUsageDomainService>();
        var scope = shop.Services.GetRequiredService<DomainTransactionScope>();
        var counters = shop.Services.GetRequiredService<IPremiumServiceUsageTable>();

        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var view = await usage.ReadActionAsync(Subject, Action, at, default);
            Assert.True(view.Active);
            Assert.Equal(1, view.Remaining);
            Assert.Equal(1, view.Available);
            Assert.Equal(ContractDenial.None, view.Denial);
            Assert.Equal(new CounterUsage(AutoRepairContract.Counter, 5, 6), Assert.Single(view.Counters));

            await using (var tx = scope.Begin())
            {
                var decision = await usage.DecideAsync(Subject, Action, at, default);
                Assert.NotNull(decision);
                Assert.Equal(new PremiumServiceUsageRow(5, at),
                    await counters.ReadAsync(Subject.Character, AutoRepairContract.Counter, default));
                await usage.ApplyAsync(Subject, Action, decision, default);
                await tx.CommitAsync(default);
            }

            var exhausted = await usage.ReadActionAsync(Subject, Action, at, default);
            Assert.True(exhausted.Active);
            Assert.Equal(0, exhausted.Remaining);
            Assert.Equal(0, exhausted.Available);
            Assert.Equal(ContractDenial.Exhausted, exhausted.Denial);
            Assert.Null(await usage.DecideAsync(Subject, Action, at, default));

            var otherCharacter = await usage.ReadActionAsync(new(Subject.Account, new(2)), Action, at, default);
            Assert.True(otherCharacter.Active);
            Assert.Equal(6, otherCharacter.Available);

            var nextDay = await usage.ReadActionAsync(Subject, Action, at.AddDays(1), default);
            Assert.True(nextDay.Active);
            Assert.Equal(6, nextDay.Remaining);
            Assert.Equal(ContractDenial.None, nextDay.Denial);

            var expired = await usage.ReadActionAsync(Subject, Action, expiry, default);
            Assert.False(expired.Active);
            Assert.Equal(0, expired.Available);
            Assert.Equal(ContractDenial.Inactive, expired.Denial);
            Assert.Null(await usage.DecideAsync(Subject, Action, expiry, default));
            Assert.Equal(new PremiumServiceUsageRow(6, at),
                await counters.ReadAsync(Subject.Character, AutoRepairContract.Counter, default));
        });
        Assert.Equal(1, shop.Scalar(QuotaEvents));
    }

    [Fact]
    public async Task Auto_repair_apply_requires_a_write_transaction_and_rolls_back_with_it()
    {
        using var shop = new ShopFixture();
        var at = shop.Clock.GetUtcNow();
        GrantAutoRepair(shop, at.AddDays(1));
        var usage = shop.Services.GetRequiredService<IPremiumServiceUsageDomainService>();
        var scope = shop.Services.GetRequiredService<DomainTransactionScope>();
        var counters = shop.Services.GetRequiredService<IPremiumServiceUsageTable>();

        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var preview = await usage.DecideAsync(Subject, Action, at, default);
            Assert.NotNull(preview);
            await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await usage.ApplyAsync(Subject, Action, preview, default));
            await using (var tx = scope.Begin(readOnly: true))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(
                    async () => await usage.ApplyAsync(Subject, Action, preview, default));
            }
            Assert.Null(await counters.ReadAsync(Subject.Character, AutoRepairContract.Counter, default));

            await using (var tx = scope.Begin())
            {
                var decision = await usage.DecideAsync(Subject, Action, at, default);
                Assert.NotNull(decision);
                await usage.ApplyAsync(Subject, Action, decision, default);
                Assert.Equal(new PremiumServiceUsageRow(1, at),
                    await counters.ReadAsync(Subject.Character, AutoRepairContract.Counter, default));
            }
            Assert.Null(await counters.ReadAsync(Subject.Character, AutoRepairContract.Counter, default));
        });
        Assert.Equal(0, shop.Scalar(QuotaEvents));
    }

    [Fact]
    public async Task Auto_repair_decision_rejects_replacing_the_account_character_or_action()
    {
        using var shop = new ShopFixture();
        var at = shop.Clock.GetUtcNow();
        var expiry = at.AddDays(1).ToUnixTimeSeconds();
        GrantAutoRepair(shop, at.AddDays(1));
        shop.Sql($"""
            INSERT INTO accounts(account_id,m_id) VALUES(2,'other');
            INSERT INTO account_premiums(account_id,premium_type,end_time)
            VALUES(2,{(int)PremiumServiceType.AutoRepair},{expiry}),(1,{(int)PremiumServiceType.FreeGoldCard},{expiry});
            """);
        var usage = shop.Services.GetRequiredService<IPremiumServiceUsageDomainService>();
        var scope = shop.Services.GetRequiredService<DomainTransactionScope>();

        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            await using var tx = scope.Begin();
            var decision = await usage.DecideAsync(Subject, Action, at, default);
            Assert.NotNull(decision);
            await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await usage.ApplyAsync(new(new(2), Subject.Character), Action, decision, default));
            await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await usage.ApplyAsync(new(Subject.Account, new(2)), Action, decision, default));
            await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await usage.ApplyAsync(Subject, FreeGoldCardContract.Use, decision, default));
            await tx.CommitAsync(default);
        });
        Assert.Equal(0, shop.Scalar("SELECT COUNT(*) FROM character_daily_counters"));
        Assert.Equal(0, shop.Scalar(QuotaEvents));
    }

    [Fact]
    public async Task Auto_repair_rejects_a_replayed_decision_and_a_separate_decision_with_the_old_count()
    {
        using var shop = new ShopFixture();
        var at = shop.Clock.GetUtcNow();
        GrantAutoRepair(shop, at.AddDays(1));
        var usage = shop.Services.GetRequiredService<IPremiumServiceUsageDomainService>();
        var scope = shop.Services.GetRequiredService<DomainTransactionScope>();
        var counters = shop.Services.GetRequiredService<IPremiumServiceUsageTable>();

        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            await using var tx = scope.Begin();
            var stale = await usage.DecideAsync(Subject, Action, at.AddSeconds(-1), default);
            var decision = await usage.DecideAsync(Subject, Action, at, default);
            Assert.NotNull(stale);
            Assert.NotNull(decision);
            await usage.ApplyAsync(Subject, Action, decision, default);
            Assert.Null(await usage.DecideAsync(Subject, Action, at.AddDays(-1), default));
            await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await usage.ApplyAsync(Subject, Action, decision, default));
            await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await usage.ApplyAsync(Subject, Action, stale, default));
            await tx.CommitAsync(default);
            Assert.Equal(new PremiumServiceUsageRow(1, at),
                await counters.ReadAsync(Subject.Character, AutoRepairContract.Counter, default));
        });
        Assert.Equal(1, shop.Scalar(QuotaEvents));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Renewal_batches_distinct_actions_and_rejects_foreign_writes_before_any_update(bool foreign)
    {
        const PremiumServiceType service = (PremiumServiceType)120;
        ContractAction Reset(string name) => new(new(name), [new(name, _ => 3)],
            OnPurchase: (_, facts) => [new(foreign && name == "second" ? AutoRepairContract.Counter : name,
                facts.Single().Row, 0)]);
        var registry = new ContractRegistry([.. PremiumContractsRegistration.BuiltIn.ById.Values,
            new(new("trial"), service, Actions: [Reset("first"), Reset("second")])]);
        using var shop = new ShopFixture(services => services.AddSingleton(registry));
        var usage = shop.Services.GetRequiredService<IPremiumServiceUsageDomainService>();
        var scope = shop.Services.GetRequiredService<DomainTransactionScope>();
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            await using var tx = scope.Begin();
            if (foreign)
                await Assert.ThrowsAsync<InvalidOperationException>(
                    async () => await usage.OnPurchasedAsync(Subject, [service], default));
            else
                await usage.OnPurchasedAsync(Subject, [service, service], default);
            await tx.CommitAsync(default);
        });
        Assert.Equal(foreign ? 0 : 2, shop.Scalar("SELECT COUNT(*) FROM character_daily_counters"));
        Assert.Equal(foreign ? 0 : 1, shop.Scalar(QuotaEvents));
    }

    [Fact]
    public async Task Double_pot_uses_the_registered_rule_service_for_both_limits_and_renewal()
    {
        var rules = DispatchProxy.Create<IPremiumServiceRuleService, DoublePotRulesProbe>();
        using var shop = new ShopFixture(services => services.AddSingleton(rules));
        var at = shop.Clock.GetUtcNow();
        shop.Sql($"""
            INSERT INTO character_daily_counters(character_id,counter_key,value,last_consumed_at)
            VALUES(1,'{DoublePotContract.Counter}',2,{at.ToUnixTimeMilliseconds()}),
                  (1,'{DoublePotContract.TotalCounter}',9,{at.ToUnixTimeMilliseconds()});
            """);
        var usage = shop.Services.GetRequiredService<IPremiumServiceUsageDomainService>();
        var scope = shop.Services.GetRequiredService<DomainTransactionScope>();
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            await using var tx = scope.Begin();
            await usage.OnPurchasedAsync(Subject, [PremiumServiceType.DoublePot], default);
            var view = await usage.ReadActionAsync(Subject, DoublePotContract.Use, at, default);
            Assert.Contains(new CounterUsage(DoublePotContract.TotalCounter, 9, 17), view.Counters);
            Assert.Contains(new CounterUsage(DoublePotContract.Counter, 3, 5), view.Counters);
            await tx.CommitAsync(default);
        });
    }

    public class DoublePotRulesProbe : DispatchProxy
    {
        protected override object Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "get_" + nameof(IPremiumServiceRuleService.DoublePotDailyLimit) => 5,
            "get_" + nameof(IPremiumServiceRuleService.DoublePotTotalDailyLimit) => 17,
            nameof(IPremiumServiceRuleService.DoublePotRenewedUsage) when args is [9] => 3,
            _ => throw new NotSupportedException(targetMethod?.Name)
        };
    }

    private static void GrantAutoRepair(ShopFixture shop, DateTimeOffset expiry) =>
        shop.Sql($"""
            INSERT INTO account_premiums(account_id,premium_type,end_time)
            VALUES(1,{(int)PremiumServiceType.AutoRepair},{expiry.ToUnixTimeSeconds()});
            """);
}
