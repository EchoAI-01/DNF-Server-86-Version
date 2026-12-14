using Dfo.Server.Abstractions.Events;
using Dfo.Server.Data.Events;

namespace Dfo.Server.Application.Events;

internal sealed class NewYearGiftBoxEvent : IManagedEventDeclaration
{
    public static ManagedEventDefinition Definition { get; } = new(132, "new-year-gift-box",
        new(0, "initial", false, "2017新年礼盒", "新年礼盒",
            "控制商城2017新年感恩、庆贺、吉运礼盒的活动显隐与购买开放；账号限购历史永久保存，重开活动不会重置。",
            "", "", null, null),
        SupportsNewSeason: false)
    {
        Calendar = [new() { HasDetail = false }],
    };
}
