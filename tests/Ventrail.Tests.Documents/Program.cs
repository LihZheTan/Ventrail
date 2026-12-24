using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Ventrail.Models;
using Ventrail.Services.Implementations;

// Excel, CSV, PowerPoint and PDF comparisons: reading the files, showing what changed, and
// falling back safely when a file is damaged. Small files are built here in memory.
//
// With two file names as arguments it prints their comparison instead (for trying real files).

if (args.Length == 2)
{
    var clock = System.Diagnostics.Stopwatch.StartNew();
    var d = DocumentDiff.Build(args[1], File.ReadAllBytes(args[0]), File.ReadAllBytes(args[1]), 3000);
    Console.WriteLine(d is null ? "can't be read" : $"{d.Summary}  [{clock.ElapsedMilliseconds} ms]");
    foreach (var l in d?.Lines.Take(40) ?? Enumerable.Empty<DiffLine>())
    {
        Console.WriteLine($"  {(l.Kind switch { DiffLineKind.Added => "+", DiffLineKind.Removed => "-", DiffLineKind.Hunk => "@", _ => " " })} {l.Text}");
    }
    return;
}

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) pass++; else fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name} {detail}");
}
string Show(FileDiff? d) => d is null ? "null" : d.Summary + " || " + string.Join(" / ", d.Lines.Select(l => $"{l.Kind}:{l.Text}"));
bool Has(FileDiff? d, DiffLineKind kind, string text) => d!.Lines.Any(l => l.Kind == kind && l.Text == text);

byte[] Zip(params (string Name, string Text)[] parts)
{
    using var ms = new MemoryStream();
    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
    {
        foreach (var (name, text) in parts)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(text);
        }
    }
    return ms.ToArray();
}
const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
string Rels(params (string Id, string Type, string Target)[] rels) =>
    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
    + string.Concat(rels.Select(r => $"<Relationship Id=\"{r.Id}\" Type=\"{Rel}/{r.Type}\" Target=\"{r.Target}\"/>")) + "</Relationships>";

// A workbook. A cell starting with "<" is raw XML ({0} = its reference), numbers are numbers.
byte[] Xlsx(params (string Name, string Id, string?[][] Rows)[] sheets)
{
    const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    string Cell(string? v, int row, int col)
    {
        string at = TableDiff.ColumnName(col) + row;
        return v is null ? "" : v.StartsWith('<') ? v.Replace("{0}", at)
            : double.TryParse(v, out _) ? $"<c r=\"{at}\"><v>{v}</v></c>"
            : $"<c r=\"{at}\" t=\"inlineStr\"><is><t>{SecurityElement.Escape(v)}</t></is></c>";
    }
    var parts = new List<(string, string)>
    {
        ("_rels/.rels", Rels(("r1", "officeDocument", "xl/workbook.xml"))),
        ("xl/workbook.xml", $"<workbook xmlns=\"{ns}\" xmlns:r=\"{Rel}\"><sheets>" + string.Concat(sheets.Select((s, i) =>
            $"<sheet name=\"{SecurityElement.Escape(s.Name)}\" sheetId=\"{s.Id}\" r:id=\"s{i}\"/>")) + "</sheets></workbook>"),
        ("xl/_rels/workbook.xml.rels", Rels(sheets.Select((s, i) => ($"s{i}", "worksheet", $"worksheets/sheet{i}.xml"))
            .Append(("st", "styles", "styles.xml")).Append(("ss", "sharedStrings", "/xl/sharedStrings.xml")).ToArray())),
        ("xl/styles.xml", $"<styleSheet xmlns=\"{ns}\"><numFmts><numFmt numFmtId=\"164\" formatCode=\"[Red]yyyy\\-mm\\-dd\"/></numFmts>"
            + "<cellXfs><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/><xf numFmtId=\"9\"/><xf numFmtId=\"164\"/></cellXfs></styleSheet>"),
        ("xl/sharedStrings.xml", $"<sst xmlns=\"{ns}\"><si><t>Plain</t></si><si><r><t>Two </t></r><r><rPr><b/></rPr><t>runs</t></r><rPh sb=\"0\" eb=\"1\"><t>hint</t></rPh></si></sst>")
    };
    parts.AddRange(sheets.Select((s, i) => ($"xl/worksheets/sheet{i}.xml", $"<worksheet xmlns=\"{ns}\"><sheetData>"
        + string.Concat(s.Rows.Select((r, n) => $"<row r=\"{n + 1}\">" + string.Concat(r.Select((c, k) => Cell(c, n + 1, k + 1))) + "</row>"))
        + "</sheetData></worksheet>")));
    return Zip(parts.ToArray());
}
byte[] Sheet(params string?[][] rows) => Xlsx(("Data", "1", rows));
string?[] R(params string?[] cells) => cells;

