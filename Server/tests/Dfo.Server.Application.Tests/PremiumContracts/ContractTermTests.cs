using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Application.PremiumContracts;

namespace Dfo.Server.Application.Tests.PremiumContracts;

[Trait("Category", "Unit")]
public sealed class ContractTermTests
{
    [Theory]
    [InlineData(99, 160)]
    [InlineData(100, 160)]
    [InlineData(101, 161)]
    public void Extensions_chain_at_the_operation_instant(long previous, long next)
    {
        var at = DateTimeOffset.FromUnixTimeSeconds(100);
        var first = ContractTermRuleService.Decide(previous, TimeSpan.FromMinutes(1), at);
        Assert.Equal(new TermChange(previous, next), first);
        Assert.Equal(new TermChange(next, next + 86400), ContractTermRuleService.Decide(next, TimeSpan.FromDays(1), at));
    }

    [Fact]
    public void Invalid_units_and_configuration_only_entitlements_are_not_purchasable()
    {
        var at = DateTimeOffset.UnixEpoch;
        Assert.Null(ContractTermRuleService.Decide(0, TimeSpan.Zero, at));
        Assert.Null(ContractTermRuleService.Decide(0, TimeSpan.FromTicks(1), at));
        Assert.Null(ContractTermRuleService.Decide(0, TimeSpan.FromSeconds(-1), at));
        Assert.Throws<OverflowException>(() => ContractTermRuleService.Decide(long.MaxValue, TimeSpan.FromSeconds(1), at));
        Assert.False(ContractTermRuleService.CanExtend(PremiumServiceType.BlackDiamond));
        Assert.False(ContractTermRuleService.CanExtend((PremiumServiceType)128));
        Assert.True(ContractTermRuleService.CanExtend((PremiumServiceType)127));
        Assert.True(ContractTermRuleService.CanExtend(PremiumServiceType.AutoRepair));
    }
}
