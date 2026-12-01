using System.Resources;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NoteEvolution.Core.Books;
using NoteEvolution.Core.Links;
using NoteEvolution.Core.Storage;
using NoteEvolution.Pdf;
using NoteEvolution.TestSupport;
using NoteEvolution.UI.Components;
using NoteEvolution.UI.Components.Dialogs;
using NoteEvolution.UI.Resources;
using NoteEvolution.UI.State;

namespace NoteEvolution.UI.Tests;

public class DialogTests : UiTestContext
{
    /// <summary>
    /// The "[handled]" assistant computes its places with the AI in the background, which can take longer than bUnit's
    /// default second under load.
    /// </summary>
    private static readonly TimeSpan HandledWait = TimeSpan.FromSeconds(30);

    private const string JournalPath = "journals/2026_03_01.md";
    private const string NotesPath = "pages/Notizen.md";
    private const string IdoenPath = "pages/Ideen.md";
    private const string NoteId = "11111111-1111-4111-8111-111111111111";
    private const string BlockOne = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbb1";
    private const string BlockTwo = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbb2";
    private const string OrphanBlock = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbb9";
    private const string OrphanNote = "22222222-2222-4222-8222-222222222222";
    private const string MissingNote = "33333333-3333-4333-8333-333333333333";
    private const string GoneNote = "44444444-4444-4444-8444-444444444444";

    private static readonly UTF8Encoding Utf8 = new(false);

    private readonly FakePdfExporter _exporter = new();
    private readonly TempDir _out = new();

    public DialogTests()
    {
        Services.AddSingleton<IPdfExporter>(_exporter);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _out.Dispose();
        }

