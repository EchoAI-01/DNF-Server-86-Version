using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Abstractions.Inventory;

public enum MailItemSendRefusal
{
    None,
    InvalidItem,
    InstanceLocked,
    InstanceTradeRestricted,
    UnknownTemplate,
    TemplateTradeRestricted,
    AccountBound,
    Unsealed,
    UnsupportedTradeLimit,
}

public sealed record MailItemSendDecision(MailItemSendRefusal Refusal, byte? TransferredAttribute = null)
{
    public bool Allowed => Refusal == MailItemSendRefusal.None;
}

/// <summary>Decides whether a player may transfer one held item through mail or limited-trade paths.</summary>
public interface IMailItemRuleService
{
    /// <param name="sameAccount">A verified account relationship, not a caller-supplied claim.</param>
    ValueTask<MailItemSendDecision> CanSendAsync(
        ItemSnapshot core, bool sameAccount, CancellationToken cancellationToken);

    /// <summary>
    /// Initial <see cref="ItemSnapshot.Attribute"/> byte for a freshly created stackable item that declares
    /// <c>[attach type] [trade limit]</c> and <c>[trade limit max]</c>, or zero for any other template.
    /// </summary>
    ValueTask<byte> InitialTradeLimitAttributeAsync(int itemId, CancellationToken cancellationToken);
}
