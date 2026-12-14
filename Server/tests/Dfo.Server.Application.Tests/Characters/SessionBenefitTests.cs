using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.World;
using Dfo.Server.Application.Benefits;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Application.Tests.Characters;

public sealed class SessionBenefitTests
{
    private static readonly CharacterId Id = new(1);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static SelectedSessionIdentity Session(int generation) =>
        SelectedSessionIdentity.Create(new AccountId(1), Id, new NetworkConnectionId("Game:benefit"), generation, 10011);

    [Fact]
    public void Definitions_choose_conflict_expiry_and_independent_instances() => TestGameplay.Run(() =>
    {
        var clock = new AdvanceableTimeProvider(DateTimeOffset.UnixEpoch);
        var ledger = new SessionBenefits(Id, clock);
        var grant = PotionBenefits.Experience(1, Minute);
        Assert.True(ledger.Grant(grant));
        Assert.False(ledger.Grant(grant with { Stacking = BenefitStacking.Reject }));
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(ledger.Grant(PotionBenefits.Experience(2, Minute) with { Stacking = BenefitStacking.Refresh }));
        Assert.Equal(1, Assert.Single(ledger.Read().Effects<SpiritPotionBonus>()).Rate);
        Assert.True(ledger.Grant(grant with { Stacking = BenefitStacking.Extend }));
        clock.Advance(Minute);
        Assert.Single(ledger.Read().Active);
        Assert.True(ledger.Grant(PotionBenefits.Experience(3, Minute)));
        Assert.Equal(3, Assert.Single(ledger.Read().Effects<SpiritPotionBonus>()).Rate);
        var stacked = PotionBenefits.Protection(Minute) with { Stacking = BenefitStacking.Stack };
        Assert.True(ledger.Grant(stacked));
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.True(ledger.Grant(stacked));
        Assert.Equal(2, ledger.Read().Effects<PreventWeakness>().Count());
        clock.Advance(TimeSpan.FromSeconds(40));
        Assert.IsType<PreventWeakness>(Assert.Single(Assert.Single(ledger.Read().Active).Benefit.Effects));
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Empty(ledger.Read().Active);
        Assert.True(ledger.Grant(grant with { Stacking = BenefitStacking.Reject }));
    });

    [Fact]
    public Task Group_replacement_absolute_expiry_and_late_commit_are_isolated() =>
        TestGameplay.RunAsync(async () =>
        {
            var clock = new AdvanceableTimeProvider(DateTimeOffset.UnixEpoch);
            var online = new OnlineCharacterRuntimeDomainService(clock, new OnlineCharacterLocationDomainService());
            online.Begin(Session(1), new CharacterPositionState(1, 0, 0, 0, 0), 100);
            var ledger = online.BenefitsOf(Session(1))!;
            var first = PotionBenefits.Protection(Minute) with { Group = "shared" };
            Assert.True(ledger.Grant(first));
            var second = PotionBenefits.Experience(2, Minute);
            Assert.True(ledger.Grant(second with { Group = "shared", Duration = null,
                Benefit = second.Benefit with { EndsAt = clock.GetUtcNow().AddSeconds(3) } }));
            Assert.Empty(ledger.Read().Effects<PreventWeakness>());
            clock.Advance(TimeSpan.FromSeconds(3));
            Assert.Empty(ledger.Read().Active);

            var scope = TestRequired.TransactionScope();
            await using var tx = scope.Begin();
            Assert.True(ledger.Grant(first, scope.Current));
            online.EndExact(Session(1));
            online.Begin(Session(2), new CharacterPositionState(1, 0, 0, 0, 0), 100);
            await tx.CommitAsync(default);
            Assert.Empty(online.BenefitsOf(Session(2))!.Read().Active);
        });

    [Fact]
    public Task Counts_and_expiry_are_transactional_and_do_not_consume_unlimited_effects() =>
        TestGameplay.RunAsync(async () =>
        {
            var scope = TestRequired.TransactionScope();
            var clock = new AdvanceableTimeProvider(DateTimeOffset.UnixEpoch);
            var ledger = new SessionBenefits(Id, clock);
            var grant = new SessionGrant(new GameplayBenefit("charge", "test", 0, new PreventWeakness())
                { RemainingUses = 2 }, BenefitStacking.Reject, Minute);
            Assert.True(ledger.Grant(grant));
            Assert.True(ledger.Grant(PotionBenefits.Protection(Minute)));
            await using (scope.Begin())
            {
                Assert.True(ledger.TryConsume<PreventWeakness>(scope.Current!));
                Assert.True(ledger.TryConsume<PreventWeakness>(scope.Current!));
                Assert.False(ledger.TryConsume<PreventWeakness>(scope.Current!));
                Assert.Single(ledger.Read(scope.Current).Active);
            }
            Assert.Equal(2, ledger.Read().Active.Length);
            await using (var tx = scope.Begin())
            {
                Assert.True(ledger.TryConsume<PreventWeakness>(scope.Current!));
                await tx.CommitAsync(default);
            }
            Assert.Equal(1, ledger.Read().Active.Single(e => e.Benefit.Key == "charge").Benefit.RemainingUses);
            clock.Advance(Minute);
            await using (scope.Begin()) Assert.False(ledger.TryConsume<PreventWeakness>(scope.Current!));
            Assert.Empty(ledger.Read().Active);
        });

    [Fact]
    public Task Immunity_prevents_new_penalties_only_and_is_not_rechecked_on_retry() =>
        TestGameplay.RunAsync(async () =>
        {
            var clock = new AdvanceableTimeProvider(DateTimeOffset.UnixEpoch);
            var online = new OnlineCharacterRuntimeDomainService(clock, new OnlineCharacterLocationDomainService());
            var session = Session(1);
            online.Begin(session, new CharacterPositionState(1, 0, 0, 0, 0), 100);
            var character = new CurrentCharacterStub { Id = Id, Progress = new(20, 0) };
            var service = new WeaknessDomainService(CurrentCharacterStub.Domain(character),
                new WeaknessRuleService(new ConfigurationBuilder().Build()), NullLogger<WeaknessDomainService>.Instance,
                TestRequired.TransactionScope(), null!, online);
            var weakness = service.For(Id);
            var ledger = online.BenefitsOf(session)!;
            Assert.True(ledger.Grant(PotionBenefits.Protection(Minute)));
            character.ProgressReader = () => throw new IOException("unavailable");
            await weakness.SetWeakness();
            clock.Advance(Minute);
            character.ProgressReader = null;
            Assert.Empty(await service.RetryPendingWeakness(default));
            Assert.Equal(100, weakness.Value);
            character.ProgressReader = () => throw new IOException("unavailable");
            await weakness.SetWeakness();
            Assert.True(ledger.Grant(PotionBenefits.Protection(Minute)));
            character.ProgressReader = null;
            Assert.Equal([Id], await service.RetryPendingWeakness(default));
            Assert.True(weakness.Value < 100);
            await weakness.SetWeakness();
            Assert.True(weakness.Value < 100);
            Assert.True(online.EndExact(session));
            online.Begin(Session(2), new CharacterPositionState(1, 0, 0, 0, 0), 100);
            Assert.Null(online.BenefitsOf(session));
            Assert.Empty(online.BenefitsOf(Session(2))!.Read().Active);
        });
}
