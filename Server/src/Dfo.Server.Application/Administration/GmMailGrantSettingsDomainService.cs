using System.Text.Json;
using System.Text.Json.Serialization;
using Dfo.Server.Abstractions.Administration;
using Dfo.Server.Data.Administration;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Administration;

/// <summary>Reads, validates and saves the per-item single-grant ceilings of the GM official mail.</summary>
internal sealed class GmMailGrantSettingsDomainService(IGmMailGrantSettingsPersistence persistence, IGmMailRuleService rules,
    IGmAccessDomainService access, IGmAuditDomainService audit, TimeProvider clock,
    ILogger<GmMailGrantSettingsDomainService> logger) : IGmMailGrantSettingsDomainService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = false,
    };

    public async ValueTask<GmMailGrantSettings> EffectiveAsync(CancellationToken token)
    {
        var stored = await persistence.ReadAsync(token).ConfigureAwait(false);
        if (stored is null) return GmMailGrantSettings.Empty;
        GmMailGrantSettings settings;
        try { settings = rules.NormalizeGrantSettings(Parse(stored.Input)); }
        catch (Exception error) when (error is JsonException or GmMailException)
        {
            // A send keeps the shared ceiling instead of failing on a row only an administrator can repair.
            logger.LogWarning(error, "GM mail grant settings are malformed; every item keeps the default single-grant ceiling.");
            return GmMailGrantSettings.Empty;
        }
        return settings;
    }

    public async ValueTask<GmMailGrantSettingsView> ReadAsync(string secret, CancellationToken token)
    {
        await AuthorizeAsync(secret, token).ConfigureAwait(false);
        var stored = await persistence.ReadAsync(token).ConfigureAwait(false);
        if (stored is null) return new(0, [], null, null);
        GmMailGrantSettings settings;
        try { settings = rules.NormalizeGrantSettings(Parse(stored.Input)); }
        catch (Exception error) when (error is JsonException or GmMailException)
        {
            // The stored revision stays in the answer so the page can overwrite the row instead of being stuck in a conflict.
            logger.LogWarning(error, "GM mail grant settings are malformed at revision {Revision}; the page reads them as empty.", stored.Revision);
            return new(stored.Revision, [], stored.UpdatedAt, stored.UpdatedBy);
        }
        return new(stored.Revision, await rules.DescribeGrantLimitsAsync(settings, token).ConfigureAwait(false), stored.UpdatedAt, stored.UpdatedBy);
    }

    public async ValueTask<GmMailGrantSettingsView> SaveAsync(string secret, GmMailGrantSettingsChange change, CancellationToken token)
    {
        await persistence.AcquireWriteAsync(token).ConfigureAwait(false);
        var actor = await AuthorizeAsync(secret, token).ConfigureAwait(false);
        if (change.ExpectedRevision < 0) throw new GmMailException(GmMailRefusal.Invalid, "设置版本无效。");
        var settings = rules.NormalizeGrantSettings(new(change.Limits));
        var at = clock.GetUtcNow();
        if (!await persistence.SaveAsync(change.ExpectedRevision, JsonSerializer.Serialize(settings, Json), at, actor.LoginName, token).ConfigureAwait(false))
            throw new GmMailException(GmMailRefusal.Conflict, "发放上限已在另一页面改变，请重新读取后再保存。");
        await audit.AppendAsync(new(Guid.NewGuid().ToString("N"), at, "ChangeMailGrantLimits", actor.Id, actor.LoginName, "单物品发放上限",
            "Succeeded", $"配置 {settings.Limits.Count} 条；版本 {checked(change.ExpectedRevision + 1)}"), token).ConfigureAwait(false);
        return await ReadAsync(secret, token).ConfigureAwait(false);
    }

    private async ValueTask<GmIdentity> AuthorizeAsync(string secret, CancellationToken token)
    {
        // The ceilings decide how much one mail may hand out, so only a full administrator may read or change them.
        var actor = await access.IdentifyAsync(secret, token).ConfigureAwait(false)
            ?? throw new GmMailException(GmMailRefusal.Unauthorized, "会话已失效，请重新登录。");
        if (!actor.Permissions.HasFlag(GmPermission.All)) throw new GmMailException(GmMailRefusal.Forbidden, "仅全权限管理员可管理邮件发放上限。");
        return actor;
    }

    private static GmMailGrantSettings Parse(string input) =>
        JsonSerializer.Deserialize<GmMailGrantSettings>(input, Json) ?? throw new JsonException("邮件发放上限配置为空。");
}
