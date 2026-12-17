using System.Runtime.ExceptionServices;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

/// <summary>
/// Every character keeps revive coins on Main/1, so the whole-list read behind every grant meets a
/// virtual row; it skips those rows instead of throwing and catching a mapping exception.
/// </summary>
public sealed class BusinessContainerVirtualSlotTests
{
    private const int Potion = 8474;

    [Fact]
    public async Task Reading_a_space_skips_virtual_rows_without_a_mapping_exception()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var bag = new Bag();
            bag.Seed(1, 1, 10);
            bag.Seed(356, 3035, 5);
            bag.Seed(65, Potion, 3);

            var thrown = 0;
            var thisFlow = new AsyncLocal<bool> { Value = true };
            void Count(object? sender, FirstChanceExceptionEventArgs e)
            {
                if (thisFlow.Value && e.Exception is InventorySlotMappingException) Interlocked.Increment(ref thrown);
            }

            AppDomain.CurrentDomain.FirstChanceException += Count;
            IReadOnlyList<ItemReference> items;
            try { items = await bag.Read(BusinessInventorySpace.Consumable); }
            finally { AppDomain.CurrentDomain.FirstChanceException -= Count; }

            var only = Assert.Single(items);
            Assert.Equal(Potion, only.ItemId);
            Assert.Equal(new BusinessSlot(BusinessInventorySpace.Consumable, 0), only.BusinessSlot);
            Assert.Equal(0, thrown);
        });
    }

    [Fact]
    public async Task A_main_position_outside_every_band_still_fails_the_read()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var bag = new Bag();
            bag.Seed(365, Potion, 1);

            await Assert.ThrowsAsync<InventorySlotMappingException>(() => bag.Read(BusinessInventorySpace.Consumable));
        });
    }

    [Theory]
    [InlineData(InventoryContainerType.Main, 0, true)]
    [InlineData(InventoryContainerType.Main, 2, true)]
    [InlineData(InventoryContainerType.Main, 3, false)]
    [InlineData(InventoryContainerType.Main, 351, false)]
    [InlineData(InventoryContainerType.Main, 352, true)]
    [InlineData(InventoryContainerType.Main, 364, true)]
    [InlineData(InventoryContainerType.Main, 365, false)]
    [InlineData(InventoryContainerType.Avatar, 1, false)]
    public void Virtual_rows_are_main_0_to_2_and_352_to_364(InventoryContainerType list, int index, bool expected) =>
        Assert.Equal(expected, LegacyInventoryStorageCoordinates.IsVirtual(new(list, index)));

    private sealed class Bag : FakeMainInventory
    {
        public async Task<IReadOnlyList<ItemReference>> Read(BusinessInventorySpace space)
        {
            var physical = this.Containers().GetContainer(new CharacterId(60), InventoryContainerType.Main);
            var container = new BusinessItemContainer(space, physical);
            await using var boundary = this.Scope.Begin();
            var items = await container.GetAllAsync(CancellationToken.None);
            await boundary.CommitAsync(CancellationToken.None);
            return items;
        }
    }
}
