using System.Collections.Frozen;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Infrastructure.Content;

internal sealed partial class PvfEquipmentReinforcementDefinitionSource
{
    internal static readonly PvfField<IReadOnlyList<PvfToken>> PortableItemLevels = PvfField.Tokens("[check usable itemlevel]", optional: true);
    private readonly Dictionary<int, EquipmentPortableUpgradeTool?> portableTools = [];

    public ValueTask<EquipmentPortableUpgradeTool?> GetPortableToolAsync(int itemId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // 10007838/10007839 (Success Omen) are matched to the A21 request and the confirmed usage cost; every other
        // tool is read from the same declaration shape and still awaits a live confirmation of its cost.
        lock (gate)
        {
            if (!portableTools.TryGetValue(itemId, out var tool))
                portableTools[itemId] = tool = ReadPortableTool(provider.Archive, itemId);
            return ValueTask.FromResult(tool);
        }
    }

    private EquipmentPortableUpgradeTool? ReadPortableTool(PvfArchive archive, int itemId)
    {
        StackablePathsIndex(archive);
        if (!stackablePaths.TryGetValue(itemId, out var relativePath)) return null;
        var path = "stackable/" + relativePath;
        var sections = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.Sections;
        if (sections is null) return null;
        var action = PvfSections.Single(sections, Fields.ActionTypeField, PvfRepeats.AsUndeclared, path);
        // The older [portable upgrade]/[portable amplify] tools declare no success bonus operand.
        if (action?.Values is not { Count: 3 or 4 } values || !TryName(archive, values[0], out var actionName)
            || !TryInt(values[1], out var minimumUpgrade) || minimumUpgrade is < 0 or > 30
            || !TryInt(values[2], out var maximumUpgrade) || maximumUpgrade < minimumUpgrade || maximumUpgrade > 99) return null;
        // A ceiling above 30 (10005313 writes 50) only says "no ceiling": A21 admission stops at 30 anyway.
        maximumUpgrade = Math.Min(maximumUpgrade, 30);
        var bonus = 0;
        if (values.Count == 4 && (!TryInt(values[3], out bonus) || bonus is < 0 or > 100_000)) return null;
        var index = sections.ToList().IndexOf(action);
        if (index + 1 >= sections.Count || sections[index + 1] is not { Name: "[/action type]", Values.Count: 0 })
            return null;
        if (PvfSections.Single(sections, PortableItemLevels, PvfRepeats.AsUndeclared, path)?.Values is not { Count: 2 } levels
            || !TryInt(levels[0], out var minimumEquipment) || minimumEquipment < 1
            || !TryInt(levels[1], out var maximumEquipment) || maximumEquipment < minimumEquipment) return null;
        return (actionName, values.Count) switch
        {
            ("new portable upgrade", 4) or ("portable upgrade", 3) => new(itemId, EquipmentUpgradeKind.Reinforcement,
                minimumUpgrade, maximumUpgrade, minimumEquipment, maximumEquipment, bonus),
            ("new portable amplify", 4) or ("portable amplify", 3) => new(itemId, EquipmentUpgradeKind.Amplification,
                minimumUpgrade, maximumUpgrade, minimumEquipment, maximumEquipment, bonus),
            _ => null,
        };
    }
}
