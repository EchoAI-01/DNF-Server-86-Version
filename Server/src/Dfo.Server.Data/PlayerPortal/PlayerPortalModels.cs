namespace Dfo.Server.Data.PlayerPortal;

/// <summary>Per-account limits of the player portal; zero means unlimited.</summary>
public sealed record PlayerPortalLimits(long CeraPerGrant, long CeraPerDay, long TokenCeraPerGrant, long TokenCeraPerDay,
    long MailGoldPerMail, long MailsPerDay)
{
    public static PlayerPortalLimits None { get; } = new(0, 0, 0, 0, 0, 0);
}

/// <summary>One explicit per-item rule: it overrides the category switch and may lower the single-mail cap.</summary>
public sealed record PlayerPortalItemRule(int ItemId, bool Allowed, int? MaxPerMail = null);

/// <summary>
/// Which item categories the player portal may grant, plus per-item exceptions. A missing override follows its
/// category switch; an explicit rule always wins. <see cref="Mall"/> covers every item the cash shop sells,
/// including avatar packages; it is checked before the ordinary category switch.
/// </summary>
public sealed record PlayerPortalItemPolicy(bool Equipment, bool Material, bool Consumable, bool Quest, bool Other, bool Mall,
    IReadOnlyList<PlayerPortalItemRule> Overrides)
{
    /// <summary>Hard cap the GM may lower but never raise for a player's single mail.</summary>
    public const int DefaultMaxPerMail = Dfo.Server.Data.Administration.GmMailLimits.MaximumSingleGrant;

    public static PlayerPortalItemPolicy Default { get; } = new(false, true, true, true, true, false, []);

    public bool AllowsCategory(string category, bool mall = false) => mall ? Mall : category switch
    {
        "equipment" => Equipment,
        "material" => Material,
        "consumable" => Consumable,
        "quest" => Quest,
        "other" => Other,
        _ => false,
    };

    public bool? OverrideFor(int itemId)
    {
        foreach (var rule in Overrides)
            if (rule.ItemId == itemId) return rule.Allowed;
        return null;
    }

    public bool Allows(string category, int itemId, bool mall = false) => OverrideFor(itemId) ?? AllowsCategory(category, mall);

    public int? MaxPerMailFor(int itemId)
    {
        foreach (var rule in Overrides)
            if (rule.ItemId == itemId) return rule.MaxPerMail;
        return null;
    }
}

/// <summary>The category switches exposed to a player; per-item exceptions stay server-side.</summary>
public sealed record PlayerPortalItemCategories(bool Equipment, bool Material, bool Consumable, bool Quest, bool Other, bool Mall);

/// <summary>
/// The server-wide player portal settings. <see cref="Revision"/> zero means nothing was ever saved, which reads as
/// <see cref="Default"/>: the portal closed, both features open, no limits, equipment and cash-shop categories closed
/// and every other category open.
/// </summary>
public sealed record PlayerPortalSettings(bool Enabled, bool GoldEnabled, bool CeraEnabled, bool MailEnabled, PlayerPortalLimits Limits,
    PlayerPortalItemPolicy ItemPolicy, long Revision)
{
    public static PlayerPortalSettings Default { get; } = new(false, true, true, true, PlayerPortalLimits.None, PlayerPortalItemPolicy.Default, 0);
}

public sealed record PlayerPortalSession(string TokenHash, int AccountId, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <summary>One live player session as an administrator sees it; the token hash is not part of it.</summary>
public sealed record PlayerPortalSessionEntry(int AccountId, string LoginName, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

public enum PlayerPortalOperationKind { Cera, Mail }

/// <summary>
/// One succeeded player operation. For <see cref="PlayerPortalOperationKind.Cera"/> <see cref="Currency"/> names the
/// currency and <see cref="Amount"/> is how much was added; for <see cref="PlayerPortalOperationKind.Mail"/>
/// <see cref="Currency"/> is null and <see cref="Amount"/> is the attached gold. <see cref="ReceiptJson"/> is opaque here.
/// </summary>
public sealed record PlayerPortalOperation(int AccountId, Guid RequestId, PlayerPortalOperationKind Kind, string? Currency, long Amount,
    string PayloadHash, string ReceiptJson, DateOnly PeriodDay, DateTimeOffset CommittedAt);

/// <summary>Succeeded operations of one game day: how many, and the sum of their amounts.</summary>
public sealed record PlayerPortalUsage(long Count, long Amount);

public sealed record PlayerPortalOperationPage(IReadOnlyList<PlayerPortalOperation> Items, long Total, int Page, int PageSize);
