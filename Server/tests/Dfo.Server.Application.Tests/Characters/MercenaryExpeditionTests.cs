using Dfo.Server.Abstractions.Administration;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Application.Characters;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Application.Tests.Characters;

[Trait("Category", "Unit")]
public sealed class MercenaryExpeditionTests
{
    [Fact]
    public async Task Roster_dispatch_and_reward_snapshot_use_character_progression()
    {
        var account = new AccountId(7);
        var roster = TestRequired.Absent<ICharacterTable>((method, args) => method.Name switch
        {
            nameof(ICharacterTable.ReadSummariesByAccountAsync) => ValueTask.FromResult<IReadOnlyList<CharacterSummaryRow>>(
            [
                new(71, 0, "A"u8.ToArray(), 0, 0, 1, 0, 0),
                new(72, 1, "B"u8.ToArray(), 0, 0, 86, 0, 0),
            ]),
            nameof(ICharacterTable.FindOwnerAsync) => ValueTask.FromResult<AccountId?>(
                ((CharacterId)args![0]!).Value is 71 or 72 ? account : new AccountId(8)),
            _ => null,
        });
        var characters = TestRequired.Absent<ICharacterDomainService>((method, args) =>
            method.Name == nameof(ICharacterDomainService.Get)
                ? Character(((CharacterId)args![0]!).Value)
                : null);
        var inserted = new List<MercenaryAssignment>();
        var store = TestRequired.Absent<IMercenaryExpeditionDomainStore>((method, args) =>
        {
            if (method.Name != nameof(IMercenaryExpeditionDomainStore.TryInsertAsync))
                return null;
            inserted.Add((MercenaryAssignment)args![1]!);
            return ValueTask.FromResult(true);
        });
        var service = new MercenaryExpeditionDomainService(roster, characters, store, new(new Content()),
            TestRequired.Absent<IGmMailRuleService>(), TestRequired.Absent<IItemDeliveryDomainService>(), TimeProvider.System,
            NullLogger<MercenaryExpeditionDomainService>.Instance);

        Assert.Equal(71, Assert.Single(await service.ReadAsync(account, default)).CharacterId);
        Assert.False(await service.DispatchAsync(account, new(72), 0, 0, default));
        Assert.False(await service.DispatchAsync(account, new(73), 0, 0, default));
        Assert.True(await service.DispatchAsync(account, new(71), 0, 0, default));
        Assert.Equal(85, Assert.Single(inserted).Level);
    }

    [Fact]
    public void Reward_replays_the_hit_group_and_item_boundaries()
    {
        const int seed = 47;
        var draws = new Random(seed);
        var hit = draws.Next(10_000);
        var groupBoundary = (int)draws.NextInt64(1000);
        var itemBoundary = (int)draws.NextInt64(1000);
        var areas = new MercenaryArea[]
        {
            new(12, 70, true,
            [
                new(-1, [new(99, 1)]),
                new(groupBoundary, [new(98, 1)]),
                new(1000 - groupBoundary, [new(97, 0), new(96, itemBoundary), new(3, 1000 - itemBoundary)]),
            ]),
        };
        var assignment = new MercenaryAssignment(71, 85, 0, 0, 0, 7200, 3600, 1);
        MercenaryExpeditionRuleService Rules(int chance) => new(TestRequired.Absent<IMercenaryExpeditionContentSource>(
            (method, _) => method.Name == nameof(IMercenaryExpeditionContentSource.Read)
                ? new MercenaryContent(3600, [], areas, [new(70, 345, chance)])
                : null));

        Assert.Equal((345, (int?)null), Rules(hit).CalculateReward(assignment, 3600, seed));
        Assert.Equal((345, (int?)3), Rules(hit + 1).CalculateReward(assignment, 3600, seed));
        Assert.Equal((345, (int?)3), Rules(hit + 1).CalculateReward(assignment, 3600, seed));
        Assert.Equal((0, (int?)null), Rules(hit + 1).CalculateReward(assignment, 3599, seed));
        Assert.Equal((345, (int?)null), Rules(hit + 1).CalculateReward(assignment with { Area = 1 }, 3600, seed));
    }

    private static ICharacter Character(int id) => TestRequired.Absent<ICharacter>((method, _) =>
        method.Name == nameof(ICharacter.ProgressAsync)
            ? ValueTask.FromResult<CharacterProgressionState?>(new(id == 71 ? (byte)85 : (byte)69, 0))
            : null);

    private sealed class Content : IMercenaryExpeditionContentSource
    {
        public MercenaryContent Read() => new(3600, [new(2, 1.3)], [new(12, 70, true, [])], [new(70, 345, 225)]);
    }
}
