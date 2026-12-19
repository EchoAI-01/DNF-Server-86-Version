using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.LimitedCube;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Microsoft.Extensions.DependencyInjection;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class LimitedCubeDomainTests
{
    [SkippableFact]
    public async Task Bead_change_consumes_the_cube_and_shared_cost_and_replaces_the_target()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        using var shop = new ShopFixture(useArchive: true);
        const int cubeId = 10008649, targetId = 10008558;
        await shop.SeedCore(121, StackableItemCore.Create(3, cubeId, 2));
        await shop.SeedCore(65, StackableItemCore.Create(3, targetId, 1));
        await shop.SeedShared(3037, 10);

        var result = await Use(shop, new(BusinessInventorySpace.Material, 0),
            new(BusinessInventorySpace.Consumable, 0), targetId);

        Assert.Equal(LimitedCubeRejection.None, result.Rejection);
        Assert.NotNull(result.Receipt);
        Assert.NotEqual(targetId, result.Receipt!.ResultItemId);
        Assert.Equal(1, shop.Count(cubeId));
        Assert.Equal(0, shop.Count(targetId));
        Assert.Equal(1, shop.Count(result.Receipt.ResultItemId));
        Assert.Equal(0, shop.SharedCount(3037));
    }

    [SkippableFact]
    public async Task Protocol_0x0152_returns_success_and_replaces_the_target()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        using var shop = new ShopFixture(useArchive: true);
        const int cubeId = 10008649, targetId = 10008558;
        await shop.SeedCore(121, StackableItemCore.Create(3, cubeId, 1));
        await shop.SeedCore(65, StackableItemCore.Create(3, targetId, 1));
        await shop.SeedShared(3037, 10);

        await EffectRequestTransport.Send(shop, new LimitedCubeRequest(
            new GameMessageMetadata(1, 0x0152, 0, 1), 65, targetId, 121));

        var response = Assert.Single(shop.Sender.Messages.OfType<LimitedCubeResponse>());
        Assert.True(response.Success);
        Assert.True(response.ResultItemId > 0);
        Assert.Equal(1, response.ResultValue);
        Assert.False(response.ResultIsEquipment);
        var body = LimitedCubePayloadCodec.Encode(response);
        Assert.Equal(8, body.Length);
        Assert.Equal(1, body[0]);
        Assert.Equal(response.ResultItemId, BitConverter.ToInt32(body, 1));
        Assert.Equal(1, BitConverter.ToInt16(body, 5));
        Assert.Equal(0, body[7]);
        Assert.Equal(0, shop.Count(cubeId));
        Assert.Equal(0, shop.Count(targetId));
        Assert.Equal(0, shop.SharedCount(3037));
        Assert.Contains(shop.Sender.Messages, message => message is InventoryFullSnapshotMessage);
    }

    [SkippableFact]
    public async Task A_wrong_target_or_missing_cube_leaves_every_asset_alone()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH unavailable.");
        using var shop = new ShopFixture(useArchive: true);
        const int cubeId = 10008649, targetId = 10008558;
        await shop.SeedCore(121, StackableItemCore.Create(3, cubeId, 2));
        await shop.SeedCore(65, StackableItemCore.Create(3, targetId, 1));
        await shop.SeedShared(3037, 5);

        var wrong = await Use(shop, new(BusinessInventorySpace.Material, 0),
            new(BusinessInventorySpace.Consumable, 0), 1);
        Assert.Equal(LimitedCubeRejection.ItemUnavailable, wrong.Rejection);
        Assert.Equal(2, shop.Count(cubeId));
        Assert.Equal(5, shop.SharedCount(3037));
    }

    private static async ValueTask<LimitedCubeResult> Use(ShopFixture shop, BusinessSlot cube,
        BusinessSlot target, int targetItemId) =>
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using var transaction = scope.Begin();
            var result = await TestEffectFootprints.Run(shop.Session, footprint =>
                shop.Services.GetRequiredService<ILimitedCubeDomainService>().UseAsync(
                    shop.Session, cube, target, targetItemId, footprint, default));
            if (result.Rejection == LimitedCubeRejection.None) await transaction.CommitAsync(default);
            return result;
        });
}
