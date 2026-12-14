using System.Text;
using System.Text.Json;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
using var archive = PvfArchive.Open(args[0]);
var list = archive.OpenScript("stackable/stackable.lst");
var entries = new List<(int Id, string Path)>();
var id = int.MinValue;
while (list.Read(out var token))
{
    if (token.Kind == PvfTokenKind.Int32) id = token.Value;
    else if (token.IsString) { entries.Add((id, "stackable/" + archive.ResolveString(token.Value).Trim('`'))); id = int.MinValue; }
}
string Text(PvfToken t) => t.Kind == PvfTokenKind.Identifier || t.IsString ? archive.ResolveString(t.Value)
    : t.Kind == PvfTokenKind.Single ? BitConverter.Int32BitsToSingle(t.Value).ToString(System.Globalization.CultureInfo.InvariantCulture)
    : t.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
var skip = new HashSet<string> { "[explain]", "[flavor text]", "[icon]", "[field image]", "[move wav]", "[use wav]" };
using var w = new StreamWriter(args[1], false, new UTF8Encoding(false));
var errors = 0;
foreach (var e in entries)
{
    try
    {
        var doc = PvfDocument.Open(archive, e.Path);
        var roots = doc.AtRoot().Sections;
        var secs = roots.Select(s => new { s.Name, V = skip.Contains(s.Name) ? [] : s.Values.Take(60).Select(Text).ToArray() }).ToArray();
        w.WriteLine(JsonSerializer.Serialize(new { e.Id, e.Path, S = secs }));
    }
    catch (Exception ex) { errors++; w.WriteLine(JsonSerializer.Serialize(new { e.Id, e.Path, Error = ex.Message })); }
}
Console.WriteLine($"listed={entries.Count} errors={errors}");
