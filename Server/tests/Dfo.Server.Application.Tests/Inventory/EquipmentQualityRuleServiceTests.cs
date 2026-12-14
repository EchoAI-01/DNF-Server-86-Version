using System.Collections.Frozen;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Application.Inventory;

namespace Dfo.Server.Application.Tests.Inventory;

[Trait("Category", "Unit")]
public sealed class EquipmentQualityRuleServiceTests
{
    private const int WeaponId = 100330502;
    private const int CoatId = 3001;
    private const int RingId = 3002;
    private const int TitleId = 3003;
    private const int AvatarId = 3004;
    private const int KaleidoBlockedWeaponId = 3005;
    private const int ResetAttrBlockedWeaponId = 3006;

    private const int StandardBoxId = 15;
    private const int HighestBoxId = 16;
    private const int RingOnlyBoxId = 17;
    private const int NonBoxMaterialId = 1001;

    private static EquipmentQualityRuleService CreateService() =>
        new(new StubEquipmentSource(), new StubMaterialSource());

    [Theory]
    [InlineData(WeaponId)]
    [InlineData(CoatId)]
    [InlineData(RingId)]
    [InlineData(TitleId)]
    public async Task Carried_equipment_mode_accepts_eligible_equipment_types(int equipmentId)
    {
        var service = CreateService();

        Assert.Equal(456789, await service.RollAsync(equipmentId, StandardBoxId, 456789, default));
        Assert.Equal(999999998, await service.RollAsync(equipmentId, HighestBoxId, 456789, default));
    }

    [Fact]
    public async Task Weapon_only_mode_accepts_weapon_and_rejects_non_weapon_equipment()
    {
        var service = CreateService();

        Assert.Equal(456789, await service.RollAsync(WeaponId, StandardBoxId, 456789, default, weaponOnly: true));
        Assert.Equal(999999998, await service.RollAsync(WeaponId, HighestBoxId, 456789, default, weaponOnly: true));

        Assert.Null(await service.RollAsync(CoatId, StandardBoxId, 456789, default, weaponOnly: true));
        Assert.Null(await service.RollAsync(RingId, StandardBoxId, 456789, default, weaponOnly: true));
        Assert.Null(await service.RollAsync(TitleId, StandardBoxId, 456789, default, weaponOnly: true));
        Assert.Null(await service.RollAsync(AvatarId, StandardBoxId, 456789, default, weaponOnly: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rejects_impossible_contents_restricted_boxes_and_unknown_templates(bool weaponOnly)
    {
        var service = CreateService();

        Assert.Null(await service.RollAsync(KaleidoBlockedWeaponId, StandardBoxId, 456789, default, weaponOnly));
        Assert.Null(await service.RollAsync(ResetAttrBlockedWeaponId, StandardBoxId, 456789, default, weaponOnly));
        Assert.Null(await service.RollAsync(WeaponId, RingOnlyBoxId, 456789, default, weaponOnly));
        Assert.Null(await service.RollAsync(WeaponId, NonBoxMaterialId, 456789, default, weaponOnly));
        Assert.Null(await service.RollAsync(999999, StandardBoxId, 456789, default, weaponOnly));
    }

    [Fact]
    public async Task Rejects_non_positive_and_fixed_random_seeds()
    {
        var service = CreateService();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.RollAsync(WeaponId, StandardBoxId, 0, default, weaponOnly: true).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.RollAsync(WeaponId, StandardBoxId, 999999998, default, weaponOnly: true).AsTask());
    }

    private sealed class StubEquipmentSource : IEquipmentDefinitionSource
    {
        public ValueTask<int> InitializeAsync(CancellationToken ct) => ValueTask.FromResult(7);

        public ValueTask<EquipmentDefinition?> GetEquipmentAsync(int id, CancellationToken ct) =>
            ValueTask.FromResult<EquipmentDefinition?>(id switch
            {
                WeaponId => new(0, 67, 3, "weapon", 35),
                CoatId => new(80, 80, 3, "coat", 100),
                RingId => new(80, 80, 3, "ring", 100),
                TitleId => new(1, 1, 3, "title name", 0),
                AvatarId => new(1, 1, 3, "coat avatar", 0),
                KaleidoBlockedWeaponId => new(80, 80, 3, "weapon", 35)
                {
                    ImpossibleContents = FrozenSet.ToFrozenSet(["kaleido"], StringComparer.Ordinal),
                },
                ResetAttrBlockedWeaponId => new(80, 80, 3, "weapon", 35)
                {
                    ImpossibleContents = FrozenSet.ToFrozenSet(["reset item attr"], StringComparer.Ordinal),
                },
                _ => null,
            });
    }

    private sealed class StubMaterialSource : IEquipmentQualityDefinitionSource
    {
        public ValueTask<EquipmentQualityMaterialDefinition?> FindAsync(int id, CancellationToken ct) =>
            ValueTask.FromResult<EquipmentQualityMaterialDefinition?>(id switch
            {
                StandardBoxId => new(false, null),
                HighestBoxId => new(true, null),
                RingOnlyBoxId => new(false, FrozenSet.ToFrozenSet(["ring"], StringComparer.Ordinal)),
                _ => null,
            });
    }
}
