using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Infrastructure.Content;
using Xunit;
using Xunit;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class AuctionItemCategoryTests
{
    [SkippableFact]
    public async Task Real_archive_classifies_the_growth_swordman_weapons_by_their_folders()
    {
        var options = new PvfContentOptions();
        Skip.If(options.ResolveArchivePath() is null, "Script.pvf unavailable; set PVF_ARCHIVE_PATH.");
        using var provider = new PvfArchiveProvider(options);
        var source = new PvfAuctionItemDefinitionSource(provider);

        var shortSword = await source.GetAsync(100330709, default);
        var greatsword = await source.GetAsync(100330710, default);
        var club = await source.GetAsync(100330711, default);
        var katana = await source.GetAsync(100330712, default);
        var beamSword = await source.GetAsync(100330713, default);
        Assert.Equal(AuctionWeaponKind.ShortSword, shortSword!.Category.Weapon);
        Assert.Equal(AuctionWeaponKind.Greatsword, greatsword!.Category.Weapon);
        Assert.Equal(AuctionWeaponKind.Club, club!.Category.Weapon);
        Assert.Equal(AuctionWeaponKind.Katana, katana!.Category.Weapon);
        Assert.Equal(AuctionWeaponKind.BeamSword, beamSword!.Category.Weapon);
        Assert.All(new[] { shortSword, greatsword, club, katana, beamSword }, item =>
        {
            Assert.Equal(AuctionEquipmentSlot.Weapon, item.Category.Slot);
            Assert.True(item.Category.Jobs.HasFlag(AuctionJobGroup.Swordman));
        });
    }

    [Fact]
    public void Weapon_folders_name_the_client_leaf_and_usable_jobs_name_the_family()
    {
        var greatsword = PvfAuctionItemDefinitionSource.CategoryOf(
            "character/swordman/weapon/hsword/100330710.equ", ["[swordman]", "[demonic swordman]", "[at swordman]"]);
        Assert.Equal(AuctionWeaponKind.Greatsword, greatsword.Weapon);
        Assert.Equal(AuctionEquipmentSlot.Weapon, greatsword.Slot);
        Assert.True(greatsword.Jobs.HasFlag(AuctionJobGroup.Swordman));

        Assert.Equal(AuctionWeaponKind.Katana, PvfAuctionItemDefinitionSource.CategoryOf(
            "character/swordman/weapon/katana/100330712.equ", ["[swordman]"]).Weapon);
        Assert.Equal(AuctionWeaponKind.ShortSword, PvfAuctionItemDefinitionSource.CategoryOf(
            "character/swordman/weapon/ssword/100330709.equ", null).Weapon);
        Assert.Equal(AuctionWeaponKind.BeamSword, PvfAuctionItemDefinitionSource.CategoryOf(
            "character/swordman/weapon/beamsword/100330713.equ", null).Weapon);
        Assert.Equal(AuctionWeaponKind.BoxGlove, PvfAuctionItemDefinitionSource.CategoryOf(
            "character/fighter/weapon/boxglove/bglove_01.equ", ["[fighter]"]).Weapon);
        Assert.Equal(AuctionWeaponKind.Halberd, PvfAuctionItemDefinitionSource.CategoryOf(
            "character/demoniclancer/weapon/halberd/halberd_01.equ", ["[demonic lancer]"]).Weapon);
    }

    [Fact]
    public void Armor_material_and_slot_come_from_the_common_item_folder()
    {
        var clothCoat = PvfAuctionItemDefinitionSource.CategoryOf(
            "character/common/jacket/cloth/coat_01.equ", ["[all]"]);
        Assert.Equal(AuctionArmorMaterial.Cloth, clothCoat.Material);
        Assert.Equal(AuctionEquipmentSlot.Jacket, clothCoat.Slot);
        Assert.Equal(AuctionJobGroup.All, clothCoat.Jobs);

        var plateShoes = PvfAuctionItemDefinitionSource.CategoryOf(
            "character/common/shoes/plate/shoes_01.equ", null);
        Assert.Equal(AuctionArmorMaterial.Plate, plateShoes.Material);
        Assert.Equal(AuctionEquipmentSlot.Shoes, plateShoes.Slot);
    }

    [Fact]
    public void Accessories_and_titles_are_leaf_slots()
    {
        Assert.Equal(AuctionEquipmentSlot.Amulet, PvfAuctionItemDefinitionSource.CategoryOf(
            "character/common/amulet/amulet_01.equ", null).Slot);
        Assert.Equal(AuctionEquipmentSlot.Ring, PvfAuctionItemDefinitionSource.CategoryOf(
            "character/common/ring/ring_01.equ", null).Slot);
        Assert.Equal(AuctionEquipmentSlot.Wrist, PvfAuctionItemDefinitionSource.CategoryOf(
            "character/common/wrist/wrist_01.equ", null).Slot);
        Assert.Equal(AuctionEquipmentSlot.Title, PvfAuctionItemDefinitionSource.CategoryOf(
            "character/common/title/title_01.equ", null).Slot);
    }
}
