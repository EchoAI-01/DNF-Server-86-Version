using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Abstractions.Administration;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Administration;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.PlayerPortal;
using Dfo.Server.Application.Inventory;
using System.Globalization;

namespace Dfo.Server.Application.Administration;

internal sealed partial class GmMailRuleService(IPackageOpeningRuleService openings, IItemPlacementRuleService placements,
    IItemEquipmentRuleService equipmentRules, IItemCatalogRuleService catalog, ITitleBookRuleService titleBooks) : IGmMailRuleService
{
    public string SelectionKey => "mail";
    public bool Allows(ItemCatalogDefinition definition) => PermanentOrdinaryItemRules.Allows(definition)
        && !titleBooks.IsAchievementTitle(definition.Entry.ItemId);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public GmMailInput Normalize(GmMailInput input, bool sending)
    {
        if (input is null || input.Title is null || input.Body is null || input.RecipientIds is null || input.Items is null
            || input.RecipientIds.Length > 100 || input.RecipientIds.Any(x => x <= 0) || input.Items.Length > 10
            || input.Items.Any(x => x is null || x.ItemId <= 0 || x.Count <= 0) || input.Gold < 0)
            throw Invalid("邮件字段、收件人或附件数量无效。");
        var title = Text(input.Title); var body = Text(input.Body);
        if (sending && string.IsNullOrWhiteSpace(body)) body = "此为官方邮件，无需回复。";
        var items = input.Items.Select(item => item with { Equipment = NormalizeOptions(item.Equipment) }).ToArray();
        if (items.Select(item => (item.ItemId, item.Equipment)).Distinct().Count() != items.Length)
            throw Invalid("相同物品和配置请合并数量；不同装备配置可以分别添加。");
        // A whole-server send and an explicit recipient list are mutually exclusive, so one payload never means both.
        if (input.AllPlayers && input.RecipientIds.Length > 0) throw Invalid("全服玩家与指定收件角色不能同时选择。");
        var result = new GmMailInput(title, body, input.RecipientIds.Distinct().Order().ToArray(), items, input.Gold, input.AllPlayers);
        if (sending && (!result.AllPlayers && result.RecipientIds.Length == 0 || Utf8.GetByteCount(DisplayText(result)) > 511))
            throw Invalid("请选择收件人，实际显示内容最多 511 个 UTF-8 字节（含留空正文的默认文案）。");
        return result;
    }
    public string DisplayText(GmMailInput input) => input.Title.Length == 0 || input.Title == input.Body ? input.Body : input.Title + "\n" + input.Body;
    public string PayloadHash(GmMailInput input) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input)));
    public async ValueTask<IReadOnlyList<GmMailPreparedItem>> PrepareItemsAsync(GmMailInput input, DateTimeOffset now,
        IReadOnlyList<PlayerPortalItemRule> itemRules, MailGrantKind kind, CancellationToken token)
    {
        if (input.Items.Length == 0) return [];
        // Achievement titles belong exclusively to title book unlock slots; granting real bag copies
        // triggers A21 native titlebook redirect/unequip deadlock (#104).
        foreach (var item in input.Items)
            if (titleBooks.IsAchievementTitle(item.ItemId))
                throw Invalid($"物品 {item.ItemId} 为成就称号，需通过称号簿成就解锁，不支持邮件发放。");
        IReadOnlyList<OpeningPreparedGrant> prepared;
        try { prepared = await openings.PrepareAsync(input.Items.Select(x => new OpeningReward(x.ItemId, x.Count)).ToArray(), now, token); }
        catch (OpeningRejectedException) { throw Invalid("附件模板不存在、不支持或已过期。"); }
        var output = new List<GmMailPreparedItem>(); var expanded = 0;
        if (prepared.Count != input.Items.Length) throw Invalid("附件准备结果与请求不一致。");
        for (var index = 0; index < prepared.Count; index++)
        {
            var grant = prepared[index]; var declaration = grant.Item; var requested = input.Items[index];
            var placement = await placements.PlacementForAsync(requested.ItemId, token);
            // Daily-reset items carry a computed next-reset deadline without [usable period] or [expiration date].
            var dailyDeleteOnly = placement is not null
                && declaration.Placement.Lifetime == placement.Lifetime
                && placement.Lifetime is { DailyDelete: true, Days: 0, AbsoluteExpiration: 0 };
            if (grant.Reward.ItemId != requested.ItemId || grant.Reward.Count != requested.Count
                || declaration.ItemId != requested.ItemId || !declaration.Supported || declaration.DefaultPeriodDays != 0
                || declaration.AbsoluteExpiration != 0 || declaration.PremiumType != 0
                || (grant.Expiration != 0 && !dailyDeleteOnly)
                || placement is null || placement.ItemKind is 0 or 5 or 6 or 7 or 8
                || placement.Lifetime.Days != 0 || placement.Lifetime.AbsoluteExpiration != 0
                || declaration.Placement.ItemKind != placement.ItemKind || declaration.Placement.WorldClass != placement.WorldClass
                || declaration.Placement.Lifetime != placement.Lifetime
                || declaration.Placement.Destination.Space == BusinessInventorySpace.VirtualResource
                || placement.Destination.Space == BusinessInventorySpace.VirtualResource
                || placement.WorldClass is not (ItemWorldClass.Equipment or ItemWorldClass.Interchangeable))
                throw Invalid($"物品 {requested.ItemId} 不属于支持的永久普通装备或堆叠物。");
            // Equipment expands into one attachment per piece. Only a stack occupies a single slot for the whole count.
            var equipment = placement.WorldClass == ItemWorldClass.Equipment;
            var singleGrantLimit = SingleGrantLimit(requested.ItemId, placement, itemRules, kind);
            if (singleGrantLimit is { } limited && requested.Count > limited)
                throw OverLimit($"物品 {requested.ItemId} 单次最多发放 {limited.ToString(CultureInfo.InvariantCulture)} 个。");
            expanded = checked(expanded + (equipment ? Math.Min(requested.Count, 11) : 1));
            if (equipment && requested.Count > 10 || expanded > 10) throw Invalid("每人最多 10 个展开物品附件。");
            var core = new ItemSnapshot
            {
                ItemId = requested.ItemId, Count = equipment ? 1 : requested.Count, IsPile = !equipment,
                Type = placement.Traits, LegacyKind = placement.ItemKind, Marker16 = -1,
                RandomOptionChangedIndex = byte.MaxValue,
                Durability = declaration.Durability, SealFlag = declaration.Sealed ? (byte)1 : (byte)0,
                ExpireTime = grant.Expiration
            };
            if (requested.Equipment is { } options)
            {
                if (!equipment) throw Invalid($"物品 {requested.ItemId} 是堆叠物，不能配置装备属性。");
                try { core = await equipmentRules.ConfigureAsync(core, options, token); }
                catch (ArgumentException e) { throw Invalid(e.Message); }
            }
            // Every GM equipment piece carries the fixed seed of its tier (default 最上级); duplicates of fixed seeds are normal.
            var quality = requested.Equipment?.Quality ?? EquipmentQualityTiers.Highest;
            if (equipment) core = core with { InstanceValue = EquipmentQualitySeeds.FixedFor(quality) };
            var name = await catalog.ItemNameAsync(requested.ItemId, token);
            output.Add(new(requested, new(requested.ItemId, requested.Count, equipment ? "equipment" : "stackable",
                core.Durability, core.SealFlag != 0, name, core.ReinforcementLevel, core.AmplifyType, core.AmplifyValue,
                core.GenuineUpgrade, core.EmblemSocketCount, equipment ? quality : EquipmentQualityTiers.Highest), core));
        }
        return output;
    }
    /// <summary>
    /// What one mail may carry of one item, or null when nothing bounds it. One attachment of a pile is one pile, so the
    /// item's own carry limit (its archive stack limit) is the ceiling; equipment instead takes one attachment a piece
    /// and is bounded by the ten attachment slots, so no pile limit applies to it. An item with no ceiling of its own —
    /// account-shared material, equipment — is unbounded. A per-item rule may tighten the ceiling, and a rule capped at
    /// zero forbids the item to a player outright while a grant simply falls back to the carry limit.
    /// </summary>
    private static int? SingleGrantLimit(int itemId, ItemPlacement placement, IReadOnlyList<PlayerPortalItemRule> itemRules, MailGrantKind kind)
    {
        var configured = PlayerPortalItemPolicy.RuleFor(itemRules, itemId)?.MaxPerMail;
        // A player's claim is refused before any count is judged: the operator closed the item to self-service, and no
        // count of it may be claimed, not even one. The same rule is no cap at all for a grant, which is why a GM is
        // never stopped by an operator's switch.
        if (configured == 0 && kind == MailGrantKind.PlayerClaim) throw Invalid($"物品 {itemId} 已禁止自助领取。");
        var cap = configured is > 0 ? configured : null;
        var equipment = placement.WorldClass == ItemWorldClass.Equipment;
        var carry = !equipment && placement.StackLimit > 0 ? placement.StackLimit : (int?)null;
        return cap is { } tightened ? carry is { } pile ? Math.Min(tightened, pile) : tightened : carry;
    }
    private static string Text(string value)
    {
        var text = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\t'))) throw Invalid("邮件文字包含不支持的控制字符。");
        try { if (Utf8.GetByteCount(text) > 511) throw Invalid("单个文本字段最多 511 个 UTF-8 字节。"); }
        catch (EncoderFallbackException) { throw Invalid("邮件文字包含无效字符。"); }
        return text;
    }
    private static ItemEquipmentOptions? NormalizeOptions(ItemEquipmentOptions? options)
    {
        if (options is null) return null;
        if (options.Seal is not ("default" or "unsealed") || options.Growth is not ("none" or "reinforcement" or "amplification")
            || options.Level is < 0 or > 31 || options.Growth == "none" && options.Level != 0
            || options.Growth == "reinforcement" && options.Level == 0
            || (options.Growth == "amplification" ? options.AmplifyType is < 1 or > 4 : options.AmplifyType != 0))
            throw Invalid("装备封装、成长模式、等级或异次元属性组合无效。");
        if (options.Forge is < 0 or > byte.MaxValue) throw Invalid("装备锻造等级无效。");
        if (options.Quality is < EquipmentQualityTiers.Lowest or > EquipmentQualityTiers.Highest) throw Invalid("装备品级须为 0（最下级）到 4（最上级）。");
        // The highest tier is the default; storing it as null keeps old JSON/hash and makes both spellings one configuration.
        if (options.Quality == EquipmentQualityTiers.Highest) options = options with { Quality = null };
        // Omitting the default configuration preserves the exact JSON/hash of pre-extension mail.
        return options == new ItemEquipmentOptions() ? null : options;
    }
    private static GmMailException Invalid(string text) => new(GmMailRefusal.Invalid, text);
    /// <summary>A mail that asks for more of an item than one mail may carry; the player portal answers it as a limit.</summary>
    private static GmMailException OverLimit(string text) => new(GmMailRefusal.LimitExceeded, text);
}
