using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Inventory;
using System.Text.Json.Serialization;

namespace Dfo.Server.Data.Administration;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GmMailItem([property: JsonRequired] int ItemId, [property: JsonRequired] int Count,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ItemEquipmentOptions? Equipment = null);
/// <summary>
/// A whole-server send is addressed by <see cref="AllPlayers"/> instead of an expanded recipient list, so the request,
/// the stored receipt and the payload hash stay small. Omitting the default keeps pre-broadcast JSON byte-identical.
/// </summary>
public sealed record GmMailInput(string Title, string Body, int[] RecipientIds, GmMailItem[] Items, int Gold,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool AllPlayers = false);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GmMailEditorRequest(string Title, string Body, int[] RecipientIds, GmMailItem[] Items, [property: JsonRequired] int Gold,
    long? ExpectedRevision = null, string? Name = null, Guid RequestId = default, bool AllPlayers = false);
public sealed record GmMailDocument(Guid Id, string Name, long Revision, GmMailInput Input);
public sealed record GmMailRecipient(int CharacterId, string Name, string NameDecodeStatus, string? NameBytesHex,
    int Level, int Job, int GrowType);
public sealed record GmMailRecipientRecord(int CharacterId, int AccountId, byte[]? NameBytes, int Level, int Job, int GrowType);
public sealed record GmMailItemPreview(int ItemId, int Count, string Kind, ushort Durability, bool Sealed,
    string? Name = null, byte UpgradeLevel = 0, byte AmplifyType = 0, ushort AmplifyValue = 0,
    byte ForgeLevel = 0, byte SocketCount = 0, int Quality = EquipmentQualityTiers.Highest);
public sealed record GmMailPreview(GmMailInput Input, string DisplayText, int Utf8Bytes,
    IReadOnlyList<GmMailRecipient> Recipients, IReadOnlyList<GmMailItemPreview> Items, long TotalGold, long TotalItems,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AllPlayersCount = null);
public sealed record GmMailSentRecipient(GmMailRecipient Character, int AccountId, long MailId, int[] EquipmentUids);
public sealed record GmMailReceipt(Guid RequestId, long AdministratorId, string AdministratorName,
    DateTimeOffset CommittedAt, DateTimeOffset ExpiresAt, GmMailInput Input, IReadOnlyList<GmMailSentRecipient> Recipients,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<GmMailItemPreview>? Items = null,
    // A whole-server send stores its audience size only: enumerating every character would make one receipt as large as the server.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AllPlayersCount = null);
public sealed record GmMailOperation(string PayloadHash, GmMailReceipt Receipt);
public sealed record GmMailSendResult(GmMailReceipt Receipt, bool Replayed);
public sealed record GmMailPreparation(Guid RequestId, GmMailInput Input, IReadOnlyList<AccountId> Accounts);
public sealed record GmMailPreparedItem(GmMailItem Requested, GmMailItemPreview Preview, ItemSnapshot Snapshot);

/// <summary>One operator-set ceiling: how many copies of one item a single grant may carry.</summary>
public sealed record GmMailGrantLimit(int ItemId, int MaximumCount);

/// <summary>
/// The per-item single-grant ceilings of the GM official mail. An item without an entry keeps the default
/// <see cref="GmMailLimits.MaximumSingleGrant"/>; a configured entry replaces that default. Either way one attachment
/// is one pile, so the item's own stack limit still bounds what a grant may carry.
/// </summary>
public sealed record GmMailGrantSettings(IReadOnlyList<GmMailGrantLimit> Limits)
{
    public static GmMailGrantSettings Empty { get; } = new([]);

    /// <summary>The configured ceiling of one item, or null when the item follows the default.</summary>
    public int? ConfiguredMaximum(int itemId)
    {
        foreach (var limit in Limits) if (limit.ItemId == itemId) return limit.MaximumCount;
        return null;
    }
}

/// <summary>One configured ceiling as the rule service resolves it against the item's own constraints.</summary>
public sealed record GmMailGrantLimitReport(int ItemId, int MaximumCount, int EffectiveMaximumCount, bool Equipment);

/// <summary>The per-item ceilings as an administrator reads them; the revision is the one a save must quote.</summary>
public sealed record GmMailGrantSettingsView(long Revision, IReadOnlyList<GmMailGrantLimitReport> Items,
    DateTimeOffset? UpdatedAt, string? UpdatedBy);

/// <summary>Replaces the whole per-item ceiling list: one document, one writer, one revision.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GmMailGrantSettingsChange(IReadOnlyList<GmMailGrantLimit> Limits, long ExpectedRevision);

/// <summary>The one settings row as persistence keeps it; the JSON is validated when read.</summary>
public sealed record GmMailGrantSettingsDocument(long Revision, string Input, DateTimeOffset UpdatedAt, string UpdatedBy);

/// <summary>The hard ceiling shared by every mail-grant path; item stack limits may lower it.</summary>
public static class GmMailLimits
{
    public const int MaximumSingleGrant = 1000;
    /// <summary>The largest ceiling an operator may configure; the item's stack limit may still lower a real grant.</summary>
    public const int MaximumConfiguredGrant = 1_000_000;
    /// <summary>How many per-item ceilings one document holds; the list is read, edited and stored whole.</summary>
    public const int MaximumGrantLimits = 500;
}
public sealed record GmMailQueryResult(object Value);
public enum GmMailQuery { Draft, Templates, Recipients, Preview, Prepare, Operations, Operation, LastOperation }
public enum GmMailEdit { Draft, CreateTemplate, UpdateTemplate, DeleteTemplate }
public enum GmMailRefusal { Invalid, NotFound, Conflict, Unauthorized, Forbidden, Changed }
public sealed class GmMailException(GmMailRefusal reason, string message) : InvalidOperationException(message)
{
    public GmMailRefusal Reason { get; } = reason;
}