// A presentation: each slide is its paragraphs; one starting with "Notes: " goes in the speaker notes.
byte[] Pptx(params string[][] slides)
{
    const string p = "http://schemas.openxmlformats.org/presentationml/2006/main", a = "http://schemas.openxmlformats.org/drawingml/2006/main";
    string Body(string root, IEnumerable<string> texts, int number) => $"<p:{root} xmlns:p=\"{p}\" xmlns:a=\"{a}\"><p:txBody>"
        + string.Concat(texts.Select(t => $"<a:p><a:r><a:t>{SecurityElement.Escape(t)}</a:t></a:r></a:p>"))
        + $"<a:p><a:fld type=\"slidenum\"><a:t>{number}</a:t></a:fld></a:p></p:txBody></p:{root}>";
    var parts = new List<(string, string)>
    {
        ("_rels/.rels", Rels(("r1", "officeDocument", "ppt/presentation.xml"))),
        ("ppt/presentation.xml", $"<p:presentation xmlns:p=\"{p}\" xmlns:r=\"{Rel}\"><p:sldIdLst>"
            + string.Concat(slides.Select((s, i) => $"<p:sldId id=\"{256 + i}\" r:id=\"s{i}\"/>")) + "</p:sldIdLst></p:presentation>"),
        // The file numbers run backwards, so reading by file name instead of by order would fail.
        ("ppt/_rels/presentation.xml.rels", Rels(slides.Select((s, i) => ($"s{i}", "slide", $"slides/slide{slides.Length - i}.xml")).ToArray()))
    };
    for (int i = 0; i < slides.Length; i++)
    {
        int file = slides.Length - i;
        parts.Add(($"ppt/slides/slide{file}.xml", Body("sld", slides[i].Where(t => !t.StartsWith("Notes: ")), i + 1)));
        parts.Add(($"ppt/slides/_rels/slide{file}.xml.rels", Rels(("n", "notesSlide", $"../notesSlides/notesSlide{file}.xml"))));
        parts.Add(($"ppt/notesSlides/notesSlide{file}.xml", Body("notes", slides[i].Where(t => t.StartsWith("Notes: ")).Select(t => t[7..]), i + 1)));
    }
    return Zip(parts.ToArray());
}

// A PDF: each page is a list of lines, one under the other.
byte[] Pdf(params string[][] pages)
{
    var builder = new PdfDocumentBuilder();
    var font = builder.AddStandard14Font(Standard14Font.Helvetica);
    foreach (string[] lines in pages)
    {
        var page = builder.AddPage(PageSize.A4);
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length > 0)
            {
                page.AddText(lines[i], 11, new PdfPoint(60, 760 - i * 14), font);
            }
        }
    }
    return builder.Build();
}

