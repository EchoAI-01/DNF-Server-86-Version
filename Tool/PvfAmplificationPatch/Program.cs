using System.Text;
using Dfo.Pvf.Tokens;
using PvfPackageContentRepair;

if (args.Length != 2 || File.Exists(args[1]))
    throw new ArgumentException("Usage: PvfAmplificationPatch <source.pvf> <new.pvf>");

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
using var patch = new Engine(args[0]);
const string path = "etc/variousbufflist.etc";
const int buffId = 29056;
var entries = patch.Read(path);
var ids = new HashSet<int>();
for (var i = 0; i < entries.Count; i++)
{
    if (entries[i].Kind != PvfTokenKind.Identifier || entries[i].Text != "[index]") continue;
    if (++i >= entries.Count || entries[i] is not { Kind: PvfTokenKind.Int32, Value: var id } || !ids.Add(id))
        throw new InvalidDataException("Invalid or duplicate Buff ID.");
}
if (!ids.IsSupersetOf([1017, 1097, 169]) || entries[^1].Text != "[/index]" || ids.Contains(buffId))
    throw new InvalidDataException($"Expected the A21 Buff list with {buffId} available.");

// A21 renders tooltip text as a single yellow heading. The white line comes from FILE/102.
// The server applies both benefits and publishes current percentages in the event calendar.
entries.AddRange([
    Tag("[index]"), Sym.Int(buffId),
    Tag("[system group]"), Text("JP86_Lucky_Amplification"),
    Tag("[icon index]"), Sym.Int(3085),
    Tag("[title str]"), Text("幸运增幅"),
    Tag("[tooltip text]"), Text("幸运增幅"),
    Tag("[effect]"), Tag("[name]"), Text("buff_icon_only"),
    Tag("[param]"), Sym.Int(79138), Tag("[/param]"), Tag("[/effect]"),
    Tag("[overlap]"), Sym.Int(1), Tag("[overlap max]"), Sym.Int(1),
    Tag("[apply type]"), Tag("[type]"), Text("expire_time"),
    Tag("[param]"), Sym.Int(0), Sym.Int(0), Tag("[/param]"), Tag("[/apply type]"),
    Tag("[apply dungeon type]"), Text("all"), Tag("[/apply dungeon type]"), Tag("[/index]")
]);
patch.Replace(path, entries, $"Append icon-only Lucky Amplification Buff {buffId}.");
patch.Write(args[1]);
foreach (var line in patch.Log) Console.WriteLine(line);

Sym Tag(string tag) => patch.Tag(tag);
static Sym Text(string value) => new(PvfTokenKind.QuotedString, 0, Narrow: Encoding.UTF8.GetBytes(value));
