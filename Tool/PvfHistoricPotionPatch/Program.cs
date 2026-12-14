using System.Text;
using Dfo.Pvf.Tokens;
using PvfPackageContentRepair;

if (args.Length != 2 || File.Exists(args[1]))
    throw new ArgumentException("Usage: PvfHistoricPotionPatch <source.pvf> <new.pvf>");
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
using var engine = new Engine(args[0]);
const string path = "etc/variousbufflist.etc";
var tokens = engine.Read(path);
var changed = new HashSet<int>();
for (var i = tokens.Count - 2; i >= 0; i--)
{
    if (!Tag(tokens[i], "[index]") || tokens[i + 1] is not { Kind: PvfTokenKind.Int32, Value: >= 231 and <= 242 and var id })
        continue;
    var end = tokens.FindIndex(i + 2, t => Tag(t, "[/index]"));
    if (end < 0 || !changed.Add(id)) throw new InvalidDataException($"Invalid block {id}.");
    var block = tokens.GetRange(i, end - i);
    if (!block.Any(t => t.Text == "historic site") || !block.Any(t => t.Text == "dungeon_one_match")
        || block.Any(t => Tag(t, "[tooltip duration]")))
        throw new InvalidDataException($"Unexpected buff {id}.");
    tokens.InsertRange(end, [engine.Tag("[tooltip duration]"), Sym.Int(1)]);
}
if (changed.Count != 12) throw new InvalidDataException("Missing historic site buff.");
engine.Replace(path, tokens, "Show remaining uses of historic site buffs 231-242.");
engine.Write(args[1]);
foreach (var line in engine.Log) Console.WriteLine(line);

static bool Tag(Sym t, string name) => t.Kind == PvfTokenKind.Identifier && t.Text == name;
