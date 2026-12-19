using System.Text.Json;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Data.Events;

namespace Dfo.Server.Application.Events.Features.Amplification;

public sealed class AmplificationEvent : IManagedEventDeclaration, IManagedEventParameters, IManagedEventDynamicSurface
{
    // Server-owned calendar entry. The character buff uses a separate PVF identifier.
    public static ManagedEventDefinition Definition { get; } = new(61038, "npc-amplification",
        new(0, "initial", false, "增幅活动", "增幅活动", "保护命中时保留原等级和保护券，仍消耗金币和材料。",
            "", "", null, null), SupportsNewSeason: false)
    {
        Calendar = [new()]
    };

    public JsonElement ConfigureParameters(JsonElement? submitted)
    {
        var (bonus, protection) = Read(submitted);
        return JsonSerializer.SerializeToElement(new { successBonusPoints = bonus, failureProtectionPercent = protection });
    }

    public JsonElement? DescribeParameters(EventConfiguration configuration) => configuration.Parameters;

    internal static (int Bonus, int Protection) Read(JsonElement? parameters)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } value
            || !value.TryGetProperty("successBonusPoints", out var bonus) || bonus.ValueKind != JsonValueKind.Number
            || !bonus.TryGetInt32(out var n) || n is < 0 or > 100
            || !value.TryGetProperty("failureProtectionPercent", out var protection) || protection.ValueKind != JsonValueKind.Number
            || !protection.TryGetInt32(out var x) || x is < 0 or > 100)
            throw new ArgumentException("增幅成功率加成和失败保护概率均须为 0 至 100 的整数。");
        return (n, x);
    }

    public EventInfo[] ProjectCalendar(EventConfiguration configuration, EventInfo[] declared)
    {
        var (bonus, protection) = Read(configuration.Parameters);
        var description = $"普通 NPC 增幅成功率增加 {bonus} 个百分点，失败时有 {protection}% 概率免除掉级或损毁。";
        return [declared[0] with { Description = description + configuration.Description }];
    }
}
