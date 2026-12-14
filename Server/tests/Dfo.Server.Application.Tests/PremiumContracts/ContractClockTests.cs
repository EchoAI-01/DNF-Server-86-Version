using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Application.Tests.Characters;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.PremiumContracts;

public sealed class ContractClockTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Account_operations_use_the_clock_after_reading_the_term(bool renew)
    {
        var time = new AdvanceableTimeProvider(DateTimeOffset.FromUnixTimeSeconds(99));
        var table = new CrossingRead(time);
        await using var f = new LearningFixture(configure: services =>
            services.AddSingleton<TimeProvider>(time).AddSingleton<IAccountPremiumTable>(table));
        var account = f.Services.GetRequiredService<IPremiumServiceDomainService>().For(new(1));
        if (!renew)
        {
            Assert.False(await account.IsActiveAsync(PremiumServiceType.ExpertSkillContract, default));
            return;
        }
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            var change = await account.ExtendAsync(PremiumServiceType.ExpertSkillContract, TimeSpan.FromMinutes(1), default);
            Assert.Equal(161, change.ExpiresAtUnixSeconds);
            await tx.CommitAsync(default);
        });
    }

    [Fact]
    public async Task Immediate_quota_use_checks_expiry_after_the_account_read()
    {
        var time = new AdvanceableTimeProvider(DateTimeOffset.FromUnixTimeSeconds(99));
        await using var f = new LearningFixture(configure: services =>
            services.AddSingleton<TimeProvider>(time).AddSingleton<IAccountPremiumTable>(new CrossingRead(time)));
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            var usage = f.Services.GetRequiredService<IPremiumServiceUsageDomainService>();
            Assert.False(await usage.TryUseAsync(new(new(1), new(1)),
                Application.PremiumContracts.Features.AutoRepairContract.Use, default));
        });
    }

    private sealed class CrossingRead(AdvanceableTimeProvider time) : IAccountPremiumTable
    {
        public ValueTask<IReadOnlyList<AccountPremiumRow>> ReadAsync(AccountId accountId, CancellationToken ct)
        {
            time.Advance(TimeSpan.FromSeconds(2));
            return ValueTask.FromResult<IReadOnlyList<AccountPremiumRow>>([new(27, 100), new(586, 100)]);
        }

        public ValueTask<int> UpsertExpiryAsync(AccountId accountId, int type, long expiry, CancellationToken ct) =>
            ValueTask.FromResult(1);
    }
}
