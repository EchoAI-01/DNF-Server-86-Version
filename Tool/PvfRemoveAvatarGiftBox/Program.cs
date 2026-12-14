using System.Text;
using Dfo.Pvf;
using Dfo.Pvf.Tokens;
using PvfPackageContentRepair;

if ((args.Length != 2 && args is not [_, _, "--events" or "--all"]) || File.Exists(args[1]))
    throw new ArgumentException("Usage: PvfRemoveAvatarGiftBox <source.pvf> <new.pvf> [--events|--all]");
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
const string list = "stackable/stackable.lst";
const string boxPath = "stackable/cash/chn_20150129_mysterious_hammer_pocket/chn_avatar_box_10004710.stk";
Dictionary<int, (string Path, int Type)> targets = args.Length == 3
    ? new()
    {
        [10004666] = ("stackable/event/chn_event_20150115_lv60/chn_event_lv60_10004666.stk", 6),
        [10004773] = ("stackable/event/chn_event_20150210_DNF_Friend/chn_avatar_10004773.stk", 6),
        [10004898] = ("stackable/event/chn_event_20150326_attendance_event/chn_rareavatar_10004898.stk", 9),
    }
    : new();
if (args.Length == 2 || args[2] == "--all") targets.Add(10004710, (boxPath, 6));
using var engine = new Engine(args[0]);
var archive = engine.Archive;
var rows = engine.Read(list);
foreach (var (id, target) in targets)
{
    var at = Enumerable.Range(0, rows.Count).Single(i => rows[i].Kind == PvfTokenKind.Int32 && rows[i].Value == id);
    if (!rows[at + 1].IsString || !target.Path.Equals("stackable/" + rows[at + 1].Text, StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException($"Unexpected mapping for {id}.");
    var item = engine.Read(target.Path);
    if (!item.Any(t => t.Text == "[avatar gift]") ||
        !item.Zip(item.Skip(1)).Any(pair => pair.First.Text == "[avatar gift type]" &&
            pair.Second.Kind == PvfTokenKind.Int32 && pair.Second.Value == target.Type))
        throw new InvalidDataException($"Unexpected avatar gift declaration for {id}.");
    rows.RemoveRange(at, 2);
    // A21 fails during Init with empty chunks. Keep a nonempty, unlisted script without item behavior.
    engine.Replace(target.Path, [engine.Tag("[name]"), engine.Str(PvfTokenKind.QuotedString, "")], $"clear obsolete avatar gift {id}");
}

// Stop if a future archive introduces a source that also needs a content decision.
var listIndex = archive.FindFile(list);
for (var i = 0; i < archive.FileCount; i++)
{
    var entry = archive.GetEntry(i);
    if (!entry.IsScript || i == listIndex) continue;
    var reader = archive.OpenScript(i);
    while (reader.Read(out var token))
        if (token.Kind == PvfTokenKind.Int32 && targets.ContainsKey(token.Value))
            throw new InvalidDataException($"Unexpected reference to {token.Value} in {archive.ResolveString(entry.PathOffset)}/{archive.ResolveString(entry.NameOffset)}");
}

engine.Replace(list, rows, "remove obsolete avatar gift mappings");
engine.Write(args[1]);
using var result = PvfArchive.Open(args[1]);
if (!archive.ReadList(list).Entries.Where(row => !targets.ContainsKey(row.Id)).SequenceEqual(result.ReadList(list).Entries)
    || targets.Values.Any(target => Engine.Read(result, target.Path) is not [{ Text: "[name]" }, { Text: "" }]))
    throw new InvalidDataException("Unexpected readback after removal.");
foreach (var line in engine.Log) Console.WriteLine(line);
