using System.Buffers.Binary;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class PremiumTimerOrderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Three_expired_contracts_clear_in_order_without_a_restore_notice(bool expiredBeforeFirstTick)
    {
        using var shop = new ShopFixture();
        var end = shop.Clock.GetUtcNow().AddSeconds(expiredBeforeFirstTick ? -1 : 1).ToUnixTimeSeconds();
        shop.Sql($"INSERT INTO account_premiums(account_id,premium_type,end_time) VALUES(1,33,{end}),(1,84,{end}),(1,97,{end})");
        var refresh = CreatePremiumTimer(shop);
        if (!expiredBeforeFirstTick)
        {
            await refresh.RefreshAsync(default);
            AssertPremiumState(Assert.Single(shop.Sender.Outbound.Frames));
            shop.Sender.Messages.Clear();
            shop.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        await refresh.RefreshAsync(default);

        Assert.Collection(shop.Sender.Outbound.Frames,
            frame => AssertContractCleared(frame, 97),
            frame => AssertContractCleared(frame, 84),
            frame => AssertContractCleared(frame, 33),
            AssertPremiumState);

        shop.Sender.Messages.Clear();
        await refresh.RefreshAsync(default);
        Assert.Empty(shop.Sender.Outbound.Frames);
    }

    [Fact]
    public async Task First_tick_for_an_account_that_never_held_contracts_only_sends_premium_state()
    {
        using var shop = new ShopFixture();
        var refresh = CreatePremiumTimer(shop);

        await refresh.RefreshAsync(default);
        AssertPremiumState(Assert.Single(shop.Sender.Outbound.Frames));

        shop.Sender.Messages.Clear();
        await refresh.RefreshAsync(default);
        Assert.Empty(shop.Sender.Outbound.Frames);
    }

    [Fact]
    public async Task Failed_premium_state_registration_is_retried_then_deduplicated()
    {
        using var shop = new ShopFixture();
        var refresh = CreatePremiumTimer(shop);
        var refuse = true;
        var refused = false;
        shop.Sender.Outbound.FailAny(message =>
        {
            if (!refuse || message is not PremiumServiceStateMessage) return false;
            refused = true;
            return true;
        }, () => new InvalidDataException("Injected premium state registration failure."));

        await refresh.RefreshAsync(default);
        Assert.True(refused);
        Assert.Empty(shop.Sender.Outbound.Frames);

        refuse = false;
        await refresh.RefreshAsync(default);
        AssertPremiumState(Assert.Single(shop.Sender.Outbound.Frames));

        shop.Sender.Messages.Clear();
        await refresh.RefreshAsync(default);
        Assert.Empty(shop.Sender.Outbound.Frames);
    }

    private static SelectedSessionRefreshService CreatePremiumTimer(ShopFixture shop) =>
        ActivatorUtilities.CreateInstance<SelectedSessionRefreshService>(shop.Services,
            new SelectedSessionRefreshTopics([SelectedSessionRefreshTopic.Premium]));

    private static void AssertContractCleared(byte[] frame, byte type)
    {
        Assert.Equal(0, frame[0]);
        Assert.Equal(0x0042, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)));
        Assert.Equal(new byte[] { 2, 0, type, 0, 0, 0, 0, 0, 0, 0, 0 }, frame[15..]);
    }

    private static void AssertPremiumState(byte[] frame)
    {
        Assert.Equal(1, frame[0]);
        Assert.Equal(0x036F, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)));
        var expectedBody = new byte[77];
        expectedBody[0] = 1;
        expectedBody[1] = 1;
        Assert.Equal(expectedBody, frame[15..]);
    }
}
