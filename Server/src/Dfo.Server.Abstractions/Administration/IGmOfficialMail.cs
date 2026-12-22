using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Administration;
using Dfo.Server.Data.PlayerPortal;

namespace Dfo.Server.Abstractions.Administration;

public interface IGmMailPersistence
{
    ValueTask AcquireWriteAsync(CancellationToken token);
    ValueTask<GmMailDocument?> DraftAsync(long administrator, CancellationToken token);
    ValueTask SaveDraftAsync(long administrator, GmMailDocument value, CancellationToken token);
    ValueTask<IReadOnlyList<GmMailDocument>> TemplatesAsync(long administrator, CancellationToken token);
    ValueTask SaveTemplateAsync(long administrator, GmMailDocument value, CancellationToken token);
    ValueTask DeleteTemplateAsync(long administrator, Guid id, CancellationToken token);
    ValueTask<GmStoredPage<GmMailRecipientRecord>> RecipientsAsync(GmPlayerFilter filter, CancellationToken token);
    ValueTask<GmMailOperation?> OperationAsync(long administrator, Guid id, CancellationToken token);
    /// <summary>The newest committed send of one administrator: the recipients a resend restores come from here.</summary>
    ValueTask<GmMailOperation?> LastOperationAsync(long administrator, CancellationToken token);
    ValueTask<GmPage<GmMailReceipt>> OperationsAsync(long administrator, int page, int size, CancellationToken token);
    /// <summary>One keyset page, in character ID order, of every character that may receive mail.</summary>
    ValueTask<IReadOnlyList<GmMailRecipientRecord>> AllRecipientsAsync(int afterCharacterId, int limit, CancellationToken token);
    /// <summary>How many characters may receive mail; counted instead of listed so a preview never scales with the server.</summary>
    ValueTask<long> RecipientCountAsync(CancellationToken token);
    ValueTask SaveOperationAsync(long administrator, GmMailOperation operation, CancellationToken token);
}

public interface IGmMailRuleService : IItemCatalogSelectionRuleService
{
    GmMailInput Normalize(GmMailInput input, bool sending);
    string DisplayText(GmMailInput input);
    string PayloadHash(GmMailInput input);
    /// <summary>
    /// Prepares the attachments, refusing a count above what one mail of that item may carry. <paramref name="itemRules"/>
    /// are the per-item rules this mail obeys, the same rules for every sender; <paramref name="kind"/> is the one
    /// place the senders differ, because a rule capped at zero refuses a player's claim and leaves a grant alone. An
    /// empty rule list leaves every item to its own carry limit.
    /// </summary>
    ValueTask<IReadOnlyList<GmMailPreparedItem>> PrepareItemsAsync(GmMailInput input, DateTimeOffset now,
        IReadOnlyList<PlayerPortalItemRule> itemRules, MailGrantKind kind, CancellationToken token);
}

public interface IGmOfficialMailDomainService
{
    ValueTask<GmMailQueryResult> QueryAsync(string secret, GmMailQuery kind, GmPlayerFilter filter, Guid id, GmMailInput? input, CancellationToken token);
    ValueTask<GmMailDocument> EditAsync(string secret, GmMailEdit kind, Guid id, GmMailEditorRequest input, CancellationToken token);
    ValueTask<GmMailSendResult> SendAsync(string secret, GmMailPreparation preparation, CancellationToken token);
    ValueTask<bool> RecordFailureAsync(string secret, Guid requestId, string outcome, string reason, CancellationToken token);
    ValueTask<ItemCatalogPage> SearchItemsAsync(string secret, ItemCatalogFilter filter, CancellationToken token);
    ValueTask<ItemCatalogDetails> ItemDetailsAsync(string secret, int itemId, CancellationToken token);
}