        base.Dispose(disposing);
    }

    private string Text(string key) => Services.GetRequiredService<IStringLocalizer<Strings>>()[key].Value;

    private static TestVault JournalVault() => TestVault.Create(
        ("pages/Buch - Alpha.md", "title:: Alpha\ntype:: book\n\n- # Eins\n\t- Erster Text\n"),
        (JournalPath, $"- Vertrauen wächst\n  id:: {NoteId}\n- Gedanke über Wolken\n"));

    private static string JournalFile(TestVault tv) => Path.Combine(tv.Root, JournalPath);

    /// <summary>The first journal block is changed locally and the file differently: a conflict is reported.</summary>
    private static async Task RaiseConflictAsync(IRenderedComponent<ConflictDialog>? dialog, VaultSession session, string path, string localText, string externalContent)
    {
        session.Vault.FindPageByPath(path)!.Roots[1].SetContent(localText);
        File.WriteAllText(path, externalContent, Utf8);
        if (dialog is null)
        {
            session.HandleExternalChange(path);
            return;
        }

        await dialog.InvokeAsync(() => session.HandleExternalChange(path));
    }

    private static string External(string text) => $"- Vertrauen wächst\n  id:: {NoteId}\n- {text}\n";

    // ---- ConflictDialog ----

    [Fact]
    public async Task ConflictDialog_ChoiceBoth_CallsResolveWithBoth()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<ConflictDialog>();
        Assert.Empty(cut.FindAll(".ne-conflict"));

        await RaiseConflictAsync(cut, session, JournalFile(tv), "Lokal geändert", External("Extern geändert"));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-conflict")));
        Assert.Equal("Lokal geändert", cut.Find(".ne-conflict-mine pre").TextContent);
        Assert.Equal("Extern geändert", cut.Find(".ne-conflict-theirs pre").TextContent);
        Assert.Equal(3, cut.FindAll(".ne-conflict-choice").Count);
        cut.Find("input[value='Both']").Change(true);

        cut.Find(".ne-conflict-confirm").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-conflict")));
        var saved = tv.Read(JournalPath);
        Assert.Contains("Lokal geändert", saved);
        Assert.Contains("Extern geändert", saved);
        Assert.False(session.HasOpenConflict(JournalFile(tv)));
        Assert.False(session.Vault.FindPageByPath(JournalFile(tv))!.IsDirty);
    }

    [Fact]
    public async Task ConflictDialog_ChoiceTheirs_TakesTheExternalVersion()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<ConflictDialog>();
        await RaiseConflictAsync(cut, session, JournalFile(tv), "Lokal geändert", External("Extern geändert"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-conflict")));

        cut.Find("input[value='Theirs']").Change(true);
        cut.Find(".ne-conflict-confirm").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-conflict")));
        Assert.Equal(External("Extern geändert"), tv.Read(JournalPath));
        Assert.False(session.HasOpenConflict(JournalFile(tv)));
    }

    [Fact]
    public async Task ConflictDialog_DefaultChoiceIsMine_KeepsLocalText()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<ConflictDialog>();
        await RaiseConflictAsync(cut, session, JournalFile(tv), "Lokal geändert", External("Extern geändert"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-conflict")));

        cut.Find(".ne-conflict-confirm").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-conflict")));
        Assert.Contains("Lokal geändert", tv.Read(JournalPath));
        Assert.DoesNotContain("Extern geändert", tv.Read(JournalPath));
    }

    [Fact]
    public async Task ConflictDialog_ExternalDelete_ShowsMissingExternalVersion_MineRecreatesFile()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<ConflictDialog>();
        session.Vault.FindPageByPath(JournalFile(tv))!.Roots[1].SetContent("Lokal geändert");
        File.Delete(JournalFile(tv));

        await cut.InvokeAsync(() => session.HandleExternalChange(JournalFile(tv)));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-conflict")));
        Assert.Equal(Text("ConflictExternalMissing"), cut.Find(".ne-conflict-theirs .ne-conflict-missing").TextContent);
        Assert.False(File.Exists(JournalFile(tv)));

        cut.Find(".ne-conflict-confirm").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-conflict")));
        Assert.Contains("Lokal geändert", tv.Read(JournalPath));
    }

    [Fact]
    public async Task ConflictDialog_LocalRemovedBlock_ShowsLocalRemoved()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<ConflictDialog>();
        var page = session.Vault.FindPageByPath(JournalFile(tv))!;
        page.RemoveBlock(page.Roots[1]);
        File.WriteAllText(JournalFile(tv), External("Extern geändert"), Utf8);

        await cut.InvokeAsync(() => session.HandleExternalChange(JournalFile(tv)));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-conflict")));
        Assert.Equal(Text("ConflictLocalRemoved"), cut.Find(".ne-conflict-mine .ne-conflict-missing").TextContent);
        Assert.Equal("Extern geändert", cut.Find(".ne-conflict-theirs pre").TextContent);
    }

    [Fact]
    public async Task ConflictDialog_FileChangedAgain_ShowsTheNewConflict()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<ConflictDialog>();
        await RaiseConflictAsync(cut, session, JournalFile(tv), "Lokal geändert", External("Extern geändert"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-conflict")));
        File.WriteAllText(JournalFile(tv), External("Noch einmal extern"), Utf8);

        cut.Find(".ne-conflict-confirm").Click();

        cut.WaitForAssertion(() => Assert.Equal("Noch einmal extern", cut.Find(".ne-conflict-theirs pre").TextContent));
        Assert.Single(cut.FindAll(".ne-conflict-again"));
        Assert.True(session.HasOpenConflict(JournalFile(tv)));
        Assert.Equal(External("Noch einmal extern"), tv.Read(JournalPath));
    }

    [Fact]
    public async Task ConflictDialog_ConflictClosedElsewhere_DialogDisappears()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<ConflictDialog>();
        await RaiseConflictAsync(cut, session, JournalFile(tv), "Lokal geändert", External("Extern geändert"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-conflict")));

        // The file takes the local text again: the next handling merges cleanly and the conflict is gone.
        File.WriteAllText(JournalFile(tv), External("Lokal geändert"), Utf8);
        await cut.InvokeAsync(() => session.HandleExternalChange(JournalFile(tv)));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-conflict")));
        Assert.False(session.HasOpenConflict(JournalFile(tv)));
    }

    [Fact]
    public async Task ConflictDialog_FileAccessDenied_ShowsErrorAndKeepsTheConflict()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // denying read access to the file owner needs a Windows ACL
        }

        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<ConflictDialog>();
        await RaiseConflictAsync(cut, session, JournalFile(tv), "Lokal geändert", External("Extern geändert"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-conflict")));
        var file = new FileInfo(JournalFile(tv));
        var deny = new System.Security.AccessControl.FileSystemAccessRule(
            System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.ReadData,
            System.Security.AccessControl.AccessControlType.Deny);
        var acl = file.GetAccessControl();
        acl.AddAccessRule(deny);
        file.SetAccessControl(acl);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllBytes(file.FullName));

            cut.Find(".ne-conflict-confirm").Click();

            Assert.Equal(Text("ConflictResolveFailed"), cut.Find(".ne-dialog-error").TextContent);
            Assert.Single(cut.FindAll(".ne-conflict"));
            Assert.True(session.HasOpenConflict(JournalFile(tv)));
        }
        finally
        {
            acl.RemoveAccessRule(deny);
            file.SetAccessControl(acl);
        }

        Assert.Equal(External("Extern geändert"), tv.Read(JournalPath));
    }

    // ---- LinkCheckDialog ----

    private static TestVault LinkVault() => TestVault.Create(
        ("pages/Buch - Alpha.md",
            "title:: Alpha\ntype:: book\n\n" +
            "- # Eins\n" +
            "\t- Erster Text\n" +
            $"\t  id:: {BlockOne}\n" +
            $"\t  source:: (({MissingNote}))\n" +
            "\t- ## Eins-A\n" +
            "\t\t- Zweiter Text\n" +
            $"\t\t  id:: {BlockTwo}\n" +
            $"\t\t  source:: (({GoneNote}))\n"),
        (IdoenPath,
            "- Waise\n" +
            $"  id:: {OrphanNote}\n" +
            $"  used-in:: [[Buch - Fehlt]] (({OrphanBlock}))\n" +
            "- Ohne Verweis\n" +
            $"  id:: {MissingNote}\n"));

    [Fact]
    public async Task LinkCheckDialog_AddsMissingUsages_AndListsTheRest()
    {
        using var tv = LinkVault();
        await OpenSessionAsync(tv);

        var cut = Render<LinkCheckDialog>();

        Assert.Contains("1", cut.Find(".ne-linkcheck-fixed").TextContent);
        Assert.Contains($"(({BlockOne}))", tv.Read(IdoenPath));
        Assert.Single(cut.FindAll(".ne-linkcheck-orphan"));
        Assert.Equal("Waise", cut.Find(".ne-linkcheck-note").TextContent);
        Assert.Single(cut.FindAll(".ne-linkcheck-goto"));
        Assert.Empty(cut.FindAll(".ne-linkcheck-missing"));
    }

    [Fact]
    public async Task LinkCheckDialog_MarkUnknown_CallsResolve()
    {
        using var tv = LinkVault();
        await OpenSessionAsync(tv);
        var cut = Render<LinkCheckDialog>();

        cut.Find(".ne-linkcheck-unknown").Click();

        var notes = tv.Read(IdoenPath);
        Assert.Contains("used-in:: [[Buch - Fehlt]]\n", notes);
        Assert.DoesNotContain(OrphanBlock, notes);
        // Still listed (the book does not exist) but nothing is left to mark.
        Assert.Single(cut.FindAll(".ne-linkcheck-orphan"));
        Assert.Empty(cut.FindAll(".ne-linkcheck-unknown"));
    }

    [Fact]
    public async Task LinkCheckDialog_NothingToReport_SaysSo()
    {
        using var tv = JournalVault();
        await OpenSessionAsync(tv);

        var cut = Render<LinkCheckDialog>();

        Assert.Single(cut.FindAll(".ne-linkcheck-clean"));
        Assert.Empty(cut.FindAll(".ne-linkcheck-fixed"));
    }

    [Fact]
    public async Task LinkCheckDialog_Remove_RemovesTheEntry()
    {
        using var tv = LinkVault();
        await OpenSessionAsync(tv);
        var cut = Render<LinkCheckDialog>();

        cut.Find(".ne-linkcheck-remove").Click();

        Assert.DoesNotContain("Buch - Fehlt", tv.Read(IdoenPath));
        Assert.Empty(cut.FindAll(".ne-linkcheck-orphan"));
    }

    [Fact]
    public async Task LinkCheckDialog_BrokenSource_ClickJumpsToTheSection_AndCloses()
    {
        using var tv = LinkVault();
        var session = await OpenSessionAsync(tv);
        var closed = 0;
        var flushed = 0;
        State.FlushEditor = () =>
        {
            flushed++;
            return Task.CompletedTask;
        };
        var cut = Render<LinkCheckDialog>(p => p.Add(c => c.OnClose, EventCallback.Factory.Create(this, () => closed++)));

        cut.Find(".ne-linkcheck-goto").Click();

        var section = session.Vault.FindBook("Buch - Alpha")!.Root.Children.First().Children.First();
        Assert.Equal("Eins-A", section.Title);
        cut.WaitForAssertion(() => Assert.Equal(section.Key, State.CurrentSectionKey));
        Assert.Equal(1, flushed);
        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task LinkCheckDialog_OpenConflictOnNote_RefusesToResolve()
    {
        using var tv = LinkVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<LinkCheckDialog>();
        var path = Path.Combine(tv.Root, IdoenPath);
        session.Vault.FindPageByPath(path)!.Roots[1].SetContent("Lokal geändert");
        File.WriteAllText(path, Utf8.GetString(File.ReadAllBytes(path)).Replace("Ohne Verweis", "Extern geändert"), Utf8);
        session.HandleExternalChange(path);
        Assert.True(session.HasOpenConflict(path));
        var before = tv.Read(IdoenPath);

        cut.Find(".ne-linkcheck-remove").Click();

        Assert.Equal(before, tv.Read(IdoenPath));
        Assert.Equal(Text("LinkCheckConflict"), cut.Find(".ne-dialog-error").TextContent);
    }

    [Fact]
    public async Task LinkCheckDialog_CrossRefsWithoutTarget_ListedWithTheirPlace_RemoveKeepsTheText()
    {
        const string gone = "0190c000-0000-7000-8000-00000000dead";
        using var tv = TestVault.Create(
            ("pages/Buch - Alpha.md",
                "title:: Alpha\ntype:: book\n\n" +
                "- # Eins\n" +
                $"\t- Siehe (({gone})) dort\n" +
                "\t- Anderer Text\n"));
        await OpenSessionAsync(tv);

        var cut = Render<LinkCheckDialog>();

        Assert.Equal(Text("LinkCheckCrossRefs"), cut.Find(".ne-linkcheck-crossrefs-title").TextContent);
        Assert.Equal("Querverweise ohne Ziel", Text("LinkCheckCrossRefs"));
        var item = cut.Find(".ne-linkcheck-crossref");
        Assert.Contains("Buch - Alpha", item.TextContent);
        Assert.Contains("Siehe", item.TextContent);
        Assert.Empty(cut.FindAll(".ne-linkcheck-clean"));

        // Removing cannot be undone: it asks first, and "Abbrechen" changes nothing.
        cut.Find(".ne-linkcheck-crossrefs-remove").Click();
        Assert.Equal("1 Verweis entfernen? Das lässt sich nicht rückgängig machen.", cut.Find(".ne-linkcheck-crossrefs-confirm").TextContent);
        cut.Find(".ne-linkcheck-crossrefs-no").Click();
        Assert.Empty(cut.FindAll(".ne-linkcheck-crossrefs-confirm"));
        Assert.Contains($"(({gone}))", tv.Read("pages/Buch - Alpha.md"));

        cut.Find(".ne-linkcheck-crossrefs-remove").Click();
        Assert.Equal("Ja", cut.Find(".ne-linkcheck-crossrefs-yes").TextContent);
        cut.Find(".ne-linkcheck-crossrefs-yes").Click();

        AssertSameBesidesNewIds(
            "title:: Alpha\ntype:: book\n\n- # Eins\n\t- Siehe dort\n\t- Anderer Text\n", tv.Read("pages/Buch - Alpha.md"));
        Assert.Empty(cut.FindAll(".ne-linkcheck-crossrefs-confirm"));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-linkcheck-crossref")));
        Assert.Single(cut.FindAll(".ne-linkcheck-clean"));
        Assert.Contains("1", cut.Find(".ne-linkcheck-crossrefs-removed").TextContent);
    }

    [Fact]
    public async Task LinkCheckDialog_CrossRefsInAReadOnlyBook_NotRemoved_SaysHowMany()
    {
        const string gone = "0190c000-0000-7000-8000-00000000dead";
        var text = "title:: Alpha\ntype:: book\n\n- # Eins\n" + $"\t- Siehe (({gone})) dort\n" + "- ```\n  offen\n";
        using var tv = TestVault.Create(("pages/Buch - Alpha.md", text));
        await OpenSessionAsync(tv);
        var cut = Render<LinkCheckDialog>();

        cut.Find(".ne-linkcheck-crossrefs-remove").Click();
        cut.Find(".ne-linkcheck-crossrefs-yes").Click();

        Assert.Equal(text, tv.Read("pages/Buch - Alpha.md"));
        cut.WaitForAssertion(() => Assert.Equal(string.Format(Text("LinkCheckCrossRefsReadOnly"), 1), cut.Find(".ne-dialog-error").TextContent));
        Assert.Single(cut.FindAll(".ne-linkcheck-crossref"));
    }

    private const string AppendixGone = "0190c000-0000-7000-8000-00000000dead";
    private const string AppendixPerson = "0190c000-0000-7000-8000-000000000001";
    private const string AppendixPerson2 = "0190c000-0000-7000-8000-000000000002";
    private const string AppendixSource = "0190c000-0000-7000-8000-000000000003";

    private static TestVault AppendixProblemVault() => TestVault.Create(
        ("pages/Buch - Alpha.md",
            "title:: Alpha\ntype:: book\n\n" +
            "- # Eins\n" +
            $"\t- Beleg {{{{quelle (({AppendixGone})) S. 2}}}} dort\n" +
            $"- # Menschen\n  anhang:: menschen\n\t- Eva\n\t  id:: {AppendixPerson}\n\t  kuerzel:: AB\n" +
            $"\t- Adam\n\t  id:: {AppendixPerson2}\n\t  kuerzel:: ab\n" +
            $"- # Quellen\n  anhang:: quellen\n\t- Werk\n\t  id:: {AppendixSource}\n\t  autoren:: (({AppendixPerson})), (({AppendixGone}))\n" +
            "- # Noch ein Glossar\n  anhang:: glossar\n- # Glossar\n  anhang:: glossar\n"));

    [Fact]
    public async Task LinkCheckDialog_AppendixProblems_ListedInThreeGroups_RemoveAsksFirst()
    {
        using var tv = AppendixProblemVault();
        await OpenSessionAsync(tv);

        var cut = Render<LinkCheckDialog>();

        Assert.Equal("Verweise auf fehlende Einträge", cut.Find(".ne-linkcheck-appendixrefs-title").TextContent);
        Assert.Equal("Doppelte Anhang-Abschnitte", cut.Find(".ne-linkcheck-duplicate-sections-title").TextContent);
        Assert.Equal("Doppelte Kürzel", cut.Find(".ne-linkcheck-duplicate-abbreviations-title").TextContent);
        Assert.Equal(2, cut.FindAll(".ne-linkcheck-appendixref").Count);
        Assert.Single(cut.FindAll(".ne-linkcheck-duplicate-section"));
        Assert.Contains("Eva, Adam", cut.Find(".ne-linkcheck-duplicate-abbreviation").TextContent);
        Assert.Empty(cut.FindAll(".ne-linkcheck-clean"));

        // Removing asks first, and "Abbrechen" changes nothing.
        cut.Find(".ne-linkcheck-appendixrefs-remove").Click();
        Assert.Equal("2 Verweise entfernen? Das lässt sich nicht rückgängig machen.", cut.Find(".ne-linkcheck-appendixrefs-confirm").TextContent.Trim());
        cut.Find(".ne-linkcheck-appendixrefs-no").Click();
        Assert.Empty(cut.FindAll(".ne-linkcheck-appendixrefs-confirm"));
        Assert.Contains("{{quelle", tv.Read("pages/Buch - Alpha.md"));

        cut.Find(".ne-linkcheck-appendixrefs-remove").Click();
        cut.Find(".ne-linkcheck-appendixrefs-yes").Click();

        var text = tv.Read("pages/Buch - Alpha.md");
        Assert.Contains("\t- Beleg dort\n", text);
        Assert.Contains($"autoren:: (({AppendixPerson}))\n", text);
        Assert.DoesNotContain(AppendixGone, text);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-linkcheck-appendixref")));
        Assert.Contains("2", cut.Find(".ne-linkcheck-appendixrefs-removed").TextContent);
        // The two hints stay: they are only told.
        Assert.Single(cut.FindAll(".ne-linkcheck-duplicate-section"));
        Assert.Single(cut.FindAll(".ne-linkcheck-duplicate-abbreviation"));
    }

    [Fact]
    public async Task LinkCheckDialog_AppendixRefsInAReadOnlyBook_NotRemoved_SaysHowMany()
    {
        var text = "title:: Alpha\ntype:: book\n\n- # Eins\n" +
                   $"\t- Beleg {{{{quelle (({AppendixGone}))}}}} dort\n" + "- ```\n  offen\n";
        using var tv = TestVault.Create(("pages/Buch - Alpha.md", text));
        await OpenSessionAsync(tv);
        var cut = Render<LinkCheckDialog>();

        cut.Find(".ne-linkcheck-appendixrefs-remove").Click();
        cut.Find(".ne-linkcheck-appendixrefs-yes").Click();

        Assert.Equal(text, tv.Read("pages/Buch - Alpha.md"));
        cut.WaitForAssertion(() => Assert.Equal(string.Format(Text("LinkCheckAppendixRefsReadOnly"), 1), cut.Find(".ne-dialog-error").TextContent));
        Assert.Single(cut.FindAll(".ne-linkcheck-appendixref"));
    }

    [Fact]
    public void Shell_OpeningAVaultWithLinkProblems_ShowsTheLinkCheck()
    {
        using var tv = LinkVault();
        Settings.LastVault = tv.Root;

        var cut = Render<Shell>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-linkcheck-dialog")));
        Assert.Single(cut.FindAll(".ne-linkcheck-orphan"));
        cut.Find(".ne-linkcheck-close").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-linkcheck-dialog")));
    }

    // ---- HandledWizard ----

    private static TestVault HandledVault() => TestVault.Create(
        ("pages/Buch - Alpha.md", "title:: Alpha\ntype:: book\n\n- # Eins\n"),
        ("pages/Buch - Beta.md", "title:: Beta\ntype:: book\n\n- # Zwei\n"),
        (NotesPath, "- [handled] Eins\n- [handled] Zwei\n- Drei\n"));

    [Fact]
    public async Task HandledWizard_DeselectedItemsNotConverted()
    {
        using var tv = HandledVault();
        var session = await OpenSessionAsync(tv);
        var flushed = 0;
        State.FlushEditor = () =>
        {
            flushed++;
            return Task.CompletedTask;
        };
        var cut = Render<HandledWizard>();
        var boxes = cut.FindAll(".ne-handled-item input[type=checkbox]");
        Assert.Equal(2, boxes.Count);
        Assert.All(boxes, box => Assert.False(box.HasAttribute("checked")));

        boxes[0].Change(true);
        cut.Find(".ne-handled-convert").Click();
        Assert.Single(cut.FindAll(".ne-handled-confirm-text"));
        Assert.Equal("- [handled] Eins\n- [handled] Zwei\n- Drei\n", tv.Read(NotesPath));
        cut.WaitForElement(".ne-handled-yes").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-handled-done")), HandledWait);
        Assert.Equal("- Eins\n  used-in:: [[Buch - Alpha]]\n- [handled] Zwei\n- Drei\n", tv.Read(NotesPath));
        Assert.Equal(1, flushed);
        Assert.Single(session.Handled.Find());
    }

    [Fact]
    public async Task HandledWizard_BookSelection_ChoosesTheBook()
    {
        using var tv = HandledVault();
        await OpenSessionAsync(tv);
        var cut = Render<HandledWizard>();

        cut.Find(".ne-handled-book-select").Change("Buch - Beta");
        CheckAll(cut);
        cut.Find(".ne-handled-convert").Click();
        cut.WaitForElement(".ne-handled-yes").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-handled-done")), HandledWait);
        Assert.Equal("- Eins\n  used-in:: [[Buch - Beta]]\n- Zwei\n  used-in:: [[Buch - Beta]]\n- Drei\n", tv.Read(NotesPath));
    }

    [Fact]
    public async Task HandledWizard_NothingSelected_CannotConvert()
    {
        using var tv = HandledVault();
        await OpenSessionAsync(tv);
        var cut = Render<HandledWizard>();

        Assert.True(cut.Find(".ne-handled-convert").HasAttribute("disabled"));
        cut.FindAll(".ne-handled-item input[type=checkbox]")[0].Change(true);
        Assert.False(cut.Find(".ne-handled-convert").HasAttribute("disabled"));
        cut.FindAll(".ne-handled-item input[type=checkbox]")[0].Change(false);
        Assert.True(cut.Find(".ne-handled-convert").HasAttribute("disabled"));
    }

    [Fact]
    public async Task HandledWizard_ReadOnlyNotePage_IsListedButNotConverted()
    {
        using var tv = TestVault.Create(
            ("pages/Buch - Alpha.md", "title:: Alpha\ntype:: book\n\n- # Eins\n"),
            (NotesPath, "- [handled] Eins\n"),
            ("pages/Kaputt.md", "- [handled] Kaputt\n```\nnicht geschlossen\n"));
        var session = await OpenSessionAsync(tv);
        Assert.True(session.Vault.FindPageByPath(Path.Combine(tv.Root, "pages/Kaputt.md"))!.IsReadOnly);

        var cut = Render<HandledWizard>();

        Assert.Equal(2, cut.FindAll(".ne-handled-item").Count);
        Assert.Single(cut.FindAll(".ne-handled-readonly"));
        CheckAll(cut);
        cut.Find(".ne-handled-convert").Click();
        cut.WaitForElement(".ne-handled-yes").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-handled-done")), HandledWait);
        Assert.Equal("- Eins\n  used-in:: [[Buch - Alpha]]\n", tv.Read(NotesPath));
    }

    [Fact]
    public async Task HandledWizard_OpenConflictOnTheNotePage_IsRefused()
    {
        using var tv = HandledVault();
        var session = await OpenSessionAsync(tv);
        var path = Path.Combine(tv.Root, NotesPath);
        session.Vault.FindPageByPath(path)!.Roots[0].SetContent("[handled] Lokal");
        const string external = "- [handled] Extern\n- [handled] Zwei\n- Drei\n";
        File.WriteAllText(path, external, Utf8);
        session.HandleExternalChange(path);
        Assert.True(session.HasOpenConflict(path));
        var cut = Render<HandledWizard>();

        CheckAll(cut);
        cut.Find(".ne-handled-convert").Click();
        cut.WaitForElement(".ne-handled-yes").Click();

        cut.WaitForAssertion(() => Assert.Equal(Text("AssistantConflict"), cut.Find(".ne-dialog-error").TextContent));
        Assert.Equal(external, tv.Read(NotesPath));
    }

    [Fact]
    public async Task HandledWizard_OpensWithNothingChecked_AndConvertingKeepsTheDialogOpen()
    {
        using var tv = HandledVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<HandledWizard>();
        Assert.All(cut.FindAll(".ne-handled-item input[type=checkbox]"), box => Assert.False(box.HasAttribute("checked")));

        cut.FindAll(".ne-handled-item input[type=checkbox]")[0].Change(true);
        cut.Find(".ne-handled-convert").Click();
        cut.WaitForElement(".ne-handled-yes").Click();

        cut.WaitForAssertion(() => Assert.Equal(string.Format(Text("HandledDone"), 1), cut.Find(".ne-handled-done").TextContent), HandledWait);
        Assert.Equal("1 umgewandelt", cut.Find(".ne-handled-done").TextContent);
        Assert.Equal("- Eins\n  used-in:: [[Buch - Alpha]]\n- [handled] Zwei\n- Drei\n", tv.Read(NotesPath));
        Assert.Single(cut.FindAll(".ne-handled-item"));
        Assert.Contains("Zwei", cut.Find(".ne-handled-item").TextContent);
        Assert.False(cut.Find(".ne-handled-item input[type=checkbox]").HasAttribute("checked"));
        Assert.True(cut.Find(".ne-handled-convert").HasAttribute("disabled"));
        Assert.Single(session.Handled.Find());

        // The rest in the same dialog; the list is then empty.
        cut.Find(".ne-handled-item input[type=checkbox]").Change(true);
        cut.Find(".ne-handled-convert").Click();
        cut.WaitForElement(".ne-handled-yes").Click();
        cut.WaitForAssertion(() => Assert.Equal("Keine [handled]-Notizen mehr", cut.Find(".ne-handled-none").TextContent), HandledWait);
        Assert.Equal("1 umgewandelt", cut.Find(".ne-handled-done").TextContent);
    }

    [Fact]
    public async Task HandledWizard_Close_RaisesOnClose()
    {
        using var tv = HandledVault();
        await OpenSessionAsync(tv);
        var closed = 0;
        var cut = Render<HandledWizard>(p => p.Add(c => c.OnClose, EventCallback.Factory.Create(this, () => closed++)));

        cut.Find(".ne-handled-close").Click();

        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task HandledWizard_NoteOnAPageThatCannotBeWritten_StaysAndBothCountsAreShown()
    {
        const string second = "pages/Zweit.md";
        using var tv = TestVault.Create(
            ("pages/Buch - Alpha.md", "title:: Alpha\ntype:: book\n\n- # Eins\n"),
            (NotesPath, "- [handled] Eins\n"),
            (second, "- [handled] Fremd\n"));
        await OpenSessionAsync(tv);
        var cut = Render<HandledWizard>();
        CheckAll(cut);
        var path = Path.Combine(tv.Root, second.Replace('/', Path.DirectorySeparatorChar));
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            cut.Find(".ne-handled-convert").Click();
            cut.WaitForElement(".ne-handled-yes").Click();

            cut.WaitForAssertion(() => Assert.Equal("1 umgewandelt, 1 fehlgeschlagen", cut.Find(".ne-handled-done").TextContent), HandledWait);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }

        Assert.Equal("- Eins\n  used-in:: [[Buch - Alpha]]\n", tv.Read(NotesPath));
        Assert.Equal("- [handled] Fremd\n", tv.Read(second));
        Assert.Single(cut.FindAll(".ne-handled-item"));
        Assert.Contains("Fremd", cut.Find(".ne-handled-item").TextContent);
    }

    /// <summary>Checks every box that can be checked (the wizard opens with none checked).</summary>
    internal static void CheckAll(IRenderedComponent<HandledWizard> cut)
    {
        for (var i = 0; i < cut.FindAll(".ne-handled-item").Count; i++)
        {
            var box = cut.FindAll(".ne-handled-item input[type=checkbox]")[i];
            if (!box.HasAttribute("checked") && !box.HasAttribute("disabled"))
            {
                box.Change(true);
            }
        }
    }

    // ---- DraftWizard ----

    private static TestVault DraftVault() => TestVault.Create(
        ("pages/Buch - Alpha.md", "title:: Alpha\ntype:: book\n\n- # Eins\n"),
        ("pages/Entwurf.md", "- Kapitel\n\t- Abschnitt\n\t\t- Ein Satz hier.\n"));

    private static IEnumerable<string> Levels(IRenderedComponent<DraftWizard> cut) =>
        cut.FindAll(".ne-draft-level").Select(e => e.TextContent);

    [Fact]
    public async Task DraftWizard_ToggleUpdatesLevels()
    {
        using var tv = DraftVault();
        await OpenSessionAsync(tv);
        var cut = Render<DraftWizard>();
        Assert.Equal(["Entwurf"], cut.FindAll(".ne-draft-page").Select(e => e.TextContent));

        cut.Find(".ne-draft-page").Click();

        Assert.Equal(["H1", "H2"], Levels(cut));
        cut.FindAll(".ne-draft-toggle")[0].Click();
        Assert.Equal(["H1"], Levels(cut));
        cut.FindAll(".ne-draft-toggle")[2].Click();
        Assert.Equal(["H1", "H2"], Levels(cut));
        Assert.Equal("false", cut.FindAll(".ne-draft-toggle")[0].GetAttribute("aria-pressed"));
    }

    [Fact]
    public async Task DraftWizard_OnlyPlainPagesCanBeChosen()
    {
        using var tv = TestVault.Create(
            ("pages/Buch - Alpha.md", "title:: Alpha\ntype:: book\n\n- # Eins\n"),
            ("pages/Entwurf.md", "- Kapitel\n\t- Text\n"),
            ("pages/Kaputt.md", "- Kapitel\n```\nnicht geschlossen\n"));
        await OpenSessionAsync(tv);

        var cut = Render<DraftWizard>();

        Assert.Equal(["Entwurf"], cut.FindAll(".ne-draft-page").Select(e => e.TextContent));
    }

    [Fact]
    public async Task DraftWizard_Convert_WritesHeadings_AndTheBookAppearsInTheSelection()
    {
        using var tv = DraftVault();
        var session = await OpenSessionAsync(tv);
        var flushed = 0;
        State.FlushEditor = () =>
        {
            flushed++;
            return Task.CompletedTask;
        };
        var header = Render<HeaderBar>();
        Assert.Equal(["Alpha"], header.FindAll(".ne-book-select .ne-book-option").Select(o => o.TextContent));
        var cut = Render<DraftWizard>();
        cut.Find(".ne-draft-page").Click();

        cut.Find(".ne-draft-convert").Click();
        Assert.Single(cut.FindAll(".ne-draft-confirm-text"));
        Assert.DoesNotContain("# Kapitel", tv.Read("pages/Entwurf.md"));
        cut.Find(".ne-draft-yes").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-draft-done")));
        var saved = tv.Read("pages/Entwurf.md");
        Assert.Contains("- # Kapitel", saved);
        Assert.Contains("- ## Abschnitt", saved);
        Assert.Contains("Ein Satz hier.", saved);
        Assert.Contains("type:: book", saved);
        Assert.Equal(1, flushed);
        Assert.NotNull(session.Vault.FindBook("Entwurf"));
        header.WaitForAssertion(() => Assert.Equal(["Alpha", "Entwurf"], header.FindAll(".ne-book-select .ne-book-option").Select(o => o.TextContent)));
    }

    [Fact]
    public async Task DraftWizard_TooDeepOutline_ShowsErrorAndChangesNothing()
    {
        const string deep = "- a\n\t- b\n\t\t- c\n\t\t\t- d\n\t\t\t\t- e\n\t\t\t\t\t- f\n\t\t\t\t\t\t- g\n\t\t\t\t\t\t\t- Ein Satz hier.\n";
        using var tv = TestVault.Create(
            ("pages/Buch - Alpha.md", "title:: Alpha\ntype:: book\n\n- # Eins\n"),
            ("pages/Tief.md", deep));
        await OpenSessionAsync(tv);
        var cut = Render<DraftWizard>();
        cut.Find(".ne-draft-page").Click();
        Assert.Contains("H7", Levels(cut));

        cut.Find(".ne-draft-convert").Click();
        cut.Find(".ne-draft-yes").Click();

        cut.WaitForAssertion(() => Assert.Equal(Text("DraftInvalid"), cut.Find(".ne-dialog-error").TextContent));
        Assert.Equal(deep, tv.Read("pages/Tief.md"));
        Assert.Empty(cut.FindAll(".ne-draft-done"));
    }

    // ---- PdfExportDialog ----

    private async Task<(VaultSession Session, string Target)> PdfSetupAsync(TestVault tv)
    {
        var session = await OpenSessionAsync(tv);
        var target = Path.Combine(_out.Path, "Alpha.pdf");
        Platform.SaveFileToPick = target;
        return (session, target);
    }

    private const string PdfNoteId = "0190a000-0000-7000-8000-0000000000aa";

    private static TestVault PdfVault() => TestVault.Create(
        ("pages/Buch - Alpha.md", "title:: Alpha\ntype:: book\n\n- # Eins\n\t- Erster Text\n- # Zwei\n"),
        (JournalPath, $"- Notiz\n  id:: {PdfNoteId}\n"));

    [Fact]
    public async Task PdfExportDialog_ShowsWarningsAfterExport()
    {
        using var tv = PdfVault();
        var (session, target) = await PdfSetupAsync(tv);
        _exporter.Warnings = ["Ein Bild konnte nicht eingebettet werden."];
        var cut = Render<PdfExportDialog>();

        cut.Find(".ne-pdf-export").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-pdf-saved")));
        Assert.Equal(["Ein Bild konnte nicht eingebettet werden."], cut.FindAll(".ne-pdf-warnings li").Select(e => e.TextContent));
        Assert.True(File.Exists(target));
        Assert.Equal("Alpha.pdf", Platform.LastSuggestedName);
        var call = Assert.Single(_exporter.Calls);
        Assert.Null(call.Scope);
        Assert.Equal(PdfPageSize.A4, call.Options.Size);
        // Only pictures inside the open vault are embedded.
        Assert.Equal(session.Vault.Root, call.VaultRoot);
        // The exporter can tell a reference to a note (left out as before) from one to an unknown id (missing).
        Assert.True(call.KnownElsewhere!(Guid.Parse(PdfNoteId)));
        Assert.False(call.KnownElsewhere(Guid.NewGuid()));
        // The finished PDF opens in the system's viewer.
        Assert.Equal([target], Platform.OpenedUris);
    }

    [Fact]
    public async Task PdfExportDialog_NoWarnings_SaysSo()
    {
        using var tv = PdfVault();
        await PdfSetupAsync(tv);
        var cut = Render<PdfExportDialog>();

        cut.Find(".ne-pdf-export").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-pdf-nowarnings")));
        Assert.Empty(cut.FindAll(".ne-pdf-warnings"));
    }

    [Fact]
    public async Task PdfExportDialog_PdfDoesNotOpen_SaysSoAndKeepsTheResult()
    {
        using var tv = PdfVault();
        await PdfSetupAsync(tv);
        Platform.OpenFailure = new System.ComponentModel.Win32Exception("Keine Anwendung");
        var cut = Render<PdfExportDialog>();

        cut.Find(".ne-pdf-export").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-pdf-saved")));
        Assert.Equal(Text("PdfOpenFailed"), cut.Find(".ne-pdf-open-failed").TextContent);
        Assert.Empty(cut.FindAll(".ne-dialog-error"));
    }

    [Fact]
    public async Task PdfExportDialog_SectionScopeAndA5_ArePassedOn()
    {
        using var tv = PdfVault();
        var (session, _) = await PdfSetupAsync(tv);
        var section = session.Vault.FindBook("Buch - Alpha")!.Root.Children.First();
        State.CurrentSectionKey = section.Key;
        var cut = Render<PdfExportDialog>();
        Assert.True(cut.Find("input[value='section']").HasAttribute("checked"));

        cut.Find("input[value='A5']").Change(true);
        cut.Find(".ne-pdf-export").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-pdf-saved")));
        var call = Assert.Single(_exporter.Calls);
        Assert.Equal(section.Key, call.Scope);
        Assert.Equal(PdfPageSize.A5, call.Options.Size);
    }

    [Fact]
    public async Task PdfExportDialog_BookRootSelected_SectionScopeIsNotOffered()
    {
        using var tv = PdfVault();
        await PdfSetupAsync(tv);

        var cut = Render<PdfExportDialog>();

        Assert.True(cut.Find("input[value='section']").HasAttribute("disabled"));
        Assert.True(cut.Find("input[value='book']").HasAttribute("checked"));
    }

    [Fact]
    public async Task PdfExportDialog_CancelledPicker_ExportsNothing()
    {
        using var tv = PdfVault();
        await OpenSessionAsync(tv);
        Platform.SaveFileToPick = null;
        var cut = Render<PdfExportDialog>();

        cut.Find(".ne-pdf-export").Click();

        Assert.Empty(_exporter.Calls);
        Assert.Empty(cut.FindAll(".ne-pdf-saved"));
        Assert.Empty(cut.FindAll(".ne-dialog-error"));
        Assert.Empty(Platform.OpenedUris);
    }

    [Fact]
    public async Task PdfExportDialog_ExporterFails_ShowsErrorAndRemovesTheIncompleteFile()
    {
        using var tv = PdfVault();
        var (_, target) = await PdfSetupAsync(tv);
        _exporter.Failure = new InvalidOperationException("kaputt");
        var cut = Render<PdfExportDialog>();

        cut.Find(".ne-pdf-export").Click();

        cut.WaitForAssertion(() => Assert.Equal(Text("PdfFailed"), cut.Find(".ne-dialog-error").TextContent));
        Assert.False(File.Exists(target));
        Assert.Empty(cut.FindAll(".ne-pdf-saved"));
        Assert.Empty(Platform.OpenedUris);
    }

    private async Task<IRenderedComponent<PdfExportDialog>> RenderPrintDialogAsync(TestVault tv)
    {
        await PdfSetupAsync(tv);
        var cut = Render<PdfExportDialog>();
        cut.Find("input[value='print']").Change(true);
        return cut;
    }

    private PdfOptions Export(IRenderedComponent<PdfExportDialog> cut)
    {
        var before = _exporter.Calls.Count;
        cut.Find(".ne-pdf-export").Click();
        cut.WaitForAssertion(() => Assert.Equal(before + 1, _exporter.Calls.Count));
        return _exporter.Calls[^1].Options;
    }

    [Fact]
    public async Task PdfExportDialog_PrintFieldsOnlyWithPrint()
    {
        using var tv = PdfVault();
        await PdfSetupAsync(tv);
        var cut = Render<PdfExportDialog>();
        Assert.Empty(cut.FindAll(".ne-pdf-format"));
        Assert.Empty(cut.FindAll(".ne-pdf-bleed"));

        cut.Find("input[value='print']").Change(true);

        Assert.Single(cut.FindAll(".ne-pdf-format"));
        Assert.Single(cut.FindAll(".ne-pdf-bleed"));
        Assert.Empty(cut.FindAll(".ne-pdf-width"));
    }

    [Fact]
    public async Task PdfExportDialog_PrintPreset_IsPassedOn()
    {
        using var tv = PdfVault();
        var cut = await RenderPrintDialogAsync(tv);

        cut.Find(".ne-pdf-format").Change("135x215");
        var options = Export(cut);

        Assert.Equal(new PrintLayout(135, 215, 0, false), options.Print);
    }

    [Theory]
    [InlineData("190,5")]
    [InlineData("190.5")]
    public async Task PdfExportDialog_CustomFormatBleedAndMarks_ArePassedOn(string height)
    {
        using var tv = PdfVault();
        var cut = await RenderPrintDialogAsync(tv);

        cut.Find(".ne-pdf-format").Change("custom");
        cut.Find(".ne-pdf-width").Change("125");
        cut.Find(".ne-pdf-height").Change(height);
        cut.Find(".ne-pdf-bleed").Change("3");
        cut.Find(".ne-pdf-marks").Change(true);
        var options = Export(cut);

        Assert.Equal(new PrintLayout(125, 190.5f, 3, true), options.Print);
        Assert.Equal("190,5", cut.Find(".ne-pdf-height").GetAttribute("value"));
    }

    [Fact]
    public async Task PdfExportDialog_SimpleSizes_PassNoPrint()
    {
        using var tv = PdfVault();
        await PdfSetupAsync(tv);
        var cut = Render<PdfExportDialog>();

        cut.Find("input[value='A5']").Change(true);
        var options = Export(cut);

        Assert.Null(options.Print);
        Assert.Equal(PdfPageSize.A5, options.Size);
    }

    [Theory]
    [InlineData("width", "99")]
    [InlineData("height", "301")]
    [InlineData("width", "")]
    [InlineData("bleed", "11")]
    [InlineData("bleed", "x")]
    public async Task PdfExportDialog_OutOfRange_DisablesExport(string field, string value)
    {
        using var tv = PdfVault();
        var cut = await RenderPrintDialogAsync(tv);
        cut.Find(".ne-pdf-format").Change("custom");
        Assert.False(cut.Find(".ne-pdf-export").HasAttribute("disabled"));

        cut.Find($".ne-pdf-{field}").Change(value);

        Assert.True(cut.Find(".ne-pdf-export").HasAttribute("disabled"));
        Assert.Single(cut.FindAll(".ne-pdf-range"));
    }

    [Fact]
    public async Task PdfExportDialog_MarksNeedBleed()
    {
        using var tv = PdfVault();
        var cut = await RenderPrintDialogAsync(tv);
        Assert.True(cut.Find(".ne-pdf-marks").HasAttribute("disabled"));
        cut.Find(".ne-pdf-bleed").Change("3");
        cut.Find(".ne-pdf-marks").Change(true);

        cut.Find(".ne-pdf-bleed").Change("0");
        var options = Export(cut);

        Assert.True(cut.Find(".ne-pdf-marks").HasAttribute("disabled"));
        Assert.False(options.Print!.CropMarks);
        Assert.Equal(0, options.Print.BleedMm);
    }

    [Fact]
    public async Task PdfExportDialog_RemembersTheSettings()
    {
        using var tv = PdfVault();
        var cut = await RenderPrintDialogAsync(tv);
        cut.Find(".ne-pdf-format").Change("custom");
        cut.Find(".ne-pdf-width").Change("125");
        cut.Find(".ne-pdf-height").Change("190");
        cut.Find(".ne-pdf-bleed").Change("3");
        cut.Find(".ne-pdf-marks").Change(true);
        Export(cut);

        Assert.True(Settings.PdfPrint);
        Assert.Equal("custom", Settings.PdfPrintFormat);
        Assert.Equal(125, Settings.PdfPrintWidthMm);
        Assert.Equal(190, Settings.PdfPrintHeightMm);
        Assert.Equal(3, Settings.PdfBleedMm);
        Assert.True(Settings.PdfCropMarks);
        Assert.Equal(3, UiSettings.Load(Platform.UserDataDirectory).PdfBleedMm);

        var again = Render<PdfExportDialog>();
        Assert.True(again.Find("input[value='print']").HasAttribute("checked"));
        Assert.Equal("custom", again.Find(".ne-pdf-format option[selected]").GetAttribute("value"));
        Assert.Equal("125", again.Find(".ne-pdf-width").GetAttribute("value"));
        Assert.Equal("190", again.Find(".ne-pdf-height").GetAttribute("value"));
        Assert.Equal("3", again.Find(".ne-pdf-bleed").GetAttribute("value"));
        Assert.True(again.Find(".ne-pdf-marks").HasAttribute("checked"));
    }

    [Fact]
    public async Task PdfExportDialog_RemembersTheSimpleSize()
    {
        using var tv = PdfVault();
        await PdfSetupAsync(tv);
        var cut = Render<PdfExportDialog>();
        cut.Find("input[value='A5']").Change(true);
        Export(cut);

        var again = Render<PdfExportDialog>();

        Assert.True(again.Find("input[value='A5']").HasAttribute("checked"));
        Assert.False(again.Find("input[value='print']").HasAttribute("checked"));
        Assert.Equal(PdfPageSize.A5, Settings.PdfSize);
    }

    [Fact]
    public async Task PdfExportDialog_FailedSave_DoesNotBlockTheExport()
    {
        using var tv = PdfVault();
        await PdfSetupAsync(tv);
        // A directory where ui.json belongs makes the save fail.
        Directory.CreateDirectory(Path.Combine(Platform.UserDataDirectory, UiSettings.FileName));
        var cut = Render<PdfExportDialog>();

        cut.Find(".ne-pdf-export").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-pdf-saved")));
        Assert.Single(_exporter.Calls);
        Assert.False(cut.Find(".ne-pdf-export").HasAttribute("disabled"));
        Assert.False(cut.Find(".ne-pdf-close").HasAttribute("disabled"));
    }

    [Fact]
    public async Task PdfExportDialog_BleedZeroOrInvalid_ClearsTheStoredMarks()
    {
        using var tv = PdfVault();
        var cut = await RenderPrintDialogAsync(tv);
        cut.Find(".ne-pdf-bleed").Change("3");
        cut.Find(".ne-pdf-marks").Change(true);
        cut.Find(".ne-pdf-bleed").Change("0");
        Export(cut);
        Assert.False(Settings.PdfCropMarks);

        cut.Find(".ne-pdf-bleed").Change("3");
        Assert.False(cut.Find(".ne-pdf-marks").HasAttribute("checked"));
        Assert.False(cut.Find(".ne-pdf-marks").HasAttribute("disabled"));

        cut.Find(".ne-pdf-marks").Change(true);
        cut.Find(".ne-pdf-bleed").Change("x");
        cut.Find(".ne-pdf-bleed").Change("4");
        Assert.False(cut.Find(".ne-pdf-marks").HasAttribute("checked"));
        Assert.False(Export(cut).Print!.CropMarks);
        Assert.False(Settings.PdfCropMarks);
    }

    [Theory]
    [InlineData("de-DE", " 125 ", true)]
    [InlineData("en-US", " 125 ", true)]
    [InlineData("de-DE", "125,5", true)]
    [InlineData("en-US", "125,5", true)]
    [InlineData("de-DE", "125.5", true)]
    [InlineData("en-US", "125.5", true)]
    [InlineData("de-DE", "1.234,5", false)]
    [InlineData("en-US", "1.234,5", false)]
    [InlineData("de-DE", "1e2", false)]
    [InlineData("en-US", "1e2", false)]
    [InlineData("de-DE", "NaN", false)]
    [InlineData("en-US", "NaN", false)]
    [InlineData("de-DE", "-5", false)]
    [InlineData("en-US", "-5", false)]
    public async Task PdfExportDialog_Parsing_IsCultureIndependent(string culture, string width, bool accepted)
    {
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(culture);
        try
        {
            using var tv = PdfVault();
            var cut = await RenderPrintDialogAsync(tv);
            cut.Find(".ne-pdf-format").Change("custom");

            cut.Find(".ne-pdf-width").Change(width);

            Assert.Equal(!accepted, cut.Find(".ne-pdf-export").HasAttribute("disabled"));
            Assert.Equal(accepted ? 0 : 1, cut.FindAll(".ne-pdf-range").Count);
            if (accepted)
            {
                Assert.Equal(double.Parse(width.Trim().Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture), Export(cut).Print!.WidthMm);
            }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public async Task PdfExportDialog_InvalidField_IsDescribedByItsRangeHint()
    {
        using var tv = PdfVault();
        var cut = await RenderPrintDialogAsync(tv);
        cut.Find(".ne-pdf-format").Change("custom");
        Assert.Null(cut.Find(".ne-pdf-bleed").GetAttribute("aria-invalid"));
        Assert.Null(cut.Find(".ne-pdf-bleed").GetAttribute("aria-describedby"));

        cut.Find(".ne-pdf-bleed").Change("11");

        var hint = cut.Find(".ne-pdf-range");
        Assert.Equal("true", cut.Find(".ne-pdf-bleed").GetAttribute("aria-invalid"));
        Assert.Equal(hint.Id, cut.Find(".ne-pdf-bleed").GetAttribute("aria-describedby"));
        Assert.Null(cut.Find(".ne-pdf-width").GetAttribute("aria-invalid"));
    }

    [Theory]
    [InlineData(142, "142 Seiten")]
    [InlineData(1, "1 Seite")]
    public async Task PdfExportDialog_ShowsThePageCount(int pages, string expected)
    {
        using var tv = PdfVault();
        await PdfSetupAsync(tv);
        _exporter.PageCount = pages;
        var cut = Render<PdfExportDialog>();
        Assert.Empty(cut.FindAll(".ne-pdf-pages"));

        cut.Find(".ne-pdf-export").Click();

        cut.WaitForAssertion(() => Assert.Equal(expected, cut.Find(".ne-pdf-pages").TextContent.Trim()));
    }

    // ---- SettingsDialog ----

    [Fact]
    public async Task SettingsDialog_FontSizeClampedAndSaved()
    {
        using var tv = JournalVault();
        await OpenSessionAsync(tv);
        var closed = 0;
        var cut = Render<SettingsDialog>(p => p.Add(c => c.OnClose, EventCallback.Factory.Create(this, () => closed++)));

        cut.Find(".ne-settings-font").Change("99");
        cut.Find(".ne-settings-width").Change("10");
        cut.Find(".ne-settings-theme").Change(nameof(ThemeChoice.Dark));
        cut.Find(".ne-settings-save").Click();

        Assert.Equal(UiSettings.MaxFontSizePt, Settings.FontSizePt);
        Assert.Equal(UiSettings.MinLineWidthCh, Settings.LineWidthCh);
        Assert.Equal(ThemeChoice.Dark, Settings.Theme);
        var saved = UiSettings.Load(Platform.UserDataDirectory);
        Assert.Equal(20, saved.FontSizePt);
        Assert.Equal(50, saved.LineWidthCh);
        Assert.Equal(ThemeChoice.Dark, saved.Theme);
        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task SettingsDialog_TooSmallFontSize_ClampsToMinimum()
    {
        using var tv = JournalVault();
        await OpenSessionAsync(tv);
        var cut = Render<SettingsDialog>();

        cut.Find(".ne-settings-font").Change("2");
        cut.Find(".ne-settings-save").Click();

        Assert.Equal(UiSettings.MinFontSizePt, UiSettings.Load(Platform.UserDataDirectory).FontSizePt);
    }

    [Fact]
    public async Task SettingsDialog_ChangedFolders_AreSavedInTheVault_AndReloadIsRequested()
    {
        using var tv = JournalVault();
        await OpenSessionAsync(tv);
        var flushed = 0;
        State.FlushEditor = () =>
        {
            flushed++;
            return Task.CompletedTask;
        };
        var reloads = 0;
        var cut = Render<SettingsDialog>(p => p.Add(c => c.OnNoteFoldersChanged, EventCallback.Factory.Create(this, () => reloads++)));
        Assert.Equal("journals\npages", cut.Find(".ne-settings-folders").GetAttribute("value")!.Replace("\r", ""));

        cut.Find(".ne-settings-folders").Input("journals\r\n\r\npages\nextra\njournals");
        cut.Find(".ne-settings-save").Click();

        Assert.Equal(["journals", "pages", "extra"], Core.Vaults.VaultSettings.Load(tv.Root).NoteFolders);
        Assert.Equal(1, reloads);
        Assert.Equal(1, flushed);
    }

    [Fact]
    public async Task SettingsDialog_UnchangedFolders_DoNotReload()
    {
        using var tv = JournalVault();
        await OpenSessionAsync(tv);
        var reloads = 0;
        var cut = Render<SettingsDialog>(p => p.Add(c => c.OnNoteFoldersChanged, EventCallback.Factory.Create(this, () => reloads++)));

        cut.Find(".ne-settings-save").Click();

        Assert.Equal(0, reloads);
        Assert.False(File.Exists(Path.Combine(tv.Root, ".noteevolution", "settings.json")));
    }

    [Fact]
    public async Task SettingsDialog_FoldersWhileConflictOpen_AreRefused()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        await RaiseConflictAsync(null, session, JournalFile(tv), "Lokal geändert", External("Extern geändert"));
        Assert.True(session.HasAnyOpenConflict);
        var reloads = 0;
        var cut = Render<SettingsDialog>(p => p.Add(c => c.OnNoteFoldersChanged, EventCallback.Factory.Create(this, () => reloads++)));

        cut.Find(".ne-settings-folders").Input("pages");
        cut.Find(".ne-settings-save").Click();

        Assert.Equal(Text("SettingsConflict"), cut.Find(".ne-dialog-error").TextContent);
        Assert.Equal(0, reloads);
        Assert.False(File.Exists(Path.Combine(tv.Root, ".noteevolution", "settings.json")));
    }

    [Fact]
    public void Shell_HeaderButtons_OpenTheirDialogs()
    {
        using var tv = JournalVault();
        Settings.LastVault = tv.Root;
        var cut = Render<Shell>();
        // The vault opens in the background; the header buttons are enabled once the book is shown.
        cut.WaitForAssertion(() => Assert.False(cut.Find(".ne-pdf").HasAttribute("disabled")));

        OpenAndClose(cut, ".ne-settings", ".ne-settings-dialog", ".ne-settings-cancel");
        OpenAndClose(cut, ".ne-pdf", ".ne-pdf-dialog", ".ne-pdf-close");
        OpenAndClose(cut, ".ne-linkcheck", ".ne-linkcheck-dialog", ".ne-linkcheck-close");
        OpenAndClose(cut, ".ne-shortcuts", ".ne-shortcuts-dialog", ".ne-shortcuts-dialog .ne-modal-close");

        cut.Find(".ne-assistants-toggle").Click();
        OpenAndClose(cut, ".ne-assistant-handled", ".ne-handled", ".ne-handled-close");
        cut.Find(".ne-assistants-toggle").Click();
        OpenAndClose(cut, ".ne-assistant-draft", ".ne-draft", ".ne-draft-close");
        cut.Find(".ne-assistants-toggle").Click();
        OpenAndClose(cut, ".ne-assistant-normalize", ".ne-normalize", ".ne-normalize-close");
        cut.Find(".ne-assistants-toggle").Click();
        OpenAndClose(cut, ".ne-assistant-deleted", ".ne-deleted", ".ne-deleted-close");
        cut.Find(".ne-assistants-toggle").Click();
        // „Wiederholungen“ is no dialog: it shows the repetitions tab of the notes pane.
        cut.Find(".ne-assistant-repetitions").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-tab-repetitions.active")));
        cut.Find(".ne-assistants-toggle").Click();
        OpenAndClose(cut, ".ne-assistant-subpoints", ".ne-subpoints", ".ne-subpoints-close");
    }

    [Fact]
    public void ShortcutsDialog_ListsEveryShortcutWithItsKeys()
    {
        var cut = Render<ShortcutsDialog>();

        var entries = ShortcutsDialog.Groups.SelectMany(g => g.Entries).ToList();
        Assert.Equal(ShortcutsDialog.Groups.Select(g => Text(g.Group)), cut.FindAll(".ne-shortcuts-group").Select(e => e.TextContent));
        Assert.Equal(entries.Select(e => Text(e + "Keys")), cut.FindAll(".ne-shortcuts-keys").Select(e => e.TextContent));
        Assert.Equal(entries.Select(Text), cut.FindAll(".ne-shortcuts-what").Select(e => e.TextContent));
        Assert.All(entries, e => Assert.NotEqual(e + "Keys", Text(e + "Keys")));
        Assert.Contains("Strg+Enter", cut.FindAll(".ne-shortcuts-keys").Select(e => e.TextContent));
        Assert.Contains("Alt+Pfeil links / rechts", cut.FindAll(".ne-shortcuts-keys").Select(e => e.TextContent));
        // The split view and its shortcut are gone (the second view is a tab of the notes pane).
        Assert.DoesNotContain("Strg+Alt+S", cut.FindAll(".ne-shortcuts-keys").Select(e => e.TextContent));
    }

    private static void OpenAndClose(IRenderedComponent<Shell> cut, string button, string dialog, string close)
    {
        cut.Find(button).Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(dialog)));
        cut.Find(close).Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(dialog)));
    }

    [Fact]
    public void Shell_ChangedNoteFolders_ReopensTheVault()
    {
        using var tv = TestVault.Create(
            ("pages/Buch - Alpha.md", "title:: Alpha\ntype:: book\n\n- # Eins\n"),
            ("extra/Neu.md", "- Neue Notiz\n"));
        Settings.LastVault = tv.Root;
        var cut = Render<Shell>();
        WaitForVaultOpened(cut);
        var first = State.Session;
        Assert.Empty(first!.Notes.All());

        cut.Find(".ne-settings").Click();
        cut.WaitForElement(".ne-settings-folders").Input("pages\nextra");
        cut.Find(".ne-settings-save").Click();

        WaitForVaultOpened(cut, first);
        Assert.Equal(["Neue Notiz"], State.Session!.Notes.All().Select(n => n.Block.Content));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-settings-dialog")));
    }

    // ---- UndoToast ----

    [Fact]
    public async Task UndoToast_ClickUndo_CallsUndoManager()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var action = new RecordingUndo("Übernehmen");
        var flushedFirst = false;
        State.FlushEditor = () =>
        {
            flushedFirst = !action.Undone;
            return Task.CompletedTask;
        };
        var cut = Render<UndoToast>();
        Assert.Empty(cut.FindAll(".ne-toast"));

        await cut.InvokeAsync(() => session.Undo.Push(action));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-toast")));
        Assert.Contains("Übernehmen", cut.Find(".ne-toast-text").TextContent);
        cut.Find(".ne-toast-undo").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-toast")));
        Assert.True(action.Undone);
        Assert.True(flushedFirst);
        Assert.False(session.Undo.CanUndo);
    }

    [Fact]
    public async Task UndoToast_DisappearsAfterEightSeconds()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<UndoToast>();
        await cut.InvokeAsync(() => session.Undo.Push(new RecordingUndo("Löschen")));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-toast")));

        Time.Advance(TimeSpan.FromSeconds(7));
        Assert.Single(cut.FindAll(".ne-toast"));
        Time.Advance(TimeSpan.FromSeconds(1));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-toast")));
        Assert.True(session.Undo.CanUndo);
    }

    [Fact]
    public async Task UndoToast_AnotherActionRestartsTheTime()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<UndoToast>();
        await cut.InvokeAsync(() => session.Undo.Push(new RecordingUndo("Übernehmen")));
        Time.Advance(TimeSpan.FromSeconds(6));
        await cut.InvokeAsync(() => session.Undo.Push(new RecordingUndo("Löschen")));

        Time.Advance(TimeSpan.FromSeconds(6));

        cut.WaitForAssertion(() => Assert.Contains("Löschen", cut.Find(".ne-toast-text").TextContent));
        Time.Advance(TimeSpan.FromSeconds(2));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-toast")));
    }

    [Fact]
    public async Task UndoToast_OpenConflict_RefusesAndShowsWhy()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var action = new RecordingUndo("Übernehmen");
        var cut = Render<UndoToast>();
        await cut.InvokeAsync(() => session.Undo.Push(action));
        await RaiseConflictAsync(null, session, JournalFile(tv), "Lokal geändert", External("Extern geändert"));
        Assert.True(session.HasAnyOpenConflict);

        cut.Find(".ne-toast-undo").Click();

        cut.WaitForAssertion(() => Assert.Equal(Text("UndoConflict"), cut.Find(".ne-toast-text").TextContent));
        Assert.False(action.Undone);
        Assert.True(session.Undo.CanUndo);
    }

    [Fact]
    public async Task UndoToast_HeaderUndoOfItsAction_HidesTheToast_ButtonNeverUndoesTheOlderAction()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var older = new RecordingUndo("Löschen");
        var newer = new RecordingUndo("Übernehmen");
        var cut = Render<UndoToast>();
        await cut.InvokeAsync(() => session.Undo.Push(older));
        await cut.InvokeAsync(() => session.Undo.Push(newer));
        cut.WaitForAssertion(() => Assert.Contains("Übernehmen", cut.Find(".ne-toast-text").TextContent));

        // The header's undo reverses the toast's action.
        await cut.InvokeAsync(() => session.TryUndo(out _));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-toast")));
        Assert.True(newer.Undone);
        Assert.False(older.Undone);
        Assert.True(session.Undo.CanUndo);
    }

    [Fact]
    public async Task UndoToast_ActionNoLongerOnTop_ClickHidesWithoutUndoing()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var older = new RecordingUndo("Löschen");
        var newer = new RecordingUndo("Übernehmen");
        var cut = Render<UndoToast>();
        await cut.InvokeAsync(() => session.Undo.Push(older));
        await cut.InvokeAsync(() => session.Undo.Push(newer));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-toast")));
        // While the click waits for the editor's flush, the toast's action is undone elsewhere.
        State.FlushEditor = () =>
        {
            session.Undo.Undo();
            return Task.CompletedTask;
        };

        cut.Find(".ne-toast-undo").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-toast")));
        Assert.True(newer.Undone);
        Assert.False(older.Undone);
        Assert.True(session.Undo.CanUndo);
    }

    [Fact]
    public async Task UndoToast_FailingUndo_ShowsTheFailure()
    {
        using var tv = JournalVault();
        var session = await OpenSessionAsync(tv);
        var cut = Render<UndoToast>();
        await cut.InvokeAsync(() => session.Undo.Push(new RecordingUndo("Löschen") { Failure = new IOException("gesperrt") }));

        cut.Find(".ne-toast-undo").Click();

        cut.WaitForAssertion(() => Assert.Equal(Text("UndoFailed"), cut.Find(".ne-toast-text").TextContent));
    }

    // ---- Localization ----

    [Fact]
    public async Task Dialogs_NoGermanLiterals()
    {
        // Every UI text comes out as its resource key; data (note and book text, names, page sizes) is excluded.
        Services.AddSingleton<IStringLocalizer<Strings>>(new KeyLocalizer());
        using var tv = LinkVault();
        var session = await OpenSessionAsync(tv);
        var resources = new ResourceManager(typeof(Strings));
        Platform.SaveFileToPick = Path.Combine(_out.Path, "Alpha.pdf");
        _exporter.Warnings = ["Hinweis"];

        var link = Render<LinkCheckDialog>();
        AssertKeys(link, resources);
        var settings = Render<SettingsDialog>();
        AssertKeys(settings, resources);
        var pdf = Render<PdfExportDialog>();
        pdf.Find(".ne-pdf-export").Click();
        pdf.WaitForAssertion(() => Assert.Single(pdf.FindAll(".ne-pdf-saved")));
        AssertKeys(pdf, resources);
        var handled = Render<HandledWizard>();
        AssertKeys(handled, resources);
        var toast = Render<UndoToast>();
        await toast.InvokeAsync(() => session.Undo.Push(new RecordingUndo("Aktion")));
        AssertKeys(toast, resources);

        // The conflict dialog and the draft wizard need their own vaults.
        var conflictDialog = Render<ConflictDialog>();
        var page = session.Vault.FindPageByPath(Path.Combine(tv.Root, IdoenPath))!;
        page.Roots[1].SetContent("Lokal");
        File.WriteAllText(page.FilePath, "- Waise\n  id:: " + OrphanNote + "\n- Extern\n", Utf8);
        await conflictDialog.InvokeAsync(() => session.HandleExternalChange(page.FilePath));
        conflictDialog.WaitForAssertion(() => Assert.Single(conflictDialog.FindAll(".ne-conflict")));
        AssertKeys(conflictDialog, resources);
    }

    [Fact]
    public async Task DraftWizard_NoGermanLiterals()
    {
        Services.AddSingleton<IStringLocalizer<Strings>>(new KeyLocalizer());
        using var tv = DraftVault();
        await OpenSessionAsync(tv);
        var resources = new ResourceManager(typeof(Strings));

        var cut = Render<DraftWizard>();
        AssertKeys(cut, resources);
        cut.Find(".ne-draft-page").Click();
        AssertKeys(cut, resources);
        cut.Find(".ne-draft-convert").Click();
        AssertKeys(cut, resources);
    }

    private static void AssertKeys<T>(IRenderedComponent<T> cut, ResourceManager resources)
        where T : IComponent
    {
        foreach (var text in UiTexts(cut.Find(".ne-modal, .ne-toast")))
        {
            Assert.True(
                !text.Any(char.IsLetter) || resources.GetString(text, System.Globalization.CultureInfo.InvariantCulture) is not null,
                $"'{text}' is neither a resource key nor free of letters");
        }
    }

    private static readonly string[] DataSelectors =
    [
        ".ne-conflict-version pre", ".ne-linkcheck-note", ".ne-linkcheck-block", ".ne-linkcheck-book", ".ne-handled-text",
        ".ne-handled-page", ".ne-draft-text", ".ne-draft-page", ".ne-draft-level", ".ne-pdf-size label", ".ne-pdf-warnings li",
        ".ne-handled-skipped li", ".ne-handled-book-select option", "textarea",
    ];

    private static IEnumerable<string> UiTexts(IElement root)
    {
        foreach (var element in root.QuerySelectorAll("*").Prepend(root))
        {
            if (DataSelectors.Any(selector => element.Matches(selector) || element.Closest(selector) is not null))
            {
                continue;
            }

            foreach (var name in new[] { "title", "aria-label", "placeholder" })
            {
                if (element.GetAttribute(name) is { Length: > 0 } value)
                {
                    yield return value;
                }
            }

            foreach (var text in element.ChildNodes.OfType<IText>().Select(t => t.Data.Trim()).Where(t => t.Length > 0))
            {
                yield return text;
            }
        }
    }

    private sealed class KeyLocalizer : IStringLocalizer<Strings>
    {
        public LocalizedString this[string name] => new(name, name);

        public LocalizedString this[string name, params object[] arguments] => new(name, name);

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
    }

    private sealed class RecordingUndo(string description) : IUndoAction
    {
        public bool Undone { get; private set; }

        public Exception? Failure { get; init; }

        public string Description => description;

        public void Undo()
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Undone = true;
        }
    }

    private sealed class FakePdfExporter : IPdfExporter
    {
        public List<(string VaultRoot, Guid? Scope, PdfOptions Options, Func<Guid, bool>? KnownElsewhere)> Calls { get; } = [];

        public IReadOnlyList<string> Warnings { get; set; } = [];

        public int PageCount { get; set; }

        public Exception? Failure { get; set; }

        public PdfExportReport Export(
            Book book, string vaultRoot, Guid? scopeKey, PdfOptions options, Stream output, Func<Guid, bool>? knownElsewhere = null)
        {
            output.Write("%PDF-fake"u8);
            if (Failure is not null)
            {
                throw Failure;
            }

            Calls.Add((vaultRoot, scopeKey, options, knownElsewhere));
            return new PdfExportReport(Warnings, PageCount);
        }
    }
}
