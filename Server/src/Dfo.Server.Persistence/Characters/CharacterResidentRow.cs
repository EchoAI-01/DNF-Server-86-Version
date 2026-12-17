using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Persistence.Database;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Characters;

/// <summary>
/// The columns of a <c>characters</c> row that the executor keeps asking about, kept resident.
/// </summary>
/// <remarks>
/// <para>
/// Owner, progress, standing, entry, bonus points and the active skill build were six statements over
/// one row, and moving through a town rewrites that row, so each step made all six read again. Now a
/// change costs one read of the row, and an answer is built again only when its own columns changed:
/// a step changes none of them.
/// </para>
/// <para>
/// Each projection keeps the row condition and narrowing of the statement it replaced: whether a
/// deleted character answers, and that a column read as a 32-bit number fails when it does not fit.
/// </para>
/// </remarks>
internal sealed class CharacterResidentRow(long id) : SqliteResidentRow(id)
{
    public static readonly SqliteResidentShape<CharacterResidentRow> Shape = new(
        "characters",
        """
        SELECT account_id, delete_flag, job, grow_type, level, exp, paid_career_changes, highest_level,
               COALESCE(active_skill_build,0), bonus_sp, bonus_tp, clone_title_item_id, ex_equip_slot_stat,
               user_state, name_tag_item_id, name_tag_expire_time, guild_power_war, guild_level, aura_skin_slot
        FROM characters WHERE character_id=@cid
        """,
        static id => new CharacterResidentRow(id));

    private long accountId;
    private long deleteFlag;
    private long job;
    private long growType;
    private long level;
    private long experience;
    private long paidCareerChanges;
    private long highestLevel;
    private long activeSkillBuild;
    private long bonusSp;
    private long bonusTp;
    private long cloneTitleItemId;
    private long extraEquipSlotStat;
    private long userState;
    private long nameTagItemId;
    private long nameTagExpireTime;
    private long guildPowerWar;
    private long guildLevel;
    private long auraSkinSlot;

    private CharacterProgressRow? progress;
    private CharacterStandingRow? standing;
    private CharacterEntryRow? entry;
    private BonusPointRow? bonus;

    private bool Live => this.Exists && this.deleteFlag == 0;

    /// <summary>Whose character this is, unless deleted.</summary>
    public AccountId? Owner => this.Live ? new AccountId(checked((int)this.accountId)) : null;

    /// <summary>How far along the character is, deleted or not.</summary>
    public CharacterProgressRow? Progress => this.Exists
        ? this.progress ??= new CharacterProgressRow(checked((int)this.level), this.experience)
        : null;

    /// <summary>What the character is, unless deleted.</summary>
    public CharacterStandingRow? Standing => this.Live
        ? this.standing ??= new CharacterStandingRow(
            checked((int)this.job), checked((int)this.growType), checked((int)this.level))
        {
            CareerChange = new(checked((int)this.paidCareerChanges),
                checked((int)Math.Max(this.level, this.highestLevel))),
        }
        : null;

    /// <summary>What the row contributes to an entry, unless deleted.</summary>
    public CharacterEntryRow? Entry => this.Live
        ? this.entry ??= new CharacterEntryRow(
            checked((int)this.accountId), checked((int)this.job), checked((int)this.level),
            this.cloneTitleItemId, this.experience, checked((int)this.extraEquipSlotStat),
            checked((int)this.userState), this.nameTagItemId, this.nameTagExpireTime,
            this.guildPowerWar, checked((int)this.guildLevel), checked((int)this.auraSkinSlot))
        : null;

    /// <summary>The character's bonus points, deleted or not.</summary>
    public BonusPointRow? BonusPoints => this.Exists
        ? this.bonus ??= new BonusPointRow(checked((int)this.bonusSp), checked((int)this.bonusTp))
        : null;

    /// <summary>The active skill build, page 0 when none was chosen, deleted or not.</summary>
    public int? ActiveSkillBuild => this.Exists ? checked((int)this.activeSkillBuild) : null;

    protected override void Fill(SqliteDataReader reader)
    {
        var accountId = reader.GetInt64(0);
        var deleteFlag = reader.GetInt64(1);
        var job = reader.GetInt64(2);
        var growType = reader.GetInt64(3);
        var level = reader.GetInt64(4);
        var experience = reader.GetInt64(5);
        var paidCareerChanges = reader.GetInt64(6);
        var highestLevel = reader.GetInt64(7);
        var activeSkillBuild = reader.GetInt64(8);
        var bonusSp = reader.GetInt64(9);
        var bonusTp = reader.GetInt64(10);
        var cloneTitleItemId = reader.GetInt64(11);
        var extraEquipSlotStat = reader.GetInt64(12);
        var userState = reader.GetInt64(13);
        var nameTagItemId = reader.GetInt64(14);
        var nameTagExpireTime = reader.GetInt64(15);
        var guildPowerWar = reader.GetInt64(16);
        var guildLevel = reader.GetInt64(17);
        var auraSkinSlot = reader.GetInt64(18);

        // Compared with what each answer was built from, not with the fields: those may be half
        // overwritten by a read that failed.
        if (this.progress is { } p && (p.Level != level || p.Experience != experience))
            this.progress = null;
        if (this.standing is { } s
            && (s.Job != job || s.GrowType != growType || s.Level != level
                || s.CareerChange.PaidCount != paidCareerChanges
                || s.CareerChange.HighestLevel != Math.Max(level, highestLevel)))
            this.standing = null;
        if (this.entry is { } e
            && (e.AccountId != accountId || e.Job != job || e.Level != level
                || e.CloneTitleItemId != cloneTitleItemId || e.Experience != experience
                || e.ExtraEquipSlotStat != extraEquipSlotStat || e.UserState != userState
                || e.NameTagItemId != nameTagItemId || e.NameTagExpireTime != nameTagExpireTime
                || e.GuildPowerWar != guildPowerWar || e.GuildLevel != guildLevel
                || e.AuraSkinSlot != auraSkinSlot))
            this.entry = null;
        if (this.bonus is { } b && (b.BonusSp != bonusSp || b.BonusTp != bonusTp))
            this.bonus = null;

        this.accountId = accountId;
        this.deleteFlag = deleteFlag;
        this.job = job;
        this.growType = growType;
        this.level = level;
        this.experience = experience;
        this.paidCareerChanges = paidCareerChanges;
        this.highestLevel = highestLevel;
        this.activeSkillBuild = activeSkillBuild;
        this.bonusSp = bonusSp;
        this.bonusTp = bonusTp;
        this.cloneTitleItemId = cloneTitleItemId;
        this.extraEquipSlotStat = extraEquipSlotStat;
        this.userState = userState;
        this.nameTagItemId = nameTagItemId;
        this.nameTagExpireTime = nameTagExpireTime;
        this.guildPowerWar = guildPowerWar;
        this.guildLevel = guildLevel;
        this.auraSkinSlot = auraSkinSlot;
    }

    protected override void Clear()
    {
        this.progress = null;
        this.standing = null;
        this.entry = null;
        this.bonus = null;
    }
}
