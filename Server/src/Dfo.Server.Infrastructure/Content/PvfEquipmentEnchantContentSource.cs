using Dfo.Pvf.Schema;
using Dfo.Pvf;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.ExpertJobs;

namespace Dfo.Server.Infrastructure.Content;

internal sealed partial class PvfEquipmentEnchantContentSource(PvfArchiveProvider provider)
    : IEquipmentEnchantContentSource, IMonsterCardUpgradeDefinitionSource, IMonsterCardCompoundDefinitionSource, IContentWarmup
{
    private static class Fields
    {
        internal static readonly PvfField<IReadOnlyList<int>> TargetItemIdField = PvfField.Int32List("[target item id]", optional: true);
        internal static readonly PvfField<IReadOnlyList<int>> BeadLimitedUsableItemField = PvfField.Int32List("[bead limited usable item]", optional: true);

        internal static readonly PvfField<IReadOnlyList<PvfToken>> StackableTypeField = PvfField.Tokens("[stackable type]", optional: true);
        internal static readonly PvfField<int> MonsterCardIdField = PvfField.Int32("[monster card id]", optional: true);
        internal static readonly PvfField<string> ItemCategoryField = PvfField.String("[item category]", optional: true);
        internal static readonly PvfField<IReadOnlyList<PvfToken>> EquipmentTypeField = PvfField.Tokens("[equipment type]", optional: true);
        internal static readonly PvfField<IReadOnlyList<string>> StringDataField = PvfField.Strings("[string data]", optional: true);
        internal static readonly PvfField<int> EnchantIndexField = PvfField.Int32("[enchant index]", optional: true);
        internal static readonly PvfField<IReadOnlyList<string>> UnableUseRarityField = PvfField.Strings("[unable use rarity]", optional: true);
        internal static readonly PvfField<int> RarityField = PvfField.Int32("[rarity]", optional: true);
        internal static readonly PvfField<int> SubTypeField = PvfField.Int32("[sub type]", optional: true);
    }

    private readonly Lock gate = new();
    private Dictionary<int, string>? stackables;
    private Dictionary<int, string>? equipment;
    private readonly Dictionary<(int Bead, int Target), EquipmentEnchantDefinition?> cache = [];
    private readonly Dictionary<int, IReadOnlyList<string>> gemEffects = [];
    private readonly Dictionary<int, MonsterCardContent?> monsterCards = [];
    private MonsterCardUpgradeDefinition? cardUpgrade;
    private IReadOnlyDictionary<int, HashSet<int>>? expertBeadCards;

    // Explicit: the class already has a private Name(archive, token) helper.
    string Dfo.Server.Abstractions.Content.IContentWarmup.Name => "equipment-enchant-index";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var archive = provider.Archive;
            StackablesIndex(archive);
            EquipmentIndex(archive);
            cardCompound ??= ReadCardCompound();
            expertBeadCards ??= PvfExpertJobDefinitionSource.ReadExpertBeadCards(archive);
            return ValueTask.FromResult(stackables.Count + equipment.Count + expertBeadCards.Count);
        }
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(stackables))]
    private void StackablesIndex(Dfo.Pvf.PvfArchive archive)
    {
        stackables ??= Paths(archive, "stackable/stackable.lst");
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(equipment))]
    private void EquipmentIndex(Dfo.Pvf.PvfArchive archive)
    {
        equipment ??= Paths(archive, "equipment/equipment.lst");
    }

    public ValueTask<EquipmentEnchantDefinition?> ResolveAsync(
        int beadItemId, int equipmentItemId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var key = (beadItemId, equipmentItemId);
            if (!cache.TryGetValue(key, out var result))
                cache[key] = result = Read(key);
            return ValueTask.FromResult(result);
        }
    }

    public ValueTask<IReadOnlyList<string>> GuardianGemEffectsAsync(int itemId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (!gemEffects.TryGetValue(itemId, out var effects))
                gemEffects[itemId] = effects = ReadGuardianGemEffects(itemId);
            return ValueTask.FromResult(effects);
        }
    }

    private IReadOnlyList<string> ReadGuardianGemEffects(int itemId)
    {
        var archive = provider.Archive;
        StackablesIndex(archive);
        if (!stackables.TryGetValue(itemId, out var relative))
            return [];
        var sections = PvfDocument.TryOpen(archive, "stackable/" + relative, PvfPreamble.Ignore)?.Sections ?? [];
        var type = sections.FirstOrDefault(section => section.Name == "[stackable type]");
        if (type is not { Values.Count: > 0 } || Name(archive, type.Values[0]) != "flag gem")
            return [];
        var effects = sections.SkipWhile(section => section.Name != "[enchant]").Skip(1).ToArray();
        if (!effects.Any(section => section.Name == "[/enchant]"))
            return [];
        return effects.TakeWhile(section => section.Name != "[/enchant]").Select(section => section.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public ValueTask<bool> ValidateExpertCardAsync(int cardItemId, byte upgradeCount, int? equipmentItemId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
            return ValueTask.FromResult(ValidateExpertCard(provider.Archive, cardItemId, upgradeCount, equipmentItemId));
    }

    public ValueTask<MonsterCardUpgradeDefinition?> GetUpgradeDefinitionAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (cardUpgrade is not null) return ValueTask.FromResult<MonsterCardUpgradeDefinition?>(cardUpgrade);
            var archive = provider.Archive;
            if (PvfExpertJobDefinitionSource.DefinitionPath(archive, ExpertJobType.Enchanter) is not { } path
                || PvfDocument.TryOpen(archive, path)?.AtRoot() is not { } doc)
                return ValueTask.FromResult<MonsterCardUpgradeDefinition?>(null);
            var multiplier = doc.Read(PvfField.Int32("[monster card upgrade calculate const]", optional: true));
            var cost = doc.Read(PvfField.Int32("[card upgrade cost]", optional: true));
            if (multiplier <= 0 || cost < 0 || !doc.Sections.Any(section => section.Name == "[card upgrade cost]"))
                return ValueTask.FromResult<MonsterCardUpgradeDefinition?>(null);
            return ValueTask.FromResult<MonsterCardUpgradeDefinition?>(cardUpgrade = new(multiplier, cost));
        }
    }

    public ValueTask<MonsterCardUpgradeItem?> GetCardAsync(int itemId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
            return ValueTask.FromResult(GetCachedMonsterCard(itemId) is { UpgradeRanks: { } ranks } card
                ? new MonsterCardUpgradeItem(card.Rarity, ranks) : null);
    }

    private MonsterCardContent? GetCachedMonsterCard(int itemId)
    {
        if (!monsterCards.TryGetValue(itemId, out var card))
            monsterCards[itemId] = card = ReadMonsterCard(itemId);
        return card;
    }

    private MonsterCardContent? ReadMonsterCard(int itemId)
    {
        var archive = provider.Archive;
        StackablesIndex(archive);
        if (!stackables.TryGetValue(itemId, out var path)
            || PvfDocument.TryOpen(archive, "stackable/" + path, PvfPreamble.Ignore) is not { } card)
            return null;
        var root = card.AtRoot();
        if (!IsMonsterCard(archive, root.Sections)) return null;
        var rarity = root.Read(PvfField.Int32("[rarity]"));
        if (rarity is < 0 or > 3) return null;
        var ranks = ReadDeclaredEnchantRanks(card.Sections);
        return new(rarity, ranks is { Length: 0 } ? [(byte)0] : ranks);
    }

    private sealed record MonsterCardContent(int Rarity, IReadOnlyList<byte>? UpgradeRanks);

    public ValueTask<EquipmentEnchantDefinition?> ResolveExpertBeadAsync(int beadItemId, byte upgradeCount,
        int? equipmentItemId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var archive = provider.Archive;
            StackablesIndex(archive);
            if (!stackables.TryGetValue(beadItemId, out var path)
                || PvfDocument.TryOpen(archive, "stackable/" + path, PvfPreamble.Ignore)?.AtRoot() is not { } bead
                || !IsBead(archive, bead.Sections)
                || equipmentItemId is { } target && !AllowsBeadTarget(bead.Sections, target))
                return ValueTask.FromResult<EquipmentEnchantDefinition?>(null);
            expertBeadCards ??= PvfExpertJobDefinitionSource.ReadExpertBeadCards(archive);
            var declaredCard = PvfSections.SingleInt32(archive, bead.Sections, Fields.MonsterCardIdField,
                PvfRepeats.AsUndeclared, "equipment");
            return ValueTask.FromResult<EquipmentEnchantDefinition?>(
                declaredCard is { } card && expertBeadCards.TryGetValue(beadItemId, out var candidates) && candidates.Contains(card)
                && ValidateExpertCard(archive, card, upgradeCount, equipmentItemId)
                    ? new(beadItemId, card) : null);
        }
    }

    private EquipmentEnchantDefinition? Read((int Bead, int Target) key)
    {
        var archive = provider.Archive;
        StackablesIndex(archive);
        EquipmentIndex(archive);
        if (!stackables.TryGetValue(key.Bead, out var beadPath)
            || !equipment.TryGetValue(key.Target, out var targetPath)) return null;

        var bead = PvfDocument.TryOpen(archive, "stackable/" + beadPath, PvfPreamble.Ignore)?.AtRoot().Sections ?? [];
        var cardIds = ReadMonsterCardIds(bead);
        if (!IsBead(archive, bead) || cardIds is null || !AllowsBeadTarget(bead, key.Target)) return null;

        var targetDoc = PvfDocument.TryOpen(archive, "equipment/" + targetPath, PvfPreamble.Ignore);
        if (targetDoc is null) return null;
        var targetRoot = targetDoc.AtRoot().Sections;
        var equipmentType = PvfSections.Single(targetRoot, Fields.EquipmentTypeField, PvfRepeats.AsUndeclared, "equipment");
        if (equipmentType is null || equipmentType.Values.Count is < 1 or > 2
            || !equipmentType.Values[0].IsString
            || equipmentType.Values.Count == 2 && equipmentType.Values[1].Kind != PvfTokenKind.Int32)
            return null;
        var targetType = Name(archive, equipmentType.Values[0]);
        if (targetType.Length == 0 || targetType == "creature" && IsCreatureEgg(targetRoot))
            return null;

        foreach (var cardId in cardIds.Distinct())
        {
            if (!stackables.TryGetValue(cardId, out var cardPath)) return null;
            var cardDoc = PvfDocument.TryOpen(archive, "stackable/" + cardPath, PvfPreamble.Ignore);
            if (cardDoc is null) return null;
            var cardRoot = cardDoc.AtRoot().Sections;
            var stringData = PvfSections.Single(cardRoot, Fields.StringDataField, PvfRepeats.AsUndeclared, "equipment");
            if (!(IsMonsterCard(archive, cardRoot) || IsExpertEnchantMaterialCard(archive, cardRoot))
                || stringData is null || stringData.Values.Count < 2 || stringData.Values.Any(token => !token.IsString)
                || !HasSupportedEnchantIndex(cardDoc.Sections)
                || !AllowsTargetRarity(archive, cardRoot, targetRoot)
                || !stringData.Values.Skip(1).Any(token => Name(archive, token) == targetType))
                return null;
        }

        return new EquipmentEnchantDefinition(key.Bead, cardIds[0])
        {
            CandidateCardItemIds = Array.AsReadOnly(cardIds)
        };
    }

    private bool ValidateExpertCard(PvfArchive archive, int cardItemId, byte upgradeCount, int? equipmentItemId)
    {
        StackablesIndex(archive);
        if (!stackables.TryGetValue(cardItemId, out var path)
            || PvfDocument.TryOpen(archive, "stackable/" + path, PvfPreamble.Ignore) is not { } card)
            return false;
        var sections = card.AtRoot().Sections;
        var monsterCard = IsMonsterCard(archive, sections);
        var material = IsExpertEnchantMaterialCard(archive, sections);
        var allowed = PvfSections.Single(sections, Fields.StringDataField, PvfRepeats.AsUndeclared, "card");
        if (allowed is null || allowed.Values.Count < 2 || allowed.Values.Any(token => !token.IsString))
            return false;
        var ranks = ReadDeclaredEnchantRanks(card.Sections);
        if (ranks is null || !(monsterCard || material && ranks.Length != 0)
            || (ranks.Length == 0 ? upgradeCount != 0 : !ranks.Contains(upgradeCount)))
            return false;
        if (equipmentItemId is not { } targetId) return true;
        EquipmentIndex(archive);
        if (!equipment.TryGetValue(targetId, out var targetPath)
            || PvfDocument.TryOpen(archive, "equipment/" + targetPath, PvfPreamble.Ignore)?.AtRoot() is not { } target)
            return false;
        if (!AllowsTargetRarity(archive, sections, target.Sections))
            return false;
        var equipmentType = PvfSections.Single(target.Sections, Fields.EquipmentTypeField, PvfRepeats.AsUndeclared, "equipment");
        if (equipmentType is null || equipmentType.Values.Count is < 1 or > 2
            || !equipmentType.Values[0].IsString || equipmentType.Values.Count == 2
                && equipmentType.Values[1].Kind != PvfTokenKind.Int32)
            return false;
        var targetType = Name(archive, equipmentType.Values[0]);
        return targetType.Length > 0
            && !(targetType == "creature" && IsCreatureEgg(target.Sections))
            && allowed.Values.Skip(1).Any(token => Name(archive, token) == targetType);
    }

    internal static bool IsMagicStoneBead(PvfArchive archive, string path, Func<int, string?> resolveCard)
    {
        var item = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.AtRoot().Sections ?? [];
        if (!IsBead(archive, item)
            || PvfSections.SingleInt32(archive, item, Fields.MonsterCardIdField, PvfRepeats.AsUndeclared, path) is not { } cardId
            || resolveCard(cardId) is not { } cardPath
            || PvfDocument.TryOpen(archive, cardPath, PvfPreamble.Ignore) is not { } card)
            return false;
        var sections = card.AtRoot().Sections;
        var targets = PvfSections.Single(sections, Fields.StringDataField, PvfRepeats.AsUndeclared, cardPath);
        return IsMonsterCard(archive, sections) && HasSupportedEnchantIndex(card.Sections)
            && targets is not null && targets.Values.Skip(1).Any(token => Name(archive, token) == "magic stone");
    }

    private static bool IsMonsterCard(PvfArchive archive, IReadOnlyList<PvfSection> sections)
    {
        var category = PvfSections.Single(sections, Fields.ItemCategoryField, PvfRepeats.AsUndeclared, "card");
        var name = category is null ? "" : string.Join(' ', category.Values.Select(token => Name(archive, token)));
        return name == "monster card" || name.StartsWith("monster card ", StringComparison.Ordinal);
    }

    private static bool IsExpertEnchantMaterialCard(PvfArchive archive, IReadOnlyList<PvfSection> sections)
    {
        var type = PvfSections.Single(sections, Fields.StackableTypeField, PvfRepeats.AsUndeclared, "card");
        return type?.Values is [var name, { Kind: PvfTokenKind.Int32, Value: 1 }]
            && Name(archive, name) == "material expert job";
    }

    private static bool AllowsTargetRarity(PvfArchive archive, IReadOnlyList<PvfSection> cardRoot, IReadOnlyList<PvfSection> targetRoot)
    {
        var declarations = cardRoot.Where(section => section.Name == Fields.UnableUseRarityField.Name).ToArray();
        if (declarations.Length == 0) return true;
        if (declarations.Length > 1 || declarations[0].Values.Count == 0
            || declarations[0].Values.Any(token => !token.IsString))
            return false;
        var tokens = declarations[0].Values.Select(token => Name(archive, token)).ToArray();
        var targetRarity = PvfSections.SingleInt32(archive, targetRoot, Fields.RarityField, PvfRepeats.AsUndeclared, "equipment");
        return AllowsTargetRarity(tokens, targetRarity, IsLegacyEquipment(archive, targetRoot));
    }

    internal static bool AllowsTargetRarity(IReadOnlyList<string> unableUseRarityTokens, int? targetRarity, bool targetIsLegacy)
    {
        if (unableUseRarityTokens.Count == 0) return false;
        var forbidden = new HashSet<int>();
        var forbidRareNormal = false;
        var forbidRareLegacy = false;
        for (var i = 0; i < unableUseRarityTokens.Count; i++)
        {
            var token = unableUseRarityTokens[i];
            if (!PvfEquipmentReinforcementDefinitionSource.Rarities.TryGetValue(token, out var rarity))
                return false;
            if (rarity == 2)
            {
                var qualified = false;
                while (i + 1 < unableUseRarityTokens.Count
                    && unableUseRarityTokens[i + 1] is "normal" or "legacy")
                {
                    qualified = true;
                    i++;
                    if (unableUseRarityTokens[i] == "normal") forbidRareNormal = true;
                    else forbidRareLegacy = true;
                }
                if (!qualified)
                {
                    forbidRareNormal = true;
                    forbidRareLegacy = true;
                }
            }
            else
            {
                forbidden.Add(rarity);
            }
        }
        if (targetRarity is not { } value) return false;
        return value == 2
            ? !(targetIsLegacy ? forbidRareLegacy : forbidRareNormal)
            : !forbidden.Contains(value);
    }

    private static bool IsLegacyEquipment(PvfArchive archive, IReadOnlyList<PvfSection> targetRoot)
    {
        var category = PvfSections.Single(targetRoot, Fields.ItemCategoryField, PvfRepeats.AsUndeclared, "equipment");
        return category is not null && category.Values.Any(token => Name(archive, token) == "legacy");
    }

    private static bool IsCreatureEgg(IReadOnlyList<PvfSection> targetRoot)
    {
        var declarations = targetRoot.Where(section => section.Name == Fields.SubTypeField.Name).ToArray();
        if (declarations.Length == 0) return false;
        if (declarations.Length > 1 || declarations[0].Values is not [{ Kind: PvfTokenKind.Int32 } token])
            return true;
        return token.Value == 1;
    }

    private static int[]? ReadMonsterCardIds(IReadOnlyList<PvfSection> bead)
    {
        var section = PvfSections.Single(bead, Fields.MonsterCardIdField, PvfRepeats.AsUndeclared, "equipment");
        if (section is null || section.Values.Count == 0) return null;
        var ids = new int[section.Values.Count];
        for (var i = 0; i < section.Values.Count; i++)
        {
            if (section.Values[i].Kind != PvfTokenKind.Int32 || section.Values[i].Value <= 0)
                return null;
            ids[i] = section.Values[i].Value;
        }
        return ids;
    }

    private static bool IsBead(PvfArchive archive, IReadOnlyList<PvfSection> bead)
    {
        var type = PvfSections.Single(bead, Fields.StackableTypeField, PvfRepeats.AsUndeclared, "equipment");
        return type?.Values is [var name, { Kind: PvfTokenKind.Int32, Value: 0 }] && Name(archive, name) == "enchant waste";
    }

    private static bool AllowsBeadTarget(IReadOnlyList<PvfSection> bead, int itemId)
    {
        foreach (var whitelist in new[] { Fields.TargetItemIdField, Fields.BeadLimitedUsableItemField })
        {
            var declarations = bead.Where(section => section.Name == whitelist.Name).ToArray();
            if (declarations.Length > 1 || declarations.Length == 1
                && (declarations[0].Values.Count == 0
                    || declarations[0].Values.Any(token => token.Kind != PvfTokenKind.Int32)
                    || !declarations[0].Values.Any(token => token.Value == itemId))) return false;
        }
        return true;
    }

    private static Dictionary<int, string> Paths(PvfArchive archive, string path)
    {
        if (archive.FindFile(path) < 0) return [];
        try { return PvfListFile.Usable(archive, path); }
        catch (InvalidOperationException) { return []; }
    }

    internal static bool HasSupportedEnchantIndex(IReadOnlyList<PvfSection> sections) =>
        ReadDeclaredEnchantRanks(sections) is { Length: > 0 } ranks
        && ranks.Contains((byte)0)
        && ranks.Distinct().Count() == ranks.Length;

    internal static byte[]? ReadDeclaredEnchantRanks(IReadOnlyList<PvfSection> sections)
    {
        var ranks = new List<byte>();
        foreach (var section in sections)
        {
            if (section.Name != Fields.EnchantIndexField.Name) continue;
            if (section.Values is not [{ Kind: PvfTokenKind.Int32, Value: >= 0 and <= byte.MaxValue } token])
                return null;
            ranks.Add((byte)token.Value);
        }
        return ranks.ToArray();
    }

    private static string Name(PvfArchive archive, PvfToken token) => token.IsString
        ? archive.ResolveString(token.Value).Trim().Trim('`').Trim().Trim('[', ']').ToLowerInvariant()
        : string.Empty;
}
