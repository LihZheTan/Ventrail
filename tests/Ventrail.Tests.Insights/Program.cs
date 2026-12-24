using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;
using Ventrail.Models;
using Ventrail.Services.AI;
using Ventrail.Services.Contracts;
using Ventrail.Services.Implementations;
using Ventrail.Services.Mock;
using Ventrail.ViewModels;

// Help that depends on what changed: suggested messages that name the edited sections, reminders to
// save at a good moment (and when to stay quiet), warnings about changes that may be a mistake,
// and the setting that turns them off. Real repositories in a temp folder.

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) pass++; else fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name} {detail}");
}
async Task<bool> WaitFor(Func<bool> cond)
{
    for (int i = 0; i < 200; i++)
    {
        try
        {
            if (cond()) return true;
        }
        catch (InvalidOperationException) { }   // the list was being rebuilt: look again
        await Task.Delay(50);
    }
    return false;
}

MainDashboardViewModel NewVm(IRepositoryManager repo, IAppSettingsStore? store = null) =>
    new(repo, new IntelligentStorageEngine(@"C:\nope.zip"), new MockNetworkNodeCoordinator(), new SpecializedFileHandler(),
        new InMemoryRecentRepositoryStore(), false,
        store ?? new InMemoryAppSettingsStore(new AppSettings { HasSeenTour = true, SeenTips = new() { "first-save", "first-junk", "first-history" } }));

// A Word document. "# text" is a heading and "toc text" a contents line. The style ids are German,
// as in a document made with German Word: only the names in styles.xml say what they are.
byte[] Docx(params string[] paragraphs)
{
    const string ns = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
    using var ms = new MemoryStream();
    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
    {
        void Add(string name, string text)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(text);
        }
        string P(string t)
        {
            string style = t.StartsWith("# ") ? "berschrift1" : t.StartsWith("toc ") ? "Verzeichnis1" : "Standard";
            string text = t.StartsWith("# ") ? t[2..] : t;
            return $"<w:p><w:pPr><w:pStyle w:val=\"{style}\"/></w:pPr><w:r><w:t>{SecurityElement.Escape(text)}</w:t></w:r></w:p>";
        }
        Add("word/document.xml", $"<w:document {ns}><w:body>{string.Concat(paragraphs.Select(P))}</w:body></w:document>");
        Add("word/styles.xml", $"<w:styles {ns}><w:style w:styleId=\"Standard\"><w:name w:val=\"Normal\"/></w:style>"
            + "<w:style w:styleId=\"berschrift1\"><w:name w:val=\"heading 1\"/></w:style>"
            + "<w:style w:styleId=\"Verzeichnis1\"><w:name w:val=\"toc 1\"/></w:style></w:styles>");
    }
    return ms.ToArray();
}
FileAsset F(string path, string status = "Modified", FileDiff? diff = null, long size = 1000) => new()
{
    FilePath = path, FileName = Path.GetFileName(path), TrackStatus = status, SizeInBytes = size,
    Insight = diff is null ? null : ChangeInsight.From(diff)
};
string WordMsg(byte[] before, byte[] after) => SuggestionWriter.WriteMessage(new[] { F("report.docx", diff: WordDocumentDiff.Build("report.docx", before, after)) });

