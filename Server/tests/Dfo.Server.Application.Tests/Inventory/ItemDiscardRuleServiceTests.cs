using Dfo.Server.Abstractions.Content;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

[Trait("Category", "Unit")]
public sealed class ItemDiscardRuleServiceTests
{
    [Theory]
    [InlineData(MailItemAttachType.TradeDelete, ItemDiscardRejection.CannotDiscard)]
    [InlineData(MailItemAttachType.Free, ItemDiscardRejection.None)]
    [InlineData(MailItemAttachType.Trade, ItemDiscardRejection.None)]
    [InlineData(MailItemAttachType.Sealing, ItemDiscardRejection.None)]
    [InlineData(MailItemAttachType.SealingTrade, ItemDiscardRejection.None)]
    [InlineData(MailItemAttachType.Account, ItemDiscardRejection.None)]
    [InlineData(MailItemAttachType.TradeLimit, ItemDiscardRejection.None)]
    [InlineData(MailItemAttachType.Unknown, ItemDiscardRejection.None)]
    public async Task Equipment_discard_refuses_only_trade_delete_attach_type(
        MailItemAttachType attachType, ItemDiscardRejection expected)
    {
        var rules = new ItemDiscardRuleService(new StubAttachTypes(new(attachType, attachType.ToString(), null)));
        var item = TestItemReferences.FromCore(0, StackableItemCore.Create(1, 2747723, 1), ItemWorldClass.Equipment);

        var actual = await rules.ValidateItemAsync(item, 2747723, 1, default);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Stackable_trade_delete_item_is_also_refused()
    {
        var rules = new ItemDiscardRuleService(new StubAttachTypes(new(MailItemAttachType.TradeDelete, "[trade delete]", null)));
        var item = TestItemReferences.FromCore(0, StackableItemCore.Create(2, 5000, 3), ItemWorldClass.Interchangeable);

        var actual = await rules.ValidateItemAsync(item, 5000, 1, default);

        Assert.Equal(ItemDiscardRejection.CannotDiscard, actual);
    }

    [Fact]
    public async Task Undeclared_template_and_locked_item_follow_existing_precedence()
    {
        var undeclared = new ItemDiscardRuleService(new StubAttachTypes(null));
        var unlocked = TestItemReferences.FromCore(0, StackableItemCore.Create(1, 3000, 1), ItemWorldClass.Equipment);
        Assert.Equal(ItemDiscardRejection.None, await undeclared.ValidateItemAsync(unlocked, 3000, 1, default));

        var tradeDelete = new ItemDiscardRuleService(new StubAttachTypes(new(MailItemAttachType.TradeDelete, "[trade delete]", null)));
        var locked = TestItemReferences.FromCore(0, StackableItemCore.Create(1, 2747723, 1) with { EquipmentLockId = 1 }, ItemWorldClass.Equipment);
        Assert.Equal(ItemDiscardRejection.Locked, await tradeDelete.ValidateItemAsync(locked, 2747723, 1, default));
    }

    private sealed class StubAttachTypes(MailItemDefinition? definition) : IMailItemDefinitionSource
    {
        public ValueTask<MailItemDefinition?> GetAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(definition);
    }
}