string temp = Path.Combine(Path.GetTempPath(), "ventrail-documents-" + Guid.NewGuid().ToString("N")[..6]);
Directory.CreateDirectory(temp);
try
{
    Console.WriteLine("--- lining up lists ---");
    var random = new Random(7);
    bool sound = true;
    for (int round = 0; round < 200 && sound; round++)
    {
        var x = Enumerable.Range(0, random.Next(0, 30)).Select(_ => random.Next(8).ToString()).ToList();
        var y = Enumerable.Range(0, random.Next(0, 30)).Select(_ => random.Next(8).ToString()).ToList();
        var pairs = SequencePairs(x, y);
        sound = pairs.Where(p => p.Old >= 0).Select(p => p.Old).SequenceEqual(Enumerable.Range(0, x.Count))
             && pairs.Where(p => p.New >= 0).Select(p => p.New).SequenceEqual(Enumerable.Range(0, y.Count));
    }
    Check("200 random lists: every item appears once, in order", sound);

    Console.WriteLine("--- Excel ---");
    var cells = SpreadsheetDiff.ReadSheets(Sheet(R("<c r=\"{0}\" t=\"s\"><v>1</v></c>", "<c r=\"{0}\" s=\"1\"><v>45292</v></c>",
        "<c r=\"{0}\" s=\"2\"><v>0.5</v></c>", "<c r=\"{0}\" s=\"3\"><v>45293</v></c>", "0.30000000000000004", "<c r=\"{0}\" t=\"b\"><v>1</v></c>")))![0].Rows[0].Cells;
    Check("shared text, joining its runs without the hint", cells[1].Text == "Two runs", cells[1].Text);
    Check("dates are shown as dates", cells[2].Text == "1 Jan 2024" && cells[4].Text == "2 Jan 2024", cells[2].Text + ", " + cells[4].Text);
    Check("percentages, long decimals and TRUE as Excel shows them", cells[3].Text == "50%" && cells[5].Text == "0.3" && cells[6].Text == "TRUE");

    var table = new[] { R("Name", "Course", "Score"), R("Ali", "IT", "60"), R("Mei", "Business", "70"), R("Raj", "IT", "80") };
    var d = SpreadsheetDiff.Build("a.xlsx", Sheet(table), Sheet(table[0], table[1], R("Mei", "Business", "75"), table[3]));
    Check("a changed cell: where it is, its heading, old and new value", Has(d, DiffLineKind.Removed, "C3 (Score): 70")
          && Has(d, DiffLineKind.Added, "C3 (Score): 75") && d!.LinesAdded == 1 && d.LinesRemoved == 1, Show(d));
    Check("  ...and the sheet and row", Has(d, DiffLineKind.Hunk, "Sheet \"Data\", row 3") && d!.Note == "Excel workbook: 1 cell changed");
    d = SpreadsheetDiff.Build("a.xlsx", Sheet(table), Sheet(table[0], table[1], R("Zoe", "Law", "90"), table[2], table[3]));
    Check("a row added in the middle is one new row", Has(d, DiffLineKind.Added, "Zoe | Law | 90") && d!.LinesAdded == 1 && d.LinesRemoved == 0, Show(d));
    d = SpreadsheetDiff.Build("a.xlsx", Sheet(table), Sheet(table[0], table[2], table[3]));
    Check("a deleted row is one removed row", Has(d, DiffLineKind.Removed, "Ali | IT | 60") && d!.LinesAdded == 0 && d.LinesRemoved == 1, Show(d));
    d = SpreadsheetDiff.Build("a.xlsx", Sheet(table), Sheet(table[0], R("Zoe", "Law", "90"), table[1], R("Mei", "Business", "71"), table[3]));
    Check("a new row and an edited cell together", d!.Note == "Excel workbook: 1 cell changed, 1 row added", Show(d));
    var wider = table.Select((r, i) => R(r[0], i == 0 ? "Email" : $"{r[0]}@x.my", r[1], r[2])).ToArray();
    d = SpreadsheetDiff.Build("a.xlsx", Sheet(table), Sheet(wider));
    Check("a column added in the middle is one new column", Has(d, DiffLineKind.Added, "Column B \"Email\", 3 filled cells")
          && d!.LinesAdded == 1 && d.LinesRemoved == 0, Show(d));
    d = SpreadsheetDiff.Build("a.xlsx", Sheet(wider), Sheet(table));
    Check("a deleted column too", d!.LinesRemoved == 1 && d.LinesAdded == 0 && d.Note!.Contains("1 column removed"), Show(d));
    d = SpreadsheetDiff.Build("a.xlsx", Sheet(R("A", "B", null), R("1", "2", "note")), Sheet(R("A", "New", "B"), R("1", "9", "2")));
    Check("a column without a heading doesn't break it", d is not null && d.LinesAdded > 0, Show(d));

    string F(string formula, int value) => $"<c r=\"{{0}}\"><f>{formula}</f><v>{value}</v></c>";
    d = SpreadsheetDiff.Build("a.xlsx", Sheet(R("Item", "Total"), R("x", F("LEN(A2)*2", 2)), R("y", F("LEN(A3)*2", 2))),
                              Sheet(R("Item", "Total"), R("new", F("LEN(A2)*2", 6)), R("x", F("LEN(A3)*2", 2)), R("y", F("LEN(A4)*2", 2))));
    Check("formulas that only moved down aren't changes", d!.LinesAdded == 1 && d.LinesRemoved == 0, Show(d));
    d = SpreadsheetDiff.Build("a.xlsx", Sheet(R("a", F("SUM(A1:A2)", 5))), Sheet(R("a", F("MAX(A1:A2)", 5))));
    Check("a changed formula shows even with the same result", Has(d, DiffLineKind.Added, "B1: 5 (=MAX(A1:A2))") && d!.LinesRemoved == 1, Show(d));

    d = SpreadsheetDiff.Build("a.xlsx", Xlsx(("One", "1", table), ("Old", "2", table), ("Gone", "3", new[] { R("x") })),
                              Xlsx(("One", "1", table), ("Renamed", "2", table), ("Extra", "4", new[] { R("y") })));
    Check("sheets: renamed, new and deleted", Has(d, DiffLineKind.Hunk, "Sheet \"Old\" was renamed to \"Renamed\"") && Has(d, DiffLineKind.Hunk, "New sheet \"Extra\"")
          && Has(d, DiffLineKind.Hunk, "Deleted sheet \"Gone\"") && d!.LinesAdded == 1 && d.LinesRemoved == 1, Show(d));
    d = SpreadsheetDiff.Build("a.xlsx", Sheet(table), Sheet(table));
    Check("same cells -> says only formatting changed", !d!.CanShowLines && d.Message!.Contains("Only formatting"), Show(d));
    d = SpreadsheetDiff.Build("a.xlsx", null, Sheet(table));
    Check("new workbook: every row added", d!.LinesAdded == 4 && d.LinesRemoved == 0);
    Check("  ...a deleted one: every row removed", SpreadsheetDiff.Build("a.xlsx", Sheet(table), null)!.LinesRemoved == 4);
    Check("not a workbook -> null", SpreadsheetDiff.Build("a.xlsx", Encoding.UTF8.GetBytes("text"), Sheet(table)) is null
          && SpreadsheetDiff.Build("a.xlsx", Zip(("other.xml", "<a/>")), Sheet(table)) is null);

    var big = Enumerable.Range(1, 6000).Select(i => R($"Person {i}", (i * 7 % 101).ToString(), "Same")).ToList();
    var bigNew = big.ToList();
    bigNew[5990] = R("Person 5991", "999", "Same");
    bigNew.Insert(3000, R("Inserted", "1", "Row"));
    bigNew[5] = R("Person 6", "998", "Same");
    var clock = System.Diagnostics.Stopwatch.StartNew();
    d = SpreadsheetDiff.Build("a.xlsx", Sheet(big.ToArray()), Sheet(bigNew.ToArray()));
    Check("6,000 rows: exactly the 3 edits, in under 5 seconds", d!.Note == "Excel workbook: 2 cells changed, 1 row added" && clock.Elapsed.TotalSeconds < 5,
          $"{d.Note}, {clock.ElapsedMilliseconds} ms");
    d = SpreadsheetDiff.Build("a.xlsx", null, Sheet(big.ToArray()), 100);
    Check("a long comparison is cut and says so", d!.Lines.Count == 100 && d.IsTruncated && d.Summary.Contains("first part shown"));

    Console.WriteLine("--- CSV ---");
    byte[] Text(string s) => Encoding.UTF8.GetBytes(s);
    var rows = CsvDiff.ReadRows(Text("a,\"b, \"\"c\"\"\",d\r\n1,\"two\nlines\",\r\n"));
    Check("quotes, commas and line breaks inside cells", rows is { Count: 2 } && rows[0].Cells[2].Text == "b, \"c\"" && rows[1].Cells[2].Text == "two\nlines"
          && !rows[1].Cells.ContainsKey(3));
    Check("semicolons and tabs", CsvDiff.ReadRows(Text("a;b,c;d\n"))![0].Cells.Count == 3 && CsvDiff.ReadRows(Text("a\tb\n"))![0].Cells.Count == 2);
    Check("UTF-16 and older encodings", CsvDiff.ReadRows(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("é,b")).ToArray())![0].Cells[1].Text == "é"
          && CsvDiff.ReadRows(Encoding.Latin1.GetBytes("é,b"))![0].Cells[1].Text == "é");
    d = CsvDiff.Build("a.csv", Text("Name,Score\nAli,60\nMei,70\n"), Text("Name,Score\nAli,65\nMei,70\nRaj,80\n"));
    Check("a changed cell and a new row", Has(d, DiffLineKind.Removed, "B2 (Score): 60") && Has(d, DiffLineKind.Added, "B2 (Score): 65")
          && Has(d, DiffLineKind.Added, "Raj | 80") && d!.Note == "CSV table: 1 cell changed, 1 row added", Show(d));
    d = CsvDiff.Build("a.csv", Text("a,b\n1,2\n"), Text("\"a\",\"b\"\r\n1,2\r\n"));
    Check("only quotes and line endings -> says so", !d!.CanShowLines && d.Message!.Contains("quotes"), Show(d));
    Check("not a table -> null, compared as text", CsvDiff.Build("a.csv", Text("one\ntwo\n"), Text("one\n")) is null
          && CsvDiff.Build("a.csv", Text("a,\"never closed\n1,2\n"), Text("a,b\n")) is null);

    Console.WriteLine("--- PowerPoint ---");
    string[] s1 = { "Ventrail", "Tan Lih Zhe" }, s2 = { "Results", "SUS 68", "Four people", "Notes: Speak slowly" }, s3 = { "Thank you" };
    var slides = PresentationDiff.ReadSlides(Pptx(s1, s2, s3));
    Check("slides in order with notes, without slide numbers", slides is { Count: 3 } && slides[0].SequenceEqual(s1) && slides[1].SequenceEqual(s2));
    d = PresentationDiff.Build("a.pptx", Pptx(s1, s2, s3), Pptx(s1, new[] { "Results", "SUS 75", "Four people", "Notes: Speak slowly" }, s3));
    Check("changed text, under its slide and title", Has(d, DiffLineKind.Hunk, "Slide 2 (Results)") && Has(d, DiffLineKind.Removed, "SUS 68")
          && Has(d, DiffLineKind.Added, "SUS 75") && d!.LinesAdded == 1 && d.LinesRemoved == 1, Show(d));
    d = PresentationDiff.Build("a.pptx", Pptx(s1, s2, s3), Pptx(s1, new[] { "Method", "Survey" }, s2, s3));
    Check("a slide added in the middle is one new slide", Has(d, DiffLineKind.Hunk, "New slide 2 (Method)") && d!.LinesAdded == 2 && d.LinesRemoved == 0, Show(d));
    d = PresentationDiff.Build("a.pptx", Pptx(s1, s2, s3), Pptx(s1, s3));
    Check("a deleted slide", Has(d, DiffLineKind.Hunk, "Deleted slide 2 (Results)") && d!.LinesAdded == 0, Show(d));
    d = PresentationDiff.Build("a.pptx", Pptx(s1, s2), Pptx(s1, new[] { "Results", "SUS 68", "Four people", "Notes: Pause here" }));
    Check("changed speaker notes", Has(d, DiffLineKind.Added, "Notes: Pause here"), Show(d));
    d = PresentationDiff.Build("a.pptx", Pptx(s1), Pptx(s1, Array.Empty<string>()));
    Check("a new slide with only a picture still shows", Has(d, DiffLineKind.Added, "(no text on this slide)"), Show(d));
    d = PresentationDiff.Build("a.pptx", Pptx(s1), Pptx(s1));
    Check("same text -> says only layout changed", !d!.CanShowLines && d.Message!.Contains("layout"), Show(d));
    Check("not a presentation -> null", PresentationDiff.Build("a.pptx", Text("x"), Pptx(s1)) is null && PresentationDiff.Build("a.pptx", Sheet(table), Pptx(s1)) is null);

    Console.WriteLine("--- PDF ---");
    var pdf1 = Pdf(new[] { "We asked 80 students. They used Ventrail for a week.", "It worked well." }, new[] { "Second page text." });
    d = PdfDiff.Build("a.pdf", pdf1, Pdf(new[] { "We asked 120 students. They used Ventrail for a week.", "It worked well." }, new[] { "Second page text." }));
    Check("a changed sentence, with its page", Has(d, DiffLineKind.Hunk, "Page 1") && Has(d, DiffLineKind.Removed, "We asked 80 students.")
          && Has(d, DiffLineKind.Added, "We asked 120 students.") && d!.LinesAdded == 1 && d.LinesRemoved == 1, Show(d));
    d = PdfDiff.Build("a.pdf", pdf1, Pdf(new[] { "We asked 80 students. They used", "Ventrail for a week. It worked well." }, new[] { "Second page text." }));
    Check("the same words on different lines aren't changes", !d!.CanShowLines && d.Message!.Contains("text is the same"), Show(d));
    d = PdfDiff.Build("a.pdf", null, pdf1);
    Check("new PDF: all sentences added", d!.LinesAdded == 4 && d.LinesRemoved == 0, Show(d));
    d = PdfDiff.Build("a.pdf", pdf1, Pdf(new[] { "" }));
    Check("no readable text -> says it may be scanned", !d!.CanShowLines && d.Message!.Contains("scanned"), Show(d));
    Check("not a PDF -> null", PdfDiff.Build("a.pdf", Text("not a pdf"), pdf1) is null);

    Console.WriteLine("--- in a few words, for suggested messages ---");
    string Says(FileDiff? change) => ChangeInsight.From(change!).Detail;
    string says = Says(SpreadsheetDiff.Build("a.xlsx", Sheet(table), Sheet(table[0], table[1], R("Mei", "Business", "75"), table[3], R("Zoe", "Law", "90"))));
    Check("Excel: cells and rows", says == "1 cell changed, 1 row added", says);
    says = Says(PresentationDiff.Build("a.pptx", Pptx(s1, s2), Pptx(s1, new[] { "Results", "SUS 75", "Four people", "Notes: Speak slowly" }, s3)));
    Check("PowerPoint: which slides", says == "add slide 3 and edit slide 2", says);
    says = Says(PdfDiff.Build("a.pdf", pdf1, Pdf(new[] { "We asked 80 students. They used Ventrail for a week.", "It worked well." }, new[] { "Another second page." })));
    Check("PDF: which page", says == "edit page 2", says);
    Check("a workbook that lost most of its rows is noticed", ChangeInsight.From(SpreadsheetDiff.Build("a.xlsx", Sheet(big.ToArray()), Sheet(big.Take(1000).ToArray()))!).LostPercent > 70);

    Console.WriteLine("--- in a real folder ---");
    string root = Path.Combine(temp, "Thesis");
    Directory.CreateDirectory(root);
    string P(string name) => Path.Combine(root, name);
    var rm = new RepositoryManager();
    rm.InitRepository(root);
    File.WriteAllBytes(P("data.xlsx"), Sheet(table));
    File.WriteAllBytes(P("talk.pptx"), Pptx(s1, s2));
    File.WriteAllBytes(P("paper.pdf"), pdf1);
    File.WriteAllText(P("list.csv"), "a,b\n1,2\n");
    File.WriteAllText(P("words.csv"), "one\ntwo\n");
    File.WriteAllBytes(P("broken.xlsx"), new byte[] { 0x50, 0x4B, 0, 0, 1 });
    rm.StageAll();
    rm.Commit("First", "Tester");
    File.WriteAllBytes(P("data.xlsx"), Sheet(table[0], table[1], R("Mei", "Business", "75"), table[3]));
    File.WriteAllBytes(P("talk.pptx"), Pptx(s1, s2, s3));
    File.WriteAllBytes(P("paper.pdf"), Pdf(new[] { "New text here." }));
    File.WriteAllText(P("list.csv"), "a,b\n1,3\n");
    File.WriteAllText(P("words.csv"), "one\nthree\n");
    File.WriteAllBytes(P("broken.xlsx"), new byte[] { 0x50, 0x4B, 0, 0, 2 });
    string[] names = { "data.xlsx", "talk.pptx", "paper.pdf", "list.csv" };
    var changes = names.Select(n => rm.GetFileDiff(n)).ToList();
    Check("Changes page: all four types are compared", changes.All(c => c.CanShowLines && c.Note != null), string.Join(" / ", changes.Select(c => c.Summary)));
    Check("a one-column CSV is compared line by line", Has(rm.GetFileDiff("words.csv"), DiffLineKind.Added, "three"));
    var broken = rm.GetFileDiff("broken.xlsx");
    Check("a damaged workbook: friendly message, no crash", !broken.CanShowLines && broken.Message!.Contains("Excel workbook couldn't be read"), broken.Summary);
    using (new FileStream(P("data.xlsx"), FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
    {
        Check("a workbook open in another program can still be compared", rm.GetFileDiff("data.xlsx").CanShowLines);
    }
    rm.StageAll();
    rm.Commit("Second", "Tester");
    string hash = rm.GetCommitHistory()[0].Hash;
    var history = names.Select(n => rm.GetFileDiffInCommit(n, hash)).ToList();
    Check("History page: the same comparisons", history.Zip(changes).All(p => p.First.Summary == p.Second.Summary), string.Join(" / ", history.Select(c => c.Summary)));
    File.Delete(P("data.xlsx"));
    Check("a deleted workbook: its rows removed", rm.GetFileDiff("data.xlsx").LinesRemoved == 4);
}
finally
{
    foreach (string f in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
    {
        File.SetAttributes(f, FileAttributes.Normal);   // Git's own files are read-only
    }
    Directory.Delete(temp, true);
}

Console.WriteLine($"\n{pass} passed, {fail} failed.");
Environment.Exit(fail == 0 ? 0 : 1);

static List<(int Old, int New)> SequencePairs(List<string> x, List<string> y) => SequenceAligner.Pair(x, y, (i, j) => x[i] == y[j]);