string temp = Path.Combine(Path.GetTempPath(), "ventrail-insights-" + Guid.NewGuid().ToString("N")[..6]);
Directory.CreateDirectory(temp);
try
{
    Console.WriteLine("--- messages: Word ---");
    string[] doc = { "Title page", "toc 3.1 Design 12", "# 3.1 Design", "We chose a survey.", "# 3.2 Data collection", "We asked 80 students.", "It took a week.", "# 3.3 Analysis", "We used SUS." };
    string[] With(int at, string text) => doc.Select((t, i) => i == at ? text : t).ToArray();
    string m = WordMsg(Docx(doc), Docx(With(5, "We asked 120 students.")));
    Check("names the section that was edited", m == "Update report.docx: edit 3.2 Data collection", m);
    var two = With(5, "We asked 120 students.");
    two[8] = "We used SUS and interviews.";
    m = WordMsg(Docx(doc), Docx(two));
    Check("two sections", m == "Update report.docx: edit 3.2 Data collection and 3.3 Analysis", m);
    two[3] = "We chose interviews.";
    m = WordMsg(Docx(doc), Docx(two));
    Check("three: the first and how many more", m == "Update report.docx: edit 3.1 Design and 2 other sections", m);
    m = WordMsg(Docx(doc), Docx(doc.Concat(new[] { "# 3.4 Ethics", "Consent was given." }).ToArray()));
    Check("a new section is added, not edited", m == "Update report.docx: add 3.4 Ethics", m);
    m = WordMsg(Docx(doc), Docx(doc.Take(7).ToArray()));
    Check("a deleted section is removed", m == "Update report.docx: remove 3.3 Analysis", m);
    m = WordMsg(Docx(doc), Docx(With(4, "# 3.2 Collecting data")));
    Check("a reworded heading is an edit, under its new name", m == "Update report.docx: edit 3.2 Collecting data", m);
    var inserted = doc.Take(4).Concat(new[] { "# 3.2 Ethics", "Consent was given.", "# 3.3 Data collection", doc[5], doc[6], "# 3.4 Analysis", doc[8] }).ToArray();
    m = WordMsg(Docx(doc), Docx(inserted));
    Check("sections that only got a new number aren't mentioned", m == "Update report.docx: add 3.2 Ethics", m);
    m = WordMsg(Docx(doc), Docx(With(1, "toc 3.1 Design 14")));
    Check("a moved page number in the contents isn't a section", !m.Contains("Design") && m.StartsWith("Update report.docx"), m);
    m = WordMsg(Docx("One.", "Two.", "Three."), Docx("One.", "2.", "Three.", "Four."));
    Check("no headings: how much changed", m == "Update report.docx: 1 paragraph changed, 1 added", m);
    m = WordMsg(Docx(doc), Docx(doc));
    Check("same text: says it was the formatting", m == "Update report.docx: formatting, pictures or layout", m);

    string[] chapters = Enumerable.Range(1, 9).SelectMany(i => new[] { $"# Chapter {i}", $"Text {i}." }).ToArray();
    m = WordMsg(Docx(chapters), Docx(chapters.Select(t => t.StartsWith("Text") ? t + " More." : t).ToArray()));
    Check("edits all over: only how many sections", m == "Update report.docx: 9 sections changed", m);

    Console.WriteLine("--- messages: fitting in ---");
    var longName = F("Capstone_Project_Final_Report_Tan.docx", diff: WordDocumentDiff.Build("x.docx", Docx(doc), Docx(two)));
    m = SuggestionWriter.WriteMessage(new[] { longName });
    Check("too long: a shorter way to say it", m == "Update Capstone_Project_Final_Report_Tan.docx: 3 sections changed" && m.Length <= 72, $"{m.Length}: {m}");
    m = SuggestionWriter.WriteMessage(new[] { F(new string('a', 60) + ".docx", diff: WordDocumentDiff.Build("x.docx", Docx(doc), Docx(two))) });
    Check("no room at all: the plain message", m == "Update " + new string('a', 60) + ".docx", m);
    Check("not compared yet: the plain message", SuggestionWriter.WriteMessage(new[] { F("report.docx") }) == "Update report.docx");
    Check("a new file: the plain message", SuggestionWriter.WriteMessage(new[] { F("report.docx", "Added") }) == "Add report.docx");
    var both = new[] { F("report.docx", diff: WordDocumentDiff.Build("r", Docx(doc), Docx(With(5, "New.")))),
                       F("list.csv", diff: CsvDiff.Build("list.csv", Encoding.UTF8.GetBytes("a,b\n1,2\n"), Encoding.UTF8.GetBytes("a,b\n1,3\n"))), F("new.png", "Added") };
    var s = SuggestionWriter.Suggest(both);
    Check("several files: what changed goes in the description", s.Details.SequenceEqual(new[] { "report.docx: edit 3.2 Data collection", "list.csv: 1 cell changed" }), s.DetailsText);
    Check("  ...and a single file doesn't say it twice", !SuggestionWriter.Suggest(both.Take(1).ToArray()).HasDetails);
    var nine = Enumerable.Range(1, 9).Select(i => F($"r{i}.docx", diff: WordDocumentDiff.Build("r", Docx(doc), Docx(With(5, "New."))))).ToArray();
    Check("  ...at most 6 lines", SuggestionWriter.WriteDetails(nine) is { Count: 6 } d9 && d9[^1] == "...and 4 more edited files", SuggestionWriter.WriteDetails(nine)[^1]);

    Console.WriteLine("--- unusual changes ---");
    string filler = string.Concat(Enumerable.Repeat("Some words. ", 100));
    var shrunk = F("report.docx", diff: WordDocumentDiff.Build("r", Docx(doc.Append(filler).ToArray()), Docx(doc)));
    var w = UnusualChange.Find(new[] { shrunk });
    Check("a document that lost most of its text", w.Count == 1 && w[0].Kind == UnusualKind.LostContent && w[0].Text.Contains($"About {shrunk.Insight!.LostPercent}%"), w.FirstOrDefault()?.Text ?? "none");
    Check("  ...a third is an ordinary edit", UnusualChange.Find(new[] { F("a.docx", diff: WordDocumentDiff.Build("r", Docx(filler, filler + "x", filler + "y"), Docx(filler, filler + "x"))) }).Count == 0);
    Check("  ...so is a short file", UnusualChange.Find(new[] { F("a.docx", diff: WordDocumentDiff.Build("r", Docx("One.", "Two."), Docx("One."))) }).Count == 0);
    Check("  ...and a longer one", UnusualChange.Find(new[] { F("a.docx", diff: WordDocumentDiff.Build("r", Docx(doc), Docx(doc.Append(filler).ToArray()))) }).Count == 0);
    Check("a file that is suddenly empty", UnusualChange.Find(new[] { F("notes.txt", size: 0) }).Single().Kind == UnusualKind.Emptied);
    Check("  ...a new empty file is fine", UnusualChange.Find(new[] { F("notes.txt", "Added", size: 0) }).Count == 0);
    FileAsset[] Gone(int n) => Enumerable.Range(1, n).Select(i => F($"f{i}.txt", "Deleted", size: 0)).ToArray();
    Check("5 deleted files, not 4", UnusualChange.Find(Gone(5)).Single().Title == "5 files are gone" && UnusualChange.Find(Gone(4)).Count == 0);
    Check("the most serious first", UnusualChange.Find(Gone(5).Append(shrunk).Append(F("n.txt", size: 0))).Select(x => x.Kind)
          .SequenceEqual(new[] { UnusualKind.ManyDeleted, UnusualKind.Emptied, UnusualKind.LostContent }));

    Console.WriteLine("--- reminders: when ---");
    var noon = new DateTime(2026, 12, 23, 12, 0, 0);
    UnsavedWork Work(double hours, double quietMinutes, int files = 1, int amount = 0) =>
        new(noon.AddHours(-hours), noon.AddMinutes(-quietMinutes), files, amount);
    DateTime opened = noon.AddHours(-8), version = noon.AddDays(-3);
    bool Due(UnsavedWork work, DateTime? reminded = null, DateTime? open = null, DateTime? saved = null) => work.ShouldRemind(noon, open ?? opened, saved ?? version, reminded);
    Check("a small, recent edit: no", !Due(Work(0.5, 10)));
    Check("2 hours unsaved, paused: yes", Due(Work(2, 6)) && Work(2, 6).Reason(noon) == "Your changes have gone unsaved for about 2 hours.", Work(2, 6).Reason(noon) ?? "none");
    Check("2 hours, still typing: wait for a pause", !Due(Work(2, 1)));
    Check("4 hours, still typing: yes", Due(Work(4, 1)));
    Check("many files, or a lot of text, paused: yes", Due(Work(0.3, 6, files: 12)) && Due(Work(0.3, 6, amount: 200)));
    Check("just opened the folder: not yet", !Due(Work(20, 600), open: noon.AddMinutes(-2)) && Due(Work(20, 600), open: noon.AddMinutes(-6)));
    Check("nothing edited since the last version: no", !Due(Work(2, 100), saved: noon.AddMinutes(-90)));
    Check("reminded already: quiet for an hour, and until there are new edits",
          !Due(Work(2, 6), noon.AddMinutes(-30)) && !Due(Work(4, 90), noon.AddMinutes(-80)) && Due(Work(4, 6), noon.AddMinutes(-70)));
    Check("work from yesterday and before", Work(20, 6).Reason(noon)!.Contains("since yesterday") && Work(60, 6).Reason(noon)!.Contains("for 2 days"), Work(60, 6).Reason(noon)!);

    Console.WriteLine("--- in the app, with a real folder ---");
    string root = Path.Combine(temp, "Thesis");
    Directory.CreateDirectory(root);
    string At(string name) => Path.Combine(root, name);
    var rm = new RepositoryManager();
    rm.InitRepository(root);
    File.WriteAllBytes(At("report.docx"), Docx(doc.Append(filler).ToArray()));
    File.WriteAllText(At("notes.md"), "# Plan\n\nfirst\n\n## Ideas\n\none\n\n```\n# not a heading\n```\n\ntwo\n");
    File.WriteAllText(At("log.txt"), filler);
    for (int i = 1; i <= 5; i++) File.WriteAllText(At($"old{i}.txt"), $"old {i}\n");
    rm.StageAll();
    rm.Commit("First", "Tester");
    var store = new InMemoryAppSettingsStore(new AppSettings { HasSeenTour = true, SeenTips = new() { "first-save", "first-junk" } });
    var vm = NewVm(rm, store);
    await vm.InitializeDashboardAsync(root);
    Check("nothing changed: no warning, nothing unsaved", !vm.HasWarning && vm.UnsavedWork is null);

    async Task Tick(string path)
    {
        var file = vm.Changes.First(c => c.FilePath == path);
        file.IsStaged = !file.IsStaged;
        await vm.ToggleStageCommand.ExecuteAsync(file);
    }
    File.WriteAllBytes(At("report.docx"), Docx(With(5, "We asked 120 students.").Append(filler).ToArray()));
    await vm.RefreshCommand.ExecuteAsync(null);
    await Tick("report.docx");
    Check("the card names the section", await WaitFor(() => vm.Suggestion?.Message == "Update report.docx: edit 3.2 Data collection"), vm.Suggestion?.Message ?? "none");
    File.WriteAllText(At("notes.md"), "# Plan\n\nfirst\n\n## Ideas\n\none\n\n```\n# not a heading\n```\n\ntwo and three\n");
    await vm.RefreshCommand.ExecuteAsync(null);
    await Tick("notes.md");
    Check("Markdown too, not fooled by code", await WaitFor(() => vm.Suggestion?.Details.Contains("notes.md: edit Ideas") == true), vm.Suggestion?.DetailsText ?? "none");
    await vm.AcceptSuggestionCommand.ExecuteAsync(null);
    Check("Use suggestion fills in both boxes", vm.CommitMessage.Length > 0 && vm.CommitDescription.Contains("report.docx: edit 3.2 Data collection"), vm.CommitDescription);
    vm.CommitDescription = "My own words";
    await vm.AcceptSuggestionCommand.ExecuteAsync(null);
    Check("  ...but never replaces your own description", vm.CommitDescription == "My own words");

    var now = DateTime.Now;
    int attention = 0;
    vm.AttentionNeeded += (_, _) => attention++;
    Check("just edited: no reminder", !vm.CheckSaveReminder(now) && vm.CurrentTip is null);
    Check("2 hours later: the guide reminds, and says why", vm.CheckSaveReminder(now.AddHours(2)) && vm.CurrentTip!.Text.Contains("2 hours") && attention == 1, vm.CurrentTip?.Text ?? "none");
    Check("  ...not twice", !vm.CheckSaveReminder(now.AddHours(2.1)));
    vm.CurrentPage = AppPage.Welcome;
    vm.CheckSaveReminder(now.AddHours(2.2));
    Check("  ...and not again after closing it, without new edits", vm.CurrentTip is null && !vm.CheckSaveReminder(now.AddHours(5)));
    vm.CommitMessage = "Second";
    await vm.CommitCommand.ExecuteAsync(null);
    Check("after saving there is nothing to remind about", vm.UnsavedWork is null && !vm.CheckSaveReminder(now.AddHours(9)));

    Console.WriteLine("--- warnings in the app ---");
    vm.DismissTipCommand.Execute(null);
    File.WriteAllBytes(At("report.docx"), Docx(doc));
    File.WriteAllText(At("log.txt"), "");
    await vm.RefreshCommand.ExecuteAsync(null);
    Check("an empty file is pointed out straight away", vm.Warning?.Title == "log.txt is empty", vm.Warning?.Title ?? "none");
    Check("Home suggests checking it before saving", vm.NextStep.Kind == NextStepKind.CheckChange && vm.NextStep.Title == "log.txt is empty");
    Check("no save reminder on top of a warning", !vm.CheckSaveReminder(now.AddHours(12)));
    vm.AcceptWarningCommand.Execute(null);
    Check("That's fine: on to the next one", await WaitFor(() => vm.Warning?.Title == "report.docx got much shorter"), vm.Warning?.Title ?? "none");
    await vm.StageAllCommand.ExecuteAsync(null);
    Check("the suggested message waits until the warning is answered", vm.Suggestion is not null && !vm.IsSuggestionVisible);
    vm.CurrentPage = AppPage.Welcome;
    await vm.CheckWarningCommand.ExecuteAsync(null);
    Check("See what changed: opens its comparison", vm.CurrentPage == AppPage.Staging && vm.SelectedFile?.FilePath == "report.docx");
    vm.AcceptWarningCommand.Execute(null);
    await vm.RefreshCommand.ExecuteAsync(null);
    Check("  ...then it shows", vm.IsSuggestionVisible);
    Check("accepted warnings stay away after another scan", !vm.HasWarning && vm.NextStep.Kind == NextStepKind.SaveChanges);

    for (int i = 1; i <= 5; i++) File.Delete(At($"old{i}.txt"));
    await vm.RefreshCommand.ExecuteAsync(null);
    Check("deleted files are pointed out", vm.Warning?.Kind == UnusualKind.ManyDeleted, vm.Warning?.Text ?? "none");
    var bringing = vm.CheckWarningCommand.ExecuteAsync(null);
    Check("Bring them back asks first", await WaitFor(() => vm.IsDialogOpen) && !File.Exists(At("old1.txt")), vm.DialogTitle);
    vm.ConfirmDialogCommand.Execute(null);
    await bringing;
    Check("  ...then they are back, as they were", Enumerable.Range(1, 5).All(i => File.Exists(At($"old{i}.txt"))) && File.ReadAllText(At("old3.txt")).Trim() == "old 3" && !vm.HasWarning);
    Check("  ...and other edits are still there", File.ReadAllText(At("log.txt")) == "" && vm.Changes.Count == 2);

    vm.CommitMessage = "Shorter on purpose";
    await vm.StageAllCommand.ExecuteAsync(null);
    await vm.CommitCommand.ExecuteAsync(null);
    File.WriteAllText(At("log.txt"), filler);
    await vm.RefreshCommand.ExecuteAsync(null);
    vm.CommitMessage = "Back";
    await vm.StageAllCommand.ExecuteAsync(null);
    await vm.CommitCommand.ExecuteAsync(null);
    File.WriteAllText(At("log.txt"), "");
    await vm.RefreshCommand.ExecuteAsync(null);
    Check("a saved 'That's fine' doesn't cover the next time", vm.Warning?.Kind == UnusualKind.Emptied);

    vm.AcceptWarningCommand.Execute(null);
    for (int i = 1; i <= 10; i++) File.WriteAllText(At($"new{i}.txt"), "new\n");
    await vm.RefreshCommand.ExecuteAsync(null);
    Check("Home says why it's worth saving when a lot changed", vm.NextStep.Text.Contains("You've changed a lot since your last version: 11 files."), vm.NextStep.Text);
    for (int i = 1; i <= 10; i++) File.Delete(At($"new{i}.txt"));
    File.WriteAllText(At("log.txt"), filler);
    await vm.RefreshCommand.ExecuteAsync(null);
    File.WriteAllText(At("log.txt"), "");
    await vm.RefreshCommand.ExecuteAsync(null);

    Console.WriteLine("--- setting ---");
    vm.ShowWorkAlerts = false;
    Check("off: no warning or reminder, and remembered", !vm.HasWarning && vm.NextStep.Kind == NextStepKind.SaveChanges
          && !vm.CheckSaveReminder(DateTime.Now.AddHours(20)) && !store.Load().ShowWorkAlerts && !NewVm(rm, store).ShowWorkAlerts);
    vm.ShowWorkAlerts = true;
    Check("on again: the warning is back", vm.HasWarning);

    Console.WriteLine("--- demo ---");
    var demo = NewVm(new MockRepositoryManager());
    await demo.InitializeDashboardAsync(@"C:\Demo\Thesis");
    var chapter = demo.Changes.First(c => c.FilePath == "Chapter3_Methodology.docx");
    chapter.IsStaged = true;
    await demo.ToggleStageCommand.ExecuteAsync(chapter);
    Check("the demo shows it too", await WaitFor(() => demo.Suggestion?.Message == "Update Chapter3_Methodology.docx: edit 3.2 Data collection"), demo.Suggestion?.Message ?? "none");
}
catch (Exception ex)
{
    Check("no unexpected exception", false, ex.ToString());
}
finally
{
    try
    {
        foreach (var f in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(f, FileAttributes.Normal);   // Git marks some files read-only
        }
        Directory.Delete(temp, true);
    }
    catch (Exception) { }
}

Console.WriteLine($"{pass} passed, {fail} failed.");
return fail == 0 ? 0 : 1;
