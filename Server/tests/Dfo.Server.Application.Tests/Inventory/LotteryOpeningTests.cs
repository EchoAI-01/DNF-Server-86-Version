using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Inventory;
using System.Buffers.Binary;
using Dfo.Server.Protocol.Game.CeraShopPurchase;
using Dfo.Server.Protocol.Game.LotteryOpening;
using Dfo.Server.Protocol.Game.QuestProgress;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class LotteryOpeningTests
{
    private sealed class Fixed(Func<int, OpeningReward>? roll = null) : ILotteryRuleService
    {
        public int Calls;
        public ILotteryDefinitionCache? Cache;
        public void RequireDeclared(int id) => _ = Cache!.GetRequired(id);
        public Action? BeforeRoll;
        public OpeningReward Roll(int id)
        {
            Calls++;
            BeforeRoll?.Invoke();
            if (roll is not null) return roll(id);
            return new(id switch { 7110 => 20002, 7120 => 10402, 7150 => 31353, _ => throw new InvalidOperationException() }, 1);
        }
        public System.Collections.Immutable.ImmutableArray<OpeningRoomRequirement> RoomBeforeDrawing(bool quickBarFull, int potCount) =>
            new Dfo.Server.Application.Inventory.LotteryRuleService(Cache!, new Dfo.Server.Application.Inventory.LotteryRandomSource()).RoomBeforeDrawing(quickBarFull, potCount);
    }
    private static CeraShopFixture Fixture(Fixed? selector = null, Action<IServiceCollection>? configure = null, bool questProtocol = false)
    {
        var shop = new CeraShopFixture(questProtocol: questProtocol, useArchive: true,
            configure: s => { var fixedRules = selector ?? new Fixed(); s.AddSingleton<ILotteryRuleService>(p => { fixedRules.Cache = p.GetRequiredService<ILotteryDefinitionCache>(); return fixedRules; }); configure?.Invoke(s); });
        shop.Host.Services.GetRequiredService<ILotteryDefinitionCache>().InitializeAsync().GetAwaiter().GetResult();
        return shop;
    }
    internal static CeraShopFixture ProtocolFixture(Action<IServiceCollection> configure) => ProtocolOpeningFixture.Create(configure);
    private static Task<LotteryOpeningResult> Command(CeraShopFixture shop, ushort mode = 0, int slot = 65) =>
        OpeningDomainTestDriver.Lottery(shop.Host, shop.Host.Session, slot, mode);

    private static ValueTask Network(CeraShopFixture shop, ushort sequence, ushort mode = 0, short slot = 65) =>
        EffectRequestTransport.Send(shop.Host, new LotteryOpeningRequest(new(1, 0x001B, 0, sequence), mode, slot));

    [Dfo.Server.Testing.PvfTheory]
    [InlineData(7110, 20002)]
    [InlineData(7120, 10402)]
    [InlineData(7150, 31353)]
    public async Task Ordinary_request_commits_one_reward_and_fresh_request_opens_next_pot(int pot, int reward)
    {
        var selector = new Fixed(); using var shop = Fixture(selector); await shop.Host.Seed(65, pot, 3);
        await Network(shop, 10);
        var result = Assert.Single(shop.Host.Sender.Messages.OfType<LotteryOpeningResponse>()).Result!;
        Assert.Equal(reward, Assert.Single(result.Receipt.Rewards).ItemId);
        Assert.Equal(2, shop.Host.Count(pot)); Assert.Equal(1, shop.Host.Count(reward));
        await Network(shop, 10); Assert.Equal(1, selector.Calls);
        Assert.Single(shop.Host.Sender.Batches, EffectRequestTransport.IsStateReplay);
        Assert.Equal(3, Assert.Single(shop.Host.Sender.Batches, batch => batch.Messages.Any(message => message is LotteryOpeningResponse)).Messages.Length);
        await Network(shop, 11); Assert.Equal(2, selector.Calls);
        Assert.Equal(1, shop.Host.Count(pot)); Assert.Equal(2, shop.Host.Count(reward));
        Assert.Equal(100000, shop.Host.Gold);
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Unsupported_mode_or_missing_source_does_not_consume()
    {
        using var shop = Fixture(); await shop.Host.Seed(65, 7110, 3);
        await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop, mode: 1));
        await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop, slot: 66));
        Assert.Equal(3, shop.Host.Count(7110));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Failure_rolls_back_and_same_sequence_can_retry()
    {
        using var shop = Fixture(); await shop.Host.Seed(65, 7110, 3);
        shop.Host.Sql("CREATE TRIGGER reject_reward BEFORE INSERT ON items BEGIN SELECT RAISE(ABORT,'reward blocked'); END");
        await Assert.ThrowsAnyAsync<Exception>(() => Command(shop));
        Assert.Equal(3, shop.Host.Count(7110)); Assert.Equal(0, shop.Host.Count(20002));
        shop.Host.Sql("DROP TRIGGER reject_reward"); await Command(shop);
        Assert.Equal(2, shop.Host.Count(7110));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Full_equipment_band_refuses_without_consuming_pot()
    {
        using var shop = Fixture(); await shop.Host.Seed(65, 7110, 3);
        for (var slot = 9; slot <= 64; slot++) await shop.Host.Seed(slot, 20002, 1, 1);
        await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop));
        Assert.Equal(3, shop.Host.Count(7110));
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM mailbox_messages"));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Handler_sends_full_native_result_before_absolute_inventory()
    {
        using var shop = Fixture(); await shop.Host.Seed(65, 7110, 1);
        await Network(shop, 10);
        var result = Assert.IsType<LotteryOpeningResponse>(shop.Host.Sender.Messages[0]);
        Assert.NotNull(result.Result); Assert.Equal(0, shop.Host.Count(7110));
        var frame = shop.Encode(result);
        Assert.Equal(77, frame.Length); // 15-byte frame + 62-byte A21 success body.
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(15 + 37)));
        Assert.Equal(8, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(15 + 45)));
        Assert.All(frame.Skip(15 + 57), value => Assert.Equal((byte)0, value));
        await Network(shop, 10);
        Assert.Single(shop.Host.Sender.Messages.OfType<LotteryOpeningResponse>());
        Assert.Single(shop.Host.Sender.Batches, EffectRequestTransport.IsStateReplay);
        Assert.Equal(4, Assert.Single(shop.Host.Sender.Batches, batch => batch.Messages.Any(message => message is LotteryOpeningResponse)).Messages.Length);
        Assert.Equal(1, shop.Host.Count(20002));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Concurrent_same_sequence_grants_only_once()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var selector = new Fixed { BeforeRoll = () => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException(); } };
        using var shop = Fixture(selector); await shop.Host.Seed(65, 7110, 3);
        var first = Task.Run(async () => await Network(shop, 10)); Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        var duplicate = Network(shop, 10).AsTask();
        try { Assert.False(duplicate.IsCompleted); Assert.Equal(1, selector.Calls); Assert.Equal(3, shop.Host.Count(7110)); }
        finally { release.Set(); }
        await Task.WhenAll(first, duplicate);
        Assert.Equal(2, shop.Host.Count(7110)); Assert.Equal(1, shop.Host.Count(20002));
        Assert.Equal(1, selector.Calls); Assert.Single(shop.Host.Sender.Batches, EffectRequestTransport.IsStateReplay);
        Assert.Equal(3, Assert.Single(shop.Host.Sender.Batches, batch => batch.Messages.Any(message => message is LotteryOpeningResponse)).Messages.Length);
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Gold_and_pot_roll_back_together_and_insufficient_gold_is_rejected()
    {
        using var shop = new CeraShopFixture(useArchive: true, configure: services =>
        {
            services.AddSingleton<ILotteryRuleService>(provider => new Fixed { Cache = provider.GetRequiredService<ILotteryDefinitionCache>() });
            var source = services.Last(x => x.ServiceType == typeof(IPackageOpeningDefinitionSource));
            services.AddSingleton<IPackageOpeningDefinitionSource>(provider => new CostSource(
                (IPackageOpeningDefinitionSource)(source.ImplementationInstance
                    ?? source.ImplementationFactory?.Invoke(provider)
                    ?? ActivatorUtilities.CreateInstance(provider, source.ImplementationType!))));
        });
        await shop.Host.Services.GetRequiredService<ILotteryDefinitionCache>().InitializeAsync();
        await shop.Host.Seed(65, 7110, 3);
        shop.Host.Sql("CREATE TRIGGER reject_reward BEFORE INSERT ON items BEGIN SELECT RAISE(ABORT,'reward blocked'); END");
        await Assert.ThrowsAnyAsync<Exception>(() => Command(shop));
        Assert.Equal(100000, shop.Host.Gold); Assert.Equal(3, shop.Host.Count(7110));
        shop.Host.Sql("DROP TRIGGER reject_reward"); await Command(shop);
        Assert.Equal(40000, shop.Host.Gold); Assert.Equal(2, shop.Host.Count(7110));
        await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop));
        Assert.Equal(40000, shop.Host.Gold);
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Source_id_outside_pot_cache_throws_without_consumption()
    {
        using var shop = Fixture();
        await shop.Host.Seed(65, 201, 3);
        var error = await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop));
        Assert.Contains("201", error.Message);
        Assert.Contains("cache", error.Message);
        Assert.Equal(3, shop.Host.Count(201));
        Assert.Equal(100000, shop.Host.Gold);
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Production_selector_opens_without_fixed_configuration()
    {
        using var shop = new CeraShopFixture(useArchive: true); await shop.Host.Seed(65, 7110, 1);
        await shop.Host.Services.GetRequiredService<ILotteryDefinitionCache>().InitializeAsync();
        var result = await Command(shop);
        var reward = Assert.Single(result.Receipt.Rewards);
        Assert.Contains(shop.Host.Services.GetRequiredService<ILotteryDefinitionCache>().GetRequired(7110).Pools[0].Choices,
            row => row.Weight > 0 && row.Reward.ItemId == reward.ItemId);
        Assert.Equal(0, shop.Host.Count(7110));
    }
    private static void Subscribe(CeraShopFixture shop) =>
        shop.Host.Sql("INSERT INTO account_premiums(account_id,premium_type,end_time) VALUES(1,581,4000000000)");
    private static int Used(CeraShopFixture shop, int character = 1) => shop.Host.Scalar(
        $"SELECT COALESCE(MAX(value),0) FROM character_daily_counters WHERE character_id={character} AND counter_key='lottery_double_reward_used'");

    [Dfo.Server.Testing.PvfFact]
    public async Task Double_draws_once_grants_two_distinct_instances_and_commits_before_native_reply_and_snapshot()
    {
        var selector = new Fixed(); using var shop = Fixture(selector); Subscribe(shop);
        await shop.Host.Seed(65, 7110, 3);
        shop.Host.Sender.BeforeSend = () => { Assert.Equal(1, Used(shop)); Assert.Equal(2, shop.Host.Count(20002)); };
        await Network(shop, 0, 1);
        var response = Assert.IsType<LotteryOpeningResponse>(shop.Host.Sender.Messages[0]);
        var receipt = response.Result!.Receipt;
        Assert.Equal(2, receipt.Rewards.Length);
        Assert.Equal(2, receipt.Rewards.Select(x => x.Slot).Distinct().Count());
        var cores = receipt.Updates.Where(x => x.Core.ItemId == 20002).ToArray();
        Assert.Equal(2, cores.Select(x => x.Core.ToCore().Value).Distinct().Count());
        Assert.Equal(1, selector.Calls); Assert.Equal(2, shop.Host.Count(7110));
        var native = shop.Encode(response);
        Assert.Equal(77, native.Length);
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(native.AsSpan(24)));
        var snapshot = shop.Encode(shop.Host.Sender.Messages.Last());
        Assert.Equal(92, snapshot.Length);
        Assert.Equal(1, snapshot[15 + 3 + 10 + 9]);
        await Network(shop, 0, 1);
        Assert.Single(shop.Host.Sender.Messages.OfType<LotteryOpeningResponse>());
        Assert.Single(shop.Host.Sender.Batches, EffectRequestTransport.IsStateReplay);
        Assert.Equal(4, Assert.Single(shop.Host.Sender.Batches, batch => batch.Messages.Any(message => message is LotteryOpeningResponse)).Messages.Length);
        Assert.Equal(1, Used(shop));
        Assert.Equal(1, TotalUsed(shop));
        Assert.Equal(2, shop.Host.Count(7110));
        Assert.Equal(2, shop.Host.Count(20002));
        Assert.Equal(1, selector.Calls);
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Eighth_double_succeeds_ninth_stops_with_73_then_next_business_day_resets()
    {
        using var shop = Fixture(); Subscribe(shop); await shop.Host.Seed(65, 7110, 10);
        for (ushort seq = 1; seq <= 8; seq++) await Command(shop, mode: 1);
        await Network(shop, 0, 1);
        var response = Assert.IsType<LotteryOpeningResponse>(shop.Host.Sender.Messages.Last());
        Assert.Equal(new byte[] { 0, 0x73 }, shop.Encode(response).Skip(15));
        Assert.Equal(8, Used(shop)); Assert.Equal(2, shop.Host.Count(7110)); Assert.Equal(16, shop.Host.Count(20002));
        shop.Host.Clock.Advance(TimeSpan.FromDays(1));
        await Command(shop, mode: 1); Assert.Equal(1, Used(shop));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task One_free_slot_rejects_double_and_rolls_back_pot_gold_and_quota()
    {
        using var shop = Fixture(); Subscribe(shop); await shop.Host.Seed(65, 7110, 2);
        for (var slot = 9; slot < 40; slot++) await shop.Host.Seed(slot, 20002, 1, 1);
        var error = await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop, mode: 1));
        Assert.Equal(OpeningRejection.NoRoom, error.Reason);
        Assert.Equal(0, Used(shop)); Assert.Equal(2, shop.Host.Count(7110)); Assert.Equal(100000, shop.Host.Gold);
        await Command(shop, mode: 0); Assert.Equal(1, shop.Host.Count(7110));
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM mailbox_messages"));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Full_double_reward_rejects_without_consuming_source_or_quota()
    {
        var selector = new Fixed(); using var shop = Fixture(selector); Subscribe(shop);
        await shop.Host.Seed(65, 7110, 3);
        for (var slot = 9; slot <= 64; slot++) await shop.Host.Seed(slot, 20002, 1, 1);
        var error = await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop, mode: 1));
        Assert.Equal(OpeningRejection.NoRoom, error.Reason);
        Assert.Equal(0, Used(shop)); Assert.Equal(3, shop.Host.Count(7110));
        Assert.Equal(100000, shop.Host.Gold);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM mailbox_messages"));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Storage_failure_rolls_back_double_quota_and_retry_does_not_duplicate_rewards()
    {
        using var shop = Fixture(); Subscribe(shop); await shop.Host.Seed(65, 7110, 3);
        shop.Host.Sql("CREATE TRIGGER reject_reward BEFORE INSERT ON items BEGIN SELECT RAISE(ABORT,'reward blocked'); END");
        await Assert.ThrowsAnyAsync<Exception>(() => Command(shop, mode: 1));
        Assert.Equal(0, Used(shop)); Assert.Equal(3, shop.Host.Count(7110));
        shop.Host.Sql("DROP TRIGGER reject_reward"); await Command(shop, mode: 1);
        Assert.Equal(1, Used(shop)); Assert.Equal(2, shop.Host.Count(20002));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Subscription_at_its_expiry_second_and_ineligible_pot_do_not_consume()
    {
        using var shop = Fixture(); Subscribe(shop); await shop.Host.Seed(65, 7110, 3);
        var now = shop.Host.Clock.GetUtcNow().ToUnixTimeSeconds();
        shop.Host.Sql($"UPDATE account_premiums SET end_time={now}");
        var expired = await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop, mode: 1));
        Assert.Equal(OpeningRejection.PremiumUnavailable, expired.Reason);
        shop.Host.Sql("UPDATE account_premiums SET end_time=4000000000");
        var rules = shop.Host.Services.GetRequiredService<Dfo.Server.Abstractions.Accounts.IPremiumServiceRuleService>();
        Assert.Equal(8, rules.DoublePotDailyLimit);
        Assert.True(rules.SupportsDoublePot(7110)); Assert.True(rules.SupportsDoublePot(7120)); Assert.True(rules.SupportsDoublePot(7150));
        var other = 10087911;
        Assert.False(rules.SupportsDoublePot(other));
        await shop.Host.Seed(66, other, 1);
        await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop, mode: 1, slot: 66));
        Assert.Equal(0, Used(shop)); Assert.Equal(0, TotalUsed(shop));
        Assert.Equal(1, shop.Host.Count(other)); Assert.Equal(3, shop.Host.Count(7110));
    }

    private static int TotalUsed(CeraShopFixture shop, int character = 1) => shop.Host.Scalar(
        $"SELECT COALESCE(MAX(value),0) FROM character_daily_counters WHERE character_id={character} AND counter_key='lottery_double_reward_total_used'");

    private static void SeedUsage(CeraShopFixture shop, int total, int round = 8, int character = 1)
    {
        var timestamp = shop.Host.Clock.GetUtcNow().ToUnixTimeMilliseconds();
        shop.Host.Sql($"INSERT INTO character_daily_counters(character_id,counter_key,value,last_consumed_at) VALUES({character},'lottery_double_reward_used',{round},{timestamp}),({character},'lottery_double_reward_total_used',{total},{timestamp})");
    }

    [Dfo.Server.Testing.PvfTheory]
    [InlineData(0, 0)]
    [InlineData(8, 0)]
    [InlineData(22, 0)]
    [InlineData(24, 2)]
    [InlineData(29, 7)]
    [InlineData(30, 8)]
    [InlineData(31, 8)]
    public async Task Purchase_recalculates_round_projection_without_erasing_total(int total, int projected)
    {
        using var shop = Fixture(); Subscribe(shop); SeedUsage(shop, total);
        var result = await shop.Buy(CeraShopTestContent.Entry(100539));
        Assert.NotNull(result.Receipt);
        Assert.Equal(projected, Used(shop)); Assert.Equal(total, TotalUsed(shop));
        Assert.Equal(projected, result.Receipt!.PremiumUsageSlots.Single(x => x.SlotIndex == 1).UsedCount);
        await shop.Buy(CeraShopTestContent.Entry(100539));
        Assert.Equal(projected, Used(shop)); Assert.Equal(total, TotalUsed(shop));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Renewal_only_recalculates_the_buyers_round_on_a_shared_account()
    {
        using var shop = Fixture();
        Subscribe(shop);
        SeedUsage(shop, total: 24);
        SeedUsage(shop, total: 8, character: 2);
        await shop.Host.Seed(65, 7110, 1);

        var renewed = await shop.Buy(CeraShopTestContent.Entry(100539));
        Assert.NotNull(renewed.Receipt);
        Assert.Equal(2, Assert.Single(renewed.Receipt.PremiumUsageSlots, slot => slot.SlotIndex == 1).UsedCount);
        await Command(shop, mode: 1);
        Assert.Equal(3, Used(shop));
        Assert.Equal(25, TotalUsed(shop));

        shop.Host.Select(2);
        await shop.Host.Seed(65, 7110, 1);
        var rejected = await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop, mode: 1));
        Assert.Equal(OpeningRejection.PremiumUnavailable, rejected.Reason);
        Assert.Equal(1, shop.Host.Count(7110));
        Assert.Equal(0, shop.Host.Count(20002));
        Assert.Equal(8, Used(shop, character: 2));
        Assert.Equal(8, TotalUsed(shop, character: 2));
        Assert.Equal(3, Used(shop));
        Assert.Equal(25, TotalUsed(shop));
    }

    [Fact]
    public async Task Each_self_purchase_recalculates_both_counters_once_with_duplicate_entries_and_sequence()
    {
        const int product = 100539;
        const int price = 1_000;
        const int days = 7;
        using var shop = new CeraShopFixture();
        shop.Content.Products[product] = new(product, 2682006, 1, "[selectable character premium]",
            new(0, 0, price, 0, []), true, false, false, [], "fixture", ServiceSlot: 1, ServiceDays: days);
        var expiry = shop.Host.Clock.GetUtcNow().AddDays(1);
        shop.Host.Sql($"INSERT INTO account_premiums(account_id,premium_type,end_time) VALUES(1,581,{expiry.ToUnixTimeSeconds()})");
        SeedUsage(shop, total: 24);
        shop.Host.Sql("""
            CREATE TABLE renewal_writes(counter_key TEXT NOT NULL);
            CREATE TRIGGER record_renewal_write AFTER UPDATE ON character_daily_counters
            WHEN NEW.character_id=1 AND NEW.counter_key IN ('lottery_double_reward_used','lottery_double_reward_total_used')
            BEGIN
                INSERT INTO renewal_writes VALUES(NEW.counter_key);
            END;
            """);
        var entry = CeraShopTestContent.Entry(product);
        var order = CeraShopTestContent.Input(entry, entry);

        var first = await CeraPurchaseWire.SendAsync(shop.Host, order, sequence: 7);
        Assert.True(first.Metadata.SequenceIsFresh);
        AssertOrderState(1);

        shop.Host.Sender.Messages.Clear();
        var duplicate = await CeraPurchaseWire.SendAsync(shop.Host, order, sequence: 7);
        Assert.False(duplicate.Metadata.SequenceIsFresh);
        AssertOrderState(2);

        void AssertOrderState(int orderCount)
        {
            var responses = shop.Host.Sender.Messages.OfType<CeraShopPurchaseResponse>().ToArray();
            Assert.Equal(2, responses.Length);
            Assert.All(responses, response => Assert.Equal(product, response.ProductId));
            var snapshot = Assert.Single(shop.Host.Sender.Messages.OfType<PremiumServiceStateMessage>());
            Assert.Equal(2, Assert.Single(snapshot.UsageSlots, slot => slot.SlotIndex == 1).UsedCount);
            Assert.Equal(100_000 - 2 * orderCount * price, shop.Cera);
            Assert.Equal(expiry.AddDays(2 * orderCount * days).ToUnixTimeSeconds(), shop.Host.Scalar(
                "SELECT end_time FROM account_premiums WHERE account_id=1 AND premium_type=581"));
            Assert.Equal(2, Used(shop));
            Assert.Equal(24, TotalUsed(shop));
            Assert.Equal(orderCount, shop.Host.Scalar("SELECT COUNT(*) FROM renewal_writes WHERE counter_key='lottery_double_reward_used'"));
            Assert.Equal(orderCount, shop.Host.Scalar("SELECT COUNT(*) FROM renewal_writes WHERE counter_key='lottery_double_reward_total_used'"));
        }
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Final_round_grants_six_then_renewal_cannot_bypass_thirty_and_next_day_resets_both()
    {
        using var shop = Fixture(); Subscribe(shop); SeedUsage(shop, 24);
        await shop.Host.Seed(65, 7110, 10);
        await shop.Buy(CeraShopTestContent.Entry(100539));
        for (ushort seq = 1; seq <= 6; seq++) await Command(shop, mode: 1);
        Assert.Equal(8, Used(shop)); Assert.Equal(30, TotalUsed(shop));
        await shop.Buy(CeraShopTestContent.Entry(100539));
        await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop, mode: 1));
        // Even a stale or corrupted round projection cannot bypass the cumulative guard.
        shop.Host.Sql("UPDATE character_daily_counters SET value=0 WHERE counter_key='lottery_double_reward_used'");
        await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop, mode: 1));
        await Command(shop, mode: 0);
        Assert.Equal(30, TotalUsed(shop));
        shop.Host.Clock.Advance(TimeSpan.FromDays(1));
        await Command(shop, mode: 1);
        Assert.Equal(1, Used(shop)); Assert.Equal(1, TotalUsed(shop));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task First_renewal_preserves_legacy_usage_and_failed_purchase_rolls_everything_back()
    {
        using var shop = Fixture(); Subscribe(shop);
        var timestamp = shop.Host.Clock.GetUtcNow().ToUnixTimeMilliseconds();
        shop.Host.Sql($"INSERT INTO character_daily_counters(character_id,counter_key,value,last_consumed_at) VALUES(1,'lottery_double_reward_used',8,{timestamp})");
        shop.Host.Sql("CREATE TRIGGER reject_round BEFORE UPDATE ON character_daily_counters WHEN NEW.counter_key='lottery_double_reward_used' BEGIN SELECT RAISE(ABORT,'blocked'); END");
        await Assert.ThrowsAnyAsync<Exception>(() => shop.Buy(CeraShopTestContent.Entry(100539)));
        Assert.Equal(100000, shop.Cera); Assert.Equal(8, Used(shop)); Assert.Equal(0, TotalUsed(shop));
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM account_premiums WHERE end_time<>4000000000"));
        shop.Host.Sql("DROP TRIGGER reject_round");
        await shop.Buy(CeraShopTestContent.Entry(100539));
        Assert.Equal(0, Used(shop)); Assert.Equal(8, TotalUsed(shop));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Cumulative_write_failure_rolls_back_round_pot_and_reward()
    {
        using var shop = Fixture(); Subscribe(shop); await shop.Host.Seed(65, 7110, 2);
        shop.Host.Sql("CREATE TRIGGER reject_total BEFORE INSERT ON character_daily_counters WHEN NEW.counter_key='lottery_double_reward_total_used' BEGIN SELECT RAISE(ABORT,'blocked'); END");
        await Assert.ThrowsAnyAsync<Exception>(() => Command(shop, mode: 1));
        Assert.Equal(0, Used(shop)); Assert.Equal(0, TotalUsed(shop));
        Assert.Equal(2, shop.Host.Count(7110)); Assert.Equal(0, shop.Host.Count(20002));
        shop.Host.Sql("DROP TRIGGER reject_total");
        await Command(shop, mode: 1);
        Assert.Equal(1, Used(shop)); Assert.Equal(1, TotalUsed(shop));
    }

    [Dfo.Server.Testing.PvfTheory]
    [InlineData(1111, BusinessInventorySpace.QuickSlot, 3)]
    [InlineData(1117, BusinessInventorySpace.QuickSlot, 3)]
    [InlineData(10100157, BusinessInventorySpace.Quest, 177)]
    public async Task Siran_bag_grants_each_stackable_candidate_and_encodes_a21_success_frame(
        int rewardId, BusinessInventorySpace expectedSpace, short expectedWireSlot)
    {
        var selector = new Fixed(id => id == 10100158 ? new OpeningReward(rewardId, 1) : throw new InvalidOperationException());
        using var shop = Fixture(selector);
        await shop.Host.Seed(94, 10100158, 1);

        await Network(shop, 21390, mode: 0, slot: 94);

        var response = Assert.Single(shop.Host.Sender.Messages.OfType<LotteryOpeningResponse>());
        var result = Assert.IsType<LotteryOpeningResult>(response.Result);
        var reward = Assert.Single(result.Receipt.Rewards);
        Assert.Equal(rewardId, reward.ItemId);
        Assert.Equal(1, reward.Count);
        Assert.Equal(expectedSpace, reward.Slot!.Value.Space);
        Assert.Equal(0, shop.Host.Count(10100158));
        Assert.Equal(1, shop.Host.Count(rewardId));

        var frame = shop.Encode(response);
        Assert.Equal(77, frame.Length); // 15-byte header + 62-byte A21 success body.
        Assert.Equal((byte)1, frame[15]);
        Assert.Equal((short)94, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(16)));
        Assert.Equal(expectedWireSlot, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(18)));
        Assert.Equal(rewardId, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(20)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(24)));

        // Duplicate sequence replays without rolling or granting again.
        await Network(shop, 21390, mode: 0, slot: 94);
        Assert.Equal(1, selector.Calls);
        Assert.Equal(0, shop.Host.Count(10100158));
        Assert.Equal(1, shop.Host.Count(rewardId));
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Siran_bag_stacks_onto_existing_consumable_with_delta_in_ack_and_total_in_inventory()
    {
        var selector = new Fixed(id => id == 10100158 ? new OpeningReward(1111, 1) : throw new InvalidOperationException());
        using var shop = Fixture(selector);
        await shop.Host.Seed(3, 1111, 5);
        await shop.Host.Seed(94, 10100158, 1);

        await Network(shop, 21391, mode: 0, slot: 94);

        var response = Assert.Single(shop.Host.Sender.Messages.OfType<LotteryOpeningResponse>());
        var result = Assert.IsType<LotteryOpeningResult>(response.Result);
        Assert.Equal(0, shop.Host.Count(10100158));
        Assert.Equal(6, shop.Host.Count(1111));
        var update = Assert.Single(result.Receipt.Updates, x => x.Slot == new BusinessSlot(BusinessInventorySpace.QuickSlot, 0));
        Assert.Equal(6, update.Core.Count);
        var frame = shop.Encode(response);
        Assert.Equal((short)3, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(18)));
        Assert.Equal(1111, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(20)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(24)));
    }

    [Dfo.Server.Testing.PvfTheory]
    [InlineData(1111)]
    [InlineData(1117)]
    [InlineData(10100157)]
    public async Task Siran_bag_quest_2404_accept_open_trigger_and_finish_succeeds(int rewardId)
    {
        var selector = new Fixed(id => id == 10100158 ? new OpeningReward(rewardId, 1) : throw new InvalidOperationException());
        using var shop = Fixture(selector, questProtocol: true);
        shop.Host.SetLevel(71);
        shop.Host.Sql("INSERT INTO character_invisible_flags(character_id,slot_index,flag_value) VALUES(1,2403,1);");
        var quests = new QuestTestCommands(shop.Host);

        var accepted = await quests.SendAsync(new QuestAcceptTestInput(shop.Host.Session.AccountId, shop.Host.Session.CharacterId, 2404));
        Assert.True(accepted.Accepted);
        Assert.Equal(1u, accepted.InitialTrigger);
        Assert.Equal(1, shop.Host.Count(10100158));

        var bagSlot = checked((short)shop.Host.Scalar("SELECT slot_index FROM item_slots WHERE owner_scope='character' AND owner_id=1 AND list_type=0 AND id=10100158"));
        await Network(shop, 21392, mode: 0, slot: bagSlot);
        Assert.Equal(0, shop.Host.Count(10100158));
        Assert.Equal(1, shop.Host.Count(rewardId));

        // A21 VA 0x0113F7FB -> 0x00E75B80(9, sourceItem) reports use-item progress via 0x0021 on 0x001B success.
        var triggerMeta = new GameMessageMetadata(1, 0x0021, 0, 21393) { SequenceIsFresh = true };
        var triggerOutcome = await shop.Host.Services.GetRequiredService<ICommandBus>().SendAsync(
            new GameSetQuestTriggerCommand(new(shop.Host.Connection), new SetQuestTriggerRequest(triggerMeta, 2404, 0, false)));
        Assert.Equal(QuestAdvanceVerdict.Advanced, triggerOutcome.Verdict);
        Assert.Equal(0u, triggerOutcome.TriggerValue);

        var finished = await quests.SendAsync(new QuestFinishTestInput(shop.Host.Session.AccountId, shop.Host.Session.CharacterId, 2404, ushort.MaxValue, 1,
            checked((uint)shop.Host.Clock.GetUtcNow().ToUnixTimeSeconds())));
        Assert.True(finished.Finished);
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Siran_bag_failure_preserves_bag_and_blocks_quest_2404_completion()
    {
        var selector = new Fixed(id => id == 10100158 ? new OpeningReward(10100157, 1) : throw new InvalidOperationException());
        using var shop = Fixture(selector, questProtocol: true);
        shop.Host.SetLevel(71);
        shop.Host.Sql("INSERT INTO character_invisible_flags(character_id,slot_index,flag_value) VALUES(1,2403,1);");
        var quests = new QuestTestCommands(shop.Host);

        var accepted = await quests.SendAsync(new QuestAcceptTestInput(shop.Host.Session.AccountId, shop.Host.Session.CharacterId, 2404));
        Assert.True(accepted.Accepted);
        var bagSlot = shop.Host.Scalar("SELECT slot_index FROM item_slots WHERE owner_scope='character' AND owner_id=1 AND list_type=0 AND id=10100158");
        if (bagSlot < 65)
        {
            shop.Host.Sql($"UPDATE item_slots SET slot_index=94 WHERE owner_scope='character' AND owner_id=1 AND list_type=0 AND slot_index={bagSlot};");
            bagSlot = 94;
        }
        // Fill quick bar and every quest slot so 10100157 cannot be delivered.
        for (var s = 3; s <= 8; s++) await shop.Host.Seed(s, 1111, 1);
        for (var s = 177; s <= 232; s++) await shop.Host.Seed(s, 2680739, 1);

        await Network(shop, 21394, mode: 0, slot: checked((short)bagSlot));
        var response = Assert.Single(shop.Host.Sender.Messages.OfType<LotteryOpeningResponse>());
        Assert.Null(response.Result);
        Assert.Equal((byte)0x7E, response.Error);
        Assert.Equal(1, shop.Host.Count(10100158));
        Assert.Equal(0, shop.Host.Count(10100157));

        var finished = await quests.SendAsync(new QuestFinishTestInput(shop.Host.Session.AccountId, shop.Host.Session.CharacterId, 2404, ushort.MaxValue, 1,
            checked((uint)shop.Host.Clock.GetUtcNow().ToUnixTimeSeconds())));
        Assert.False(finished.Finished);
    }

    [Dfo.Server.Testing.PvfFact]
    public async Task Stackable_pot_multi_count_succeeds_and_unsupported_avatar_pot_stays_rejected()
    {
        var selector = new Fixed(id => id switch
        {
            10002644 => new OpeningReward(10002741, 2),
            2749274 => new OpeningReward(47072, 1),
            _ => throw new InvalidOperationException(),
        });
        using var shop = Fixture(selector);
        await shop.Host.Seed(65, 10002644, 1);
        await shop.Host.Seed(66, 2749274, 1);

        var ok = await Command(shop, mode: 0, slot: 65);
        Assert.Equal(0, shop.Host.Count(10002644));
        Assert.Equal(2, shop.Host.Count(10002741));
        Assert.Equal(2, ok.Receipt.Rewards.Sum(x => x.Count));

        var rejected = await Assert.ThrowsAsync<OpeningRejectedException>(() => Command(shop, mode: 0, slot: 66));
        Assert.Contains("2749274", rejected.Message);
        Assert.Contains("47072", rejected.Message);
        Assert.Equal(1, shop.Host.Count(2749274));
    }

    private sealed class CostSource(IPackageOpeningDefinitionSource inner) : IPackageOpeningDefinitionSource
    {
        public async ValueTask<OpeningPackageDefinition?> GetAsync(int id, CancellationToken token)
        {
            var definition = await inner.GetAsync(id, token);
            return definition is null ? null : definition with { GoldCost = 60000 };
        }
        public ValueTask<OpeningRewardItemDefinition?> GetRewardAsync(int id, CancellationToken token) => inner.GetRewardAsync(id, token);
    }

}
