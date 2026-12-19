using System.Collections.Concurrent;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>
/// Scans the archive once for the auction house's house-owned restock candidates.
/// </summary>
/// <remarks>
/// This is the 86 archive's counterpart to DNF95's offline auction-bot catalog: it only collects
/// content facts (template kind, rarity, type, durability, stack limit, attach declaration and
/// price fields). Eligibility policy belongs to the auction restock rule service, which validates
/// every candidate against the same rules a player listing uses before anything is stocked.
/// </remarks>
internal sealed class PvfAuctionRestockItemSource(PvfArchiveProvider provider)
    : IAuctionRestockItemSource, IContentWarmup
{
    private const string EquipmentList = "equipment/equipment.lst";
    private const string StackableList = "stackable/stackable.lst";
    private const int ScanParallelism = 4;

    private static class Fields
    {
        internal static readonly PvfField<string> Name = PvfField.String("[name]", optional: true);
        internal static readonly PvfField<int> Rarity = PvfField.Int32("[rarity]", optional: true);
        internal static readonly PvfField<int> MinimumLevel = PvfField.Int32("[minimum level]", optional: true, minimum: 0);
        internal static readonly PvfField<IReadOnlyList<PvfToken>> EquipmentType = PvfField.Tokens("[equipment type]", optional: true);
        internal static readonly PvfField<IReadOnlyList<PvfToken>> StackableType = PvfField.Tokens("[stackable type]", optional: true);
        internal static readonly PvfField<int> Durability = PvfField.Int32("[durability]", optional: true, minimum: 0, maximum: ushort.MaxValue);
        internal static readonly PvfField<int> StackLimit = PvfField.Int32("[stack limit]", optional: true, minimum: 0);
        internal static readonly PvfField<int> RandomOption = PvfField.Int32("[random option]", optional: true);
        internal static readonly PvfField<int> Cash = PvfField.Int32("[cash]", optional: true);
        internal static readonly PvfField<int> TradeLimitMax = PvfField.Int32("[trade limit max]", optional: true, minimum: 0);
        internal static readonly PvfField<int> Value = PvfField.Int32("[value]", optional: true);
        internal static readonly PvfField<int> Price = PvfField.Int32("[price]", optional: true);
        internal static readonly PvfField<string> AttachType = PvfField.String("[attach type]", optional: true);
    }

    private readonly Lock gate = new();
    private IReadOnlyList<AuctionRestockItemTemplate>? items;

    public string Name => "auction-restock-items";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            items ??= Scan(cancellationToken);
            return ValueTask.FromResult(items.Count);
        }
    }

    public ValueTask<IReadOnlyList<AuctionRestockItemTemplate>> GetCandidatesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref items) is { } loaded)
            return ValueTask.FromResult(loaded);
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            items ??= Scan(cancellationToken);
            return ValueTask.FromResult(items);
        }
    }

    private List<AuctionRestockItemTemplate> Scan(CancellationToken cancellationToken)
    {
        var archive = provider.Archive;
        var equipment = archive.ReadList(EquipmentList).Entries;
        var stackables = archive.ReadList(StackableList).Entries;
        var result = new ConcurrentBag<AuctionRestockItemTemplate>();
        var options = new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, ScanParallelism),
        };
        Parallel.ForEach(equipment, options, entry => ScanEquipment(archive, entry, result));
        Parallel.ForEach(stackables, options, entry => ScanStackable(archive, entry, result));
        return result.OrderBy(item => item.ItemId).ToList();
    }

    private static void ScanEquipment(PvfArchive archive, (int Id, string RelativePath) entry,
        ConcurrentBag<AuctionRestockItemTemplate> result)
    {
        if (entry.Id <= 0 || string.IsNullOrWhiteSpace(entry.RelativePath)) return;
        try
        {
            var document = PvfDocument.Open(archive, "equipment/" + entry.RelativePath).AtRoot();
            if (!TryRead(document, Fields.Rarity, out var rarity) || rarity is < 0 or > 4) return;
            if (!TryRead(document, Fields.Name, out var name) || Untitled(name)) return;
            if (!TryRead(document, Fields.EquipmentType, out var typeTokens) || typeTokens.Count == 0 || !typeTokens[0].IsString)
                return;
            var rawType = archive.ResolveString(typeTokens[0].Value);
            var normalized = NormalizeType(rawType);
            var family = PvfAuctionItemDefinitionSource.FamilyOf(rawType);
            if (family is AuctionItemFamily.Avatar or AuctionItemFamily.Stackable or AuctionItemFamily.Other)
                return;
            if (!Packagable(document) || Timed(document) || Cash(document) != 0) return;
            if (!TryRead(document, Fields.AttachType, out var rawAttach)) return;
            var attach = AttachTypeOf(rawAttach);
            if (attach is not (MailItemAttachType.Free or MailItemAttachType.Sealing)) return;
            var durability = TryRead(document, Fields.Durability, out var durabilityValue)
                ? (ushort)Math.Clamp(durabilityValue, 0, ushort.MaxValue) : (ushort)0;
            if (!TryRead(document, Fields.MinimumLevel, out var minimumLevel)) minimumLevel = 0;
            var magicSealed = TryRead(document, Fields.RandomOption, out var randomOption) && randomOption > 0;
            var basePrice = ReadPrice(document);
            result.Add(new(
                entry.Id, name, AuctionRestockItemCategory.Equipment,
                ItemKind: 1,
                Traits: Dfo.Server.Data.Inventory.ItemTraitClassification.For(1, entry.Id),
                WorldClass: ItemWorldClass.Equipment,
                Family: family,
                Rarity: (byte)rarity,
                MinimumLevel: (byte)Math.Clamp(minimumLevel, 0, byte.MaxValue),
                EquipmentType: normalized,
                StackableType: null,
                Durability: durability,
                StackLimit: 1,
                MagicSealed: magicSealed,
                BasePrice: basePrice,
                Packagable: true,
                Timed: false,
                CashPrice: 0,
                AttachType: attach,
                TradeLimitMax: TryRead(document, Fields.TradeLimitMax, out var limit) ? limit : null));
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or IndexOutOfRangeException or EndOfStreamException)
        {
            // A malformed template is omitted from the restock catalog, as DNF95's generator did.
        }
    }

    private static void ScanStackable(PvfArchive archive, (int Id, string RelativePath) entry,
        ConcurrentBag<AuctionRestockItemTemplate> result)
    {
        if (entry.Id <= 0 || string.IsNullOrWhiteSpace(entry.RelativePath)) return;
        try
        {
            var document = PvfDocument.Open(archive, "stackable/" + entry.RelativePath).AtRoot();
            if (!TryRead(document, Fields.Rarity, out var rarity) || rarity is < 0 or >= 5) return;
            if (!TryRead(document, Fields.Name, out var name) || Untitled(name)) return;
            if (!Packagable(document) || Timed(document) || Cash(document) != 0) return;
            var declaredStackLimit = TryRead(document, Fields.StackLimit, out var stackLimit) ? stackLimit : 0;
            if (declaredStackLimit < 0) return;
            var stackLimitEffective = declaredStackLimit > 0 ? declaredStackLimit : int.MaxValue;
            if (!TryRead(document, Fields.AttachType, out var rawAttach)) return;
            var attach = AttachTypeOf(rawAttach);
            if (attach is not (MailItemAttachType.Free or MailItemAttachType.Sealing or MailItemAttachType.TradeLimit)) return;
            string? rawStack = null;
            if (TryRead(document, Fields.StackableType, out var typeTokens) && typeTokens.Count > 0 && typeTokens[0].IsString)
                rawStack = archive.ResolveString(typeTokens[0].Value);
            var itemKind = PvfEntryLifecycleContentSource.ResolveStackableItemKind(entry.Id, rawStack);
            if (itemKind is not (2 or 3 or 10 or 11)) return;
            var traits = Dfo.Server.Data.Inventory.ItemTraitClassification.For(itemKind, entry.Id);
            AuctionRestockItemCategory category;
            if (traits.HasFlag(Dfo.Server.Data.Inventory.ItemTraits.Material))
                category = AuctionRestockItemCategory.Material;
            else if (traits.HasFlag(Dfo.Server.Data.Inventory.ItemTraits.Consumable))
                category = AuctionRestockItemCategory.Consumable;
            else
                return;
            if (!TryRead(document, Fields.MinimumLevel, out var minimumLevel)) minimumLevel = 0;
            result.Add(new(
                entry.Id, name, category,
                ItemKind: itemKind,
                Traits: traits,
                WorldClass: ItemWorldClass.Interchangeable,
                Family: AuctionItemFamily.Stackable,
                Rarity: (byte)rarity,
                MinimumLevel: (byte)Math.Clamp(minimumLevel, 0, byte.MaxValue),
                EquipmentType: null,
                StackableType: NormalizeType(rawStack),
                Durability: 0,
                StackLimit: stackLimitEffective,
                MagicSealed: false,
                BasePrice: ReadPrice(document),
                Packagable: true,
                Timed: false,
                CashPrice: 0,
                AttachType: attach,
                TradeLimitMax: TryRead(document, Fields.TradeLimitMax, out var tradeLimit) ? tradeLimit : null));
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or IndexOutOfRangeException or EndOfStreamException)
        {
            // Malformed stackable templates are omitted.
        }
    }

    private static bool TryRead<T>(PvfDocument document, PvfField<T> field, out T value)
    {
        try
        {
            return document.TryRead(field, PvfItemFieldRepeats.For(field), out value);
        }
        catch (InvalidDataException)
        {
            value = default!;
            return false;
        }
    }

    private static bool Packagable(PvfDocument document)
    {
        // Absent [packagable] means packagable; any zero flag makes it not packagable.
        var documentField = PvfField.Int32List("[packagable]", optional: true);
        try
        {
            return !document.TryRead(documentField, out var flags) || flags.All(flag => flag != 0);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool Timed(PvfDocument document) =>
        document.Sections.Any(section => section.Name is "[usable period]" or "[expiration date]");

    private static int Cash(PvfDocument document) =>
        TryRead(document, Fields.Cash, out var cash) ? cash : 0;

    private static int ReadPrice(PvfDocument document)
    {
        if (TryRead(document, Fields.Value, out var value) && value > 0) return value;
        if (TryRead(document, Fields.Price, out var price) && price > 0) return price;
        return 0;
    }

    private static bool Untitled(string name) =>
        string.IsNullOrWhiteSpace(name) || name.StartsWith("name_", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeType(string? raw) =>
        (raw ?? string.Empty).Replace("`", string.Empty).Trim().Trim('[', ']').Trim().ToLowerInvariant();

    private static MailItemAttachType AttachTypeOf(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "[free]" => MailItemAttachType.Free,
        "[trade]" => MailItemAttachType.Trade,
        "[trade delete]" => MailItemAttachType.TradeDelete,
        "[sealing]" => MailItemAttachType.Sealing,
        "[sealing trade]" => MailItemAttachType.SealingTrade,
        "[account]" => MailItemAttachType.Account,
        "[trade limit]" => MailItemAttachType.TradeLimit,
        _ => MailItemAttachType.Unknown,
    };
}
