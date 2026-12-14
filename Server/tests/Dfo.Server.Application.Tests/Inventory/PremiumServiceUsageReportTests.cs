using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Microsoft.Extensions.DependencyInjection;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class PremiumServiceUsageReportTests
{
    [Fact]
    public async Task Snapshot_uses_the_original_game_day_when_the_account_read_crosses_reset()
    {
        var clock = new AdvanceableTimeProvider(new DateTimeOffset(2026, 9, 8, 12, 0, 0, TimeSpan.Zero));
        var premiums = new CrossingPremiumRead();
        using var shop = new ShopFixture(services =>
            services.AddSingleton<TimeProvider>(clock).AddSingleton<IAccountPremiumTable>(premiums));
        var daily = shop.Services.GetRequiredService<IDailyResetRuleService>();
        var beforeReset = daily.PeriodStart(clock.GetUtcNow()).AddDays(1).AddSeconds(-1);
        clock.Advance(beforeReset - clock.GetUtcNow());
        shop.Sql($"""
            INSERT INTO character_daily_counters(character_id,counter_key,period,value,last_consumed_at)
            VALUES(1,'premium_free_weakness_used',NULL,1,{beforeReset.ToUnixTimeMilliseconds()})
            """);
        premiums.AfterRead = () => clock.Advance(TimeSpan.FromSeconds(2));

        var snapshot = await TimerDomainTestDriver.PremiumAsync(shop.Services, shop.Session);

        Assert.False(daily.IsCurrentPeriod(beforeReset, clock.GetUtcNow()));
        Assert.Equal(beforeReset, snapshot.PreparedAt);
        Assert.Equal(1, Assert.Single(snapshot.Usage, slot => slot.SlotIndex == 5).UsedCount);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(4, false)]
    public async Task Reports_refresh_authoritative_entitlements_without_spending_or_creating_daily_usage(ushort slot, bool subscribed)
    {
        using var shop = new ShopFixture();
        if (subscribed)
            shop.Sql("INSERT INTO account_premiums(account_id,premium_type,end_time) VALUES(1,584,4000000000)");
        var commands = shop.Services.GetRequiredService<ICommandBus>();
        var before = await Dfo.Server.Application.Tests.Support.TimerDomainTestDriver.PremiumAsync(shop.Services, shop.Session);
        for(var attempt=0;attempt<2;attempt++)
            await EffectRequestTransport.SendRaw(shop,new(1,0x36F,0,7),[1,0,(byte)slot,0,..new byte[72]]);
        Assert.Equal(2, shop.Sender.Messages.Count);
        Assert.All(shop.Sender.Messages, message => Assert.Equal("PremiumServiceStateMessage", message.GetType().Name));
        var after = await Dfo.Server.Application.Tests.Support.TimerDomainTestDriver.PremiumAsync(shop.Services, shop.Session);
        Assert.Equal(before.Usage, after.Usage);
        Assert.DoesNotContain(after.Usage, item => item.SlotIndex == 4 && item.UsedCount != 0);
        Assert.Equal(0, shop.Scalar("SELECT COUNT(*) FROM character_daily_counters"));
        Assert.Equal(subscribed ? 1 : 0, shop.Scalar("SELECT COUNT(*) FROM account_premiums"));
        Assert.Equal(100000, shop.Gold);
    }

    private sealed class CrossingPremiumRead : IAccountPremiumTable
    {
        public Action? AfterRead { get; set; }

        public ValueTask<IReadOnlyList<AccountPremiumRow>> ReadAsync(AccountId accountId, CancellationToken token)
        {
            AfterRead?.Invoke();
            return ValueTask.FromResult<IReadOnlyList<AccountPremiumRow>>([]);
        }

        public ValueTask<int> UpsertExpiryAsync(AccountId accountId, int type, long expiry, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
