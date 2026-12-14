using System.Text;
using Dfo.Pvf;
using Dfo.Pvf.Tokens;
using PvfPackageContentRepair;

if (args.Length != 2 || File.Exists(args[1]))
    throw new ArgumentException("Usage: PvfDuelExperiencePatch <source.pvf> <new.pvf>");

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
using var engine = new Engine(args[0]);
var items = engine.Archive.ReadList("stackable/stackable.lst").Paths();
foreach (var (id, amount) in new[] { (1121, 1_000), (1122, 10_000), (1123, 100_000) })
{
    var path = "stackable/" + items[id];
    var tokens = engine.Read(path);
    var index = tokens.FindIndex(t => t.Kind == PvfTokenKind.Identifier && t.Text == "[action type]");
    if (index < 0 || tokens.Skip(index + 1).Take(3).ToArray() is not
        [{ Kind: PvfTokenKind.QuotedString, Text: "[add mileage]" }, { Kind: PvfTokenKind.Int32, Value: 0 },
         { Kind: PvfTokenKind.Identifier, Text: "[/action type]" }]
        || tokens.Any(t => t.Kind == PvfTokenKind.Identifier && t.Text == "[add pvp exp]"))
        throw new InvalidDataException($"Unexpected duel book declaration in {path}.");
    tokens.Add(new Sym(PvfTokenKind.Identifier, 0, Narrow: Encoding.ASCII.GetBytes("[add pvp exp]")));
    tokens.Add(Sym.Int(amount));
    engine.Replace(path, tokens, $"Grant {amount} duel grade experience.");
}
engine.Write(args[1]);
foreach (var line in engine.Log) Console.WriteLine(line);
