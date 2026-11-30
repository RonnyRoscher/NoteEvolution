using System.Text.Json.Nodes;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NoteEvolution.Core.Books;
using NoteEvolution.TestSupport;
using NoteEvolution.UI.Components;
using NoteEvolution.UI.Editor;
using NoteEvolution.UI.Resources;
using NoteEvolution.UI.State;

namespace NoteEvolution.UI.Tests;

/// <summary>
/// The tab „Buch Zweitansicht“ (spec 2): the second book view's editor in the notes pane, the active view and the outline
/// following it, its place kept while hidden, its text saved before it goes; the split view is gone (spec 2, 3).
/// </summary>
public class SecondViewTabTests : UiTestContext
{
    private readonly TestVault _vault = TestVault.Create(
        ("pages/Buch - Alpha.md",
            "title:: Alpha\ntype:: book\n\n" +
            "- # Eins\n" +
            "\t- Erster Text\n" +
            "- # Zwei\n" +
            "\t- Dritter Text\n"),
        ("pages/Ideen.md", "- Seitennotiz ohne Datum\n  id:: " + PageNoteId + "\n"));

    private const string PageNoteId = "33333333-cccc-4ccc-8ccc-111111111111";

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _vault.Dispose();
        }
    }

    private Book Book => State.CurrentBook!;

    private string BookPath => Path.Combine(_vault.Root, "pages", "Buch - Alpha.md");

    private string BookFile => File.ReadAllText(BookPath);

    private Guid KeyOf(string content) => Book.Page.AllBlocks().Single(b => b.Content == content).Key;

    private CursorInfo CursorIn(string content) => new(ElementKind.TextBlock, KeyOf(content), KeyOf(content), 0);

    private string Text(string key) => Services.GetRequiredService<IStringLocalizer<Strings>>()[key].Value;

    /// <summary>Renders the shell with the vault open and every editor pane on its own fake editor (<c>Editors</c>).</summary>
    private IRenderedComponent<Shell> RenderShell()
    {
        UseEditorPerPane();
        Settings.LastVault = _vault.Root;
        var cut = Render<Shell>();
        cut.WaitForAssertion(() => Assert.NotEmpty(Editors[0].Documents), TimeSpan.FromSeconds(10));
        return cut;
    }

    /// <summary>Clicks the tab „Buch Zweitansicht“ and waits for its editor (<paramref name="editor"/>) to show the book.</summary>
    private static void OpenSecondView(IRenderedComponent<Shell> cut, Func<FakeEditorInterop> editor)
    {
        cut.Find(".ne-tab-second-view").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(editor().Documents));
    }

    private static string WithText(FakeEditorInterop editor, string old, string text)
    {
        var doc = JsonNode.Parse(editor.Json)!;
        var block = doc["content"]!.AsArray().First(n =>
            (string?)n!["type"] == "textBlock" && (string?)n["content"]![0]!["content"]![0]!["text"] == old)!;
        block["content"]![0]!["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text });
        return doc.ToJsonString();
    }

    [Fact]
    public void Tabs_InTheNewOrder()
    {
        var cut = RenderShell();

        var tabs = cut.FindAll(".ne-notes-tabs > button");
        Assert.Equal(
            ["ne-tab-journal", "ne-tab-relevant", "ne-tab-repetitions", "ne-tab-search", "ne-tab-coverage", "ne-tab-second-view"],
            tabs.Select(t => t.ClassList.Single(c => c.StartsWith("ne-tab-", StringComparison.Ordinal))));
        Assert.Equal("Buch Zweitansicht", tabs[^1].TextContent);
        Assert.Equal(Text("NotesTabSecondView"), tabs[^1].TextContent);
    }

    [Fact]
    public async Task SecondViewTab_ShowsAnEditorOfTheSecondView_AtTheMainViewsPlace()
    {
        var cut = RenderShell();
        Assert.Single(cut.FindComponents<EditorPane>());
        Assert.False(State.SecondViewShown);

        // The main view's top visible element is "Dritter Text".
        await cut.InvokeAsync(() => Editors[0].Callbacks!.OnTopBlockChanged(KeyOf("Dritter Text")));

        OpenSecondView(cut, () => Editors[1]);

        Assert.True(State.SecondViewShown);
        Assert.Equal([State.Views[0], State.SecondView], State.Views);
        Assert.Same(State.Views[0], State.ActiveView);
        Assert.Single(cut.FindAll(".ne-tab-second-view.active"));
        Assert.Single(cut.FindAll(".ne-notes .ne-second-view .ne-editor-pane"));
        Assert.Equal(2, cut.FindComponents<EditorPane>().Count);
        cut.WaitForAssertion(() => Assert.Contains(KeyOf("Dritter Text"), Editors[1].Reveals));
        Assert.False(Editors[1].RevealFocus[Editors[1].Reveals.IndexOf(KeyOf("Dritter Text"))]);

        // The tab has no notes: no count, no note filters.
        Assert.Empty(cut.FindAll(".ne-notes-filters"));

        // The main view, the active one, is marked; the second view is not.
        Assert.Single(cut.FindAll(".ne-editor-pane.active"));
        Assert.Empty(cut.FindAll(".ne-second-view .ne-editor-pane.active"));

        // The second view, not active, shows no section bar and keeps no gap for one below its marking.
        Assert.Single(cut.FindAll(".ne-second-view .ne-editor-pane.inactive"));
        Assert.Single(cut.FindAll(".ne-editor-pane.inactive"));
        Assert.Contains("margin-bottom: 0", CssRule(".ne-editor-pane.inactive .ne-current-last"));
    }

    [Fact]
    public async Task FocusInTheSecondView_MakesItActive_OutlineFollows()
    {
        var cut = RenderShell();
        OpenSecondView(cut, () => Editors[1]);

        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnEditorFocused());
        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnCursorChanged(CursorIn("Dritter Text")));

        Assert.Same(State.SecondView, State.ActiveView);
        Assert.Equal(KeyOf("# Zwei"), State.CurrentSectionKey);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-second-view .ne-editor-pane.active")));
        Assert.Single(cut.FindAll(".ne-editor-pane.active"));

        // Now the main view is the inactive one: it keeps no gap for the section bar below its marking.
        Assert.Single(cut.FindAll(".ne-editor-pane.inactive"));
        Assert.Empty(cut.FindAll(".ne-second-view .ne-editor-pane.inactive"));

        // One outline, on the left, showing the active view's section; the section bar is the second view's alone.
        Assert.Single(cut.FindComponents<OutlinePane>());
        cut.WaitForAssertion(() => Assert.Equal("Zwei", cut.Find(".ne-outline-row.selected .ne-outline-title").TextContent.Trim()));
        Assert.Single(cut.FindAll(".ne-section-bar"));
        Assert.Single(cut.FindAll(".ne-second-view .ne-section-bar"));
    }

    [Fact]
    public async Task SwitchingTabsAndBack_KeepsTheSecondViewsPlace()
    {
        var cut = RenderShell();
        OpenSecondView(cut, () => Editors[1]);
        var second = State.SecondView;
        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnEditorFocused());
        var cursor = CursorIn("Dritter Text") with { Offset = 4 };
        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnCursorChanged(cursor));
        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnTopBlockChanged(KeyOf("# Zwei")));

        cut.Find(".ne-tab-search").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<EditorPane>()));
        Assert.False(State.SecondViewShown);
        Assert.Single(State.Views);
        Assert.Same(State.Views[0], State.ActiveView);
        Assert.Empty(cut.FindAll(".ne-editor-pane.active"));

        // The hidden view keeps its place.
        Assert.Same(second, State.SecondView);
        Assert.Equal(KeyOf("Dritter Text"), second.Cursor!.Key);
        Assert.Equal(KeyOf("# Zwei"), second.TopKey);

        OpenSecondView(cut, () => Editors[2]);

        // Its cursor at the same element and offset (without scrolling to it, without the focus), "Zwei" on top again.
        Assert.Same(second, State.Views[1]);
        cut.WaitForAssertion(() => Assert.Equal(new List<(Guid?, int, Guid?)> { (KeyOf("Dritter Text"), 4, KeyOf("# Zwei")) }, Editors[2].Restores));
        Assert.Empty(Editors[2].Reveals);
        Assert.Same(State.Views[0], State.ActiveView);
    }

    [Fact]
    public async Task ClosingTheTab_SavesItsText_MainViewBecomesActive()
    {
        var cut = RenderShell();
        OpenSecondView(cut, () => Editors[1]);
        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnEditorFocused());
        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnCursorChanged(CursorIn("Dritter Text")));
        Assert.Same(State.SecondView, State.ActiveView);

        // The file cannot be written: leaving the tab would lose the typed text, so the tab stays.
        using (new FileStream(BookPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await cut.InvokeAsync(() => Editors[1].Callbacks!.OnDocumentChanged(WithText(Editors[1], "Dritter Text", "Nicht gespeichert")));

            cut.Find(".ne-tab-journal").Click();

            Assert.True(State.SecondViewShown);
            Assert.Single(cut.FindAll(".ne-tab-second-view.active"));
            Assert.Equal(2, cut.FindComponents<EditorPane>().Count);
        }

        // Typed in the second view once the file is writable again; the debounce has not run.
        var shown = Editors[1].Json.Contains("Nicht gespeichert", StringComparison.Ordinal) ? "Nicht gespeichert" : "Dritter Text";
        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnDocumentChanged(WithText(Editors[1], shown, "In der Zweitansicht getippt")));
        Assert.DoesNotContain("In der Zweitansicht getippt", BookFile);

        cut.Find(".ne-tab-journal").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-tab-journal.active")));
        Assert.Contains("In der Zweitansicht getippt", BookFile);
        Assert.False(State.SecondViewShown);
        Assert.Same(State.Views[0], State.ActiveView);
        Assert.Single(cut.FindComponents<EditorPane>());
        Assert.Single(cut.FindAll(".ne-section-bar"));
    }

    [Fact]
    public async Task OldSplitSettings_AreIgnored_NoSplit()
    {
        File.WriteAllText(Path.Combine(Platform.UserDataDirectory, UiSettings.FileName),
            """{ "SplitView": true, "SplitRatio": 0.3, "NotesWidth": 420 }""");

        var loaded = UiSettings.Load(Platform.UserDataDirectory);

        Assert.Equal(420, loaded.NotesWidth);
        loaded.Save(Platform.UserDataDirectory);
        var saved = await File.ReadAllTextAsync(Path.Combine(Platform.UserDataDirectory, UiSettings.FileName));
        Assert.DoesNotContain("Split", saved);

        var cut = RenderShell();
        Assert.Single(cut.FindComponents<EditorPane>());
        Assert.Single(cut.FindComponents<OutlinePane>());
        Assert.False(State.SecondViewShown);
        Assert.Single(State.Views);
    }

    /// <summary>The body of the first rule in app.css whose selector list is exactly <paramref name="selector"/>.</summary>
    private static string CssRule(string selector)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NoteEvolution.slnx")))
        {
            dir = dir.Parent;
        }

        var css = File.ReadAllText(Path.Combine(dir!.FullName, "src", "NoteEvolution.UI", "wwwroot", "css", "app.css")).Replace("\r\n", "\n");
        var start = css.IndexOf("\n" + selector + " {", StringComparison.Ordinal);
        Assert.True(start >= 0, $"No rule for {selector}");
        var open = css.IndexOf('{', start);
        return css[(open + 1)..css.IndexOf('}', open)];
    }

    [Fact]
    public void NarrowNotesPane_TabsWrap_SecondViewTextFitsThePane()
    {
        // The tabs go onto a second line instead of widening the pane (6 tabs do not fit 380 px).
        Assert.Contains("flex-wrap: wrap", CssRule(".ne-notes-tabs"));
        Assert.Contains("white-space: nowrap", CssRule(".ne-tab"));

        // The second view's text column is the pane's width at most; the line width setting only caps it.
        Assert.Contains("max-width: min(calc(var(--line-width, 70ch) + 64px), 100%)", CssRule(".ne-second-view .ne-doc"));
        Assert.Contains("min-width: 0", CssRule(".ne-second-view .ne-doc"));
        Assert.Contains("overflow-x: hidden", CssRule(".ne-second-view"));
    }

    [Fact]
    public void HeaderBar_HasNoSplitButton()
    {
        var header = Render<HeaderBar>();

        Assert.Empty(header.FindAll(".ne-split-toggle"));
        Assert.DoesNotContain(header.FindAll("button"), b => b.TextContent.Contains('⇅'));
        Assert.Null(typeof(HeaderBar).GetMethod("ToggleSplit"));
    }

    [Fact]
    public async Task CollapsingTheNotesPane_HidesTheSecondView_MainViewActive()
    {
        var cut = RenderShell();
        OpenSecondView(cut, () => Editors[1]);
        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnEditorFocused());
        Assert.Same(State.SecondView, State.ActiveView);
        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnDocumentChanged(WithText(Editors[1], "Dritter Text", "Vor dem Einklappen")));

        cut.Find(".ne-notes .ne-collapse").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ne-notes-pane")));
        Assert.True(Settings.NotesCollapsed);
        Assert.Contains("Vor dem Einklappen", BookFile);
        Assert.False(State.SecondViewShown);
        Assert.Same(State.Views[0], State.ActiveView);
        Assert.Single(cut.FindComponents<EditorPane>());
        Assert.Empty(cut.FindAll(".ne-editor-pane.active"));
    }

    [Fact]
    public async Task CoverageClick_WhileTheSecondViewIsActive_SelectsInTheMainView_RelevantShowsThatSection()
    {
        var cut = RenderShell();
        OpenSecondView(cut, () => Editors[1]);
        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnEditorFocused());
        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnCursorChanged(CursorIn("Erster Text")));
        Assert.Same(State.SecondView, State.ActiveView);
        var zwei = Book.Root.Children.Single(n => n.Title == "Zwei");
        await cut.InvokeAsync(() =>
        {
            State.Session!.Coverage = new Coverage(
                new Dictionary<Guid, SectionCoverage> { [zwei.Key] = new(zwei.Key, 1, 1, 0, 1, 1, 0, true) },
                0, [], [], Checked: 0, Unused: 0, Settled: 0, Book.LinkName);
            Settings.ShowCoverage = true;
            State.Notify();
        });
        var reveals = Editors[0].Reveals.Count;

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-outline-coverage")));
        cut.Find(".ne-outline-coverage").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-tab-relevant.active")));
        Assert.False(State.SecondViewShown);
        Assert.Same(State.Views[0], State.ActiveView);
        Assert.Equal(zwei.Key, State.CurrentSectionKey);
        Assert.Equal(zwei.Key, State.Views[0].CurrentSectionKey);
        cut.WaitForAssertion(() => Assert.Contains(zwei.Key, Editors[0].Reveals.Skip(reveals)));
        Assert.Equal("Zwei", cut.Find(".ne-outline-row.selected .ne-outline-title").TextContent.Trim());
    }

    [Fact]
    public async Task SourceChipInTheSecondView_ForANoteOutsideTheJournal_ShowsItsCardAboveTheJournal()
    {
        var cut = RenderShell();
        OpenSecondView(cut, () => Editors[1]);
        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnEditorFocused());

        await cut.InvokeAsync(() => Editors[1].Callbacks!.OnChipClicked(Guid.Parse(PageNoteId)));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-tab-journal.active")));
        Assert.False(State.SecondViewShown);
        Assert.Same(State.Views[0], State.ActiveView);
        cut.WaitForAssertion(() => Assert.Contains("Seitennotiz ohne Datum", cut.Find(".ne-note-focused").TextContent));
    }

    [Fact]
    public async Task Request_SecondViewTab_ExpandsACollapsedPane_OnThatTab()
    {
        var cut = RenderShell();
        cut.Find(".ne-notes .ne-collapse").Click();
        Assert.True(Settings.NotesCollapsed);

        await cut.InvokeAsync(() => State.RequestNotesTab(NotesTab.SecondView));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ne-tab-second-view.active")));
        Assert.True(State.SecondViewShown);
    }
}
