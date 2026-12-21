using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Administration;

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

/// <summary>Reads, validates and saves the per-item single-grant ceilings of the GM official mail.</summary>
public interface IGmMailGrantSettingsDomainService
{
    /// <summary>The ceilings a send obeys now; nothing stored, or a row nobody can parse, reads as no configured ceiling.</summary>
    ValueTask<GmMailGrantSettings> EffectiveAsync(CancellationToken token);
    ValueTask<GmMailGrantSettingsView> ReadAsync(string secret, CancellationToken token);
    ValueTask<GmMailGrantSettingsView> SaveAsync(string secret, GmMailGrantSettingsChange change, CancellationToken token);
}

/// <summary>The one-row store of the per-item single-grant ceilings of the GM official mail.</summary>
public interface IGmMailGrantSettingsPersistence
{
    ValueTask AcquireWriteAsync(CancellationToken token);
    ValueTask<GmMailGrantSettingsDocument?> ReadAsync(CancellationToken token);
    /// <summary>False when the stored revision moved, so a save never overwrites another administrator's.</summary>
    ValueTask<bool> SaveAsync(long expectedRevision, string input, DateTimeOffset at, string actor, CancellationToken token);
}

public interface IGmMailRuleService : IItemCatalogSelectionRuleService
{
    GmMailInput Normalize(GmMailInput input, bool sending);
    string DisplayText(GmMailInput input);
    string PayloadHash(GmMailInput input);
    /// <summary>Checks and orders the per-item ceilings an operator configures; one item appears at most once.</summary>
    GmMailGrantSettings NormalizeGrantSettings(GmMailGrantSettings settings);
    /// <summary>Resolves every configured ceiling against the item's own stack limit: what a grant of it really allows.</summary>
    ValueTask<IReadOnlyList<GmMailGrantLimitReport>> DescribeGrantLimitsAsync(GmMailGrantSettings settings, CancellationToken token);
    /// <summary>Prepares the attachments, refusing any count above the item's single-grant ceiling.</summary>
    ValueTask<IReadOnlyList<GmMailPreparedItem>> PrepareItemsAsync(GmMailInput input, DateTimeOffset now,
        GmMailGrantSettings limits, CancellationToken token);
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
