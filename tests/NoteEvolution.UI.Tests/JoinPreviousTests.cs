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
/// Backspace at the start of a text block's own text (Zweitansicht spec 5): the editor sends
/// <see cref="SectionCommand.JoinPrevious"/>, which joins the block with the text block right before it as
/// „Zusammenfügen“ does for those two (sources united, the notes' usages moved, one undo step), with the cursor at the seam.
/// </summary>
public class JoinPreviousTests : UiTestContext
{
    private const string BookPath = "pages/Buch - Alpha.md";

    private const string NotesPath = "pages/Notizen.md";

    private const string ErsterId = "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeee1";

    private const string ZweiterId = "ffffffff-ffff-4fff-8fff-fffffffffff1";

    private const string NoteA = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaa1";

    private const string NoteB = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbb1";

    private const string BookText =
        "title:: Alpha\ntype:: book\n\n" +
        "- # Eins\n" +
        "\t- Erster **fett** Text\n" +
        $"\t  id:: {ErsterId}\n" +
        $"\t  source:: (({NoteA}))\n" +
        "\t\t- Ein Detail\n" +
        "\t- Zweiter Text\n" +
        $"\t  id:: {ZweiterId}\n" +
        $"\t  source:: (({NoteB}))\n" +
        "- # Zwei\n" +
        "\t- Dritter Text\n";

    private const string NotesText =
        "- Notiz A\n" +
        $"  id:: {NoteA}\n" +
        $"  used-in:: [[Buch - Alpha]] (({ErsterId}))\n" +
        "- Notiz B\n" +
        $"  id:: {NoteB}\n" +
        $"  used-in:: [[Buch - Alpha]] (({ZweiterId}))\n";

    private const string JoinedNotes =
        "- Notiz A\n" +
        $"  id:: {NoteA}\n" +
        $"  used-in:: [[Buch - Alpha]] (({ErsterId}))\n" +
        "- Notiz B\n" +
        $"  id:: {NoteB}\n" +
        $"  used-in:: [[Buch - Alpha]] (({ErsterId}))\n";

    private readonly TestVault _vault = TestVault.Create((BookPath, BookText), (NotesPath, NotesText));

    private readonly List<TestVault> _otherVaults = [];

    protected override void Dispose(bool disposing)
    {
        // The session is closed first, then the vault folders are deleted.
        base.Dispose(disposing);
        if (disposing)
        {
            _vault.Dispose();
            _otherVaults.ForEach(v => v.Dispose());
        }
    }

    /// <summary>The book after joining "Zweiter Text" with "Erster **fett** Text".</summary>
    private string JoinedBook =>
        "title:: Alpha\ntype:: book\n\n" +
        "- # Eins\n" +
        "\t- Erster **fett** Text\n" +
        $"\t  id:: {ErsterId}\n" +
        $"\t  source:: (({NoteA})), (({NoteB}))\n" +
        $"\t  updated:: {Stamp}\n" +
        "\n" +
        "\t  Zweiter Text\n" +
        "\t\t- Ein Detail\n" +
        "- # Zwei\n" +
        "\t- Dritter Text\n";

    private Book Book => State.CurrentBook!;

    private Guid KeyOf(string content) => Book.Page.AllBlocks().Single(b => b.Content == content).Key;

    /// <summary>Opens the vault (or <paramref name="vault"/>) and renders the editor.</summary>
    private async Task<IRenderedComponent<EditorPane>> RenderAsync(TestVault? vault = null)
    {
        await OpenSessionAsync(vault ?? _vault);
        var cut = Render<EditorPane>();
        cut.WaitForAssertion(() => Assert.NotEmpty(Editor.Documents));
        return cut;
    }

    /// <summary>A vault with only the book <paramref name="bookText"/>, disposed with the test.</summary>
    private TestVault Other(string bookText)
    {
        var vault = TestVault.Create((BookPath, bookText));
        _otherVaults.Add(vault);
        return vault;
    }

    /// <summary>Puts the cursor at the start of the text block <paramref name="content"/> and presses Backspace there.</summary>
    private async Task BackspaceAtAsync(IRenderedComponent<EditorPane> cut, string content)
    {
        var key = KeyOf(content);
        await cut.InvokeAsync(() => Editor.Callbacks!.OnCursorChanged(new CursorInfo(ElementKind.TextBlock, key, key, 0)));
        await cut.InvokeAsync(() => Editor.Callbacks!.OnSectionCommand(SectionCommand.JoinPrevious));
    }

    [Fact]
    public async Task JoinPrevious_MergesTheTwoBlocks_SourcesUnited_UsagesMoved()
    {
        var cut = await RenderAsync();
        var erster = KeyOf("Erster **fett** Text");

        await BackspaceAtAsync(cut, "Zweiter Text");

        AssertSameBesidesNewIds(JoinedBook, _vault.Read(BookPath));
        Assert.Equal(JoinedNotes, _vault.Read(NotesPath));
        Assert.Equal(erster, State.Cursor!.Key);
        Assert.Equal("Zusammenfügen", State.Session!.Undo.NextDescription);
        Assert.Empty(cut.FindAll(".ne-editor-error"));
    }

    [Fact]
    public async Task JoinPrevious_Undo_RestoresBothBlocks()
    {
        var cut = await RenderAsync();
        var header = Render<HeaderBar>();
        await BackspaceAtAsync(cut, "Zweiter Text");
        AssertSameBesidesNewIds(JoinedBook, _vault.Read(BookPath));
        header.WaitForAssertion(() => Assert.Equal("Zusammenfügen", header.Find(".ne-undo").GetAttribute("title")));

        await header.InvokeAsync(() => header.Find(".ne-undo").Click());

        AssertSameBesidesNewIds(BookText, _vault.Read(BookPath));
        Assert.Equal(NotesText, _vault.Read(NotesPath));
        header.WaitForAssertion(() => Assert.Empty(header.FindAll(".ne-undo-error")));
        Assert.False(State.Session!.Undo.CanUndo);
    }

    [Fact]
    public async Task JoinPrevious_CursorStandsAtTheSeam()
    {
        var cut = await RenderAsync();
        var erster = KeyOf("Erster **fett** Text");

        await BackspaceAtAsync(cut, "Zweiter Text");

        // The editor shows "Erster fett Text" (16), then the blank line (two line breaks): "Zweiter Text" starts at 18.
        cut.WaitForAssertion(() => Assert.Equal(erster, Assert.Single(Editor.Reveals)));
        Assert.Equal([18], Editor.RevealOffsets);
    }

    [Fact]
    public async Task JoinPrevious_FirstBlockAfterHeading_ChangesNothing()
    {
        var cut = await RenderAsync();

        // "Erster" follows "# Eins", "Dritter" follows "# Zwei" (after the text blocks of "# Eins").
        foreach (var content in new[] { "Erster **fett** Text", "Dritter Text" })
        {
            await BackspaceAtAsync(cut, content);
            Assert.False(ManuscriptCommands.CanRun(State, SectionCommand.JoinPrevious));
        }

        Assert.Equal(BookText, _vault.Read(BookPath));
        Assert.Equal(NotesText, _vault.Read(NotesPath));
        Assert.False(State.Session!.Undo.CanUndo);
        Assert.Empty(Editor.Reveals);
        Assert.Empty(cut.FindAll(".ne-editor-error"));

        // The second text block of "# Eins" would join.
        var zweiter = KeyOf("Zweiter Text");
        await cut.InvokeAsync(() => Editor.Callbacks!.OnCursorChanged(new CursorInfo(ElementKind.TextBlock, zweiter, zweiter, 0)));
        Assert.True(ManuscriptCommands.CanRun(State, SectionCommand.JoinPrevious));
    }

    [Theory]
    [InlineData("\t- Erster Text\n\t  status:: relevant\n\t- Zweiter Text\n", "Zweiter Text")]
    [InlineData("\t- Erster Text\n\t- Zweiter Text\n\t  status:: bemerkung\n", "Zweiter Text")]
    [InlineData("\t- ![Bild](../assets/bild.png)\n\t- Zweiter Text\n", "Zweiter Text")]
    [InlineData("\t- Erster Text\n\t- ![Bild](../assets/bild.png)\n", "![Bild](../assets/bild.png)")]
    public async Task JoinPrevious_ImageOrExcludedBlock_ChangesNothing(string blocks, string at)
    {
        var book = "title:: Alpha\ntype:: book\n\n- # Eins\n" + blocks;
        var vault = Other(book);
        var cut = await RenderAsync(vault);

        await BackspaceAtAsync(cut, at);

        Assert.False(ManuscriptCommands.CanRun(State, SectionCommand.JoinPrevious));
        Assert.Equal(book, vault.Read(BookPath));
        Assert.False(State.Session!.Undo.CanUndo);
    }

    [Fact]
    public async Task JoinPrevious_TextBesideAnImage_Joins()
    {
        // Only a block that is nothing but images is an image block.
        var vault = Other("title:: Alpha\ntype:: book\n\n- # Eins\n\t- Erster Text\n\t- Ein Bild ![Bild](../assets/bild.png)\n");
        var cut = await RenderAsync(vault);

        await BackspaceAtAsync(cut, "Ein Bild ![Bild](../assets/bild.png)");

        Assert.Contains("\t- Erster Text\n", vault.Read(BookPath));
        Assert.Contains("\n\n\t  Ein Bild ![Bild](../assets/bild.png)\n", vault.Read(BookPath));
        Assert.True(State.Session!.Undo.CanUndo);
    }

    [Fact]
    public async Task JoinPrevious_ReadOnlyBook_ChangesNothing()
    {
        // An unclosed code fence makes the book read-only.
        var book = BookText + "- ```\n  offen\n";
        var vault = TestVault.Create((BookPath, book), (NotesPath, NotesText));
        _otherVaults.Add(vault);
        var cut = await RenderAsync(vault);
        Assert.True(Book.Page.IsReadOnly);

        await BackspaceAtAsync(cut, "Zweiter Text");

        Assert.False(ManuscriptCommands.CanRun(State, SectionCommand.JoinPrevious));
        Assert.Equal(book, vault.Read(BookPath));
        Assert.Equal(NotesText, vault.Read(NotesPath));
        Assert.False(State.Session!.Undo.CanUndo);
        Assert.Empty(Editor.Reveals);
    }

    [Fact]
    public async Task JoinPrevious_OpenConflict_ChangesNothing()
    {
        var cut = await RenderAsync();
        var session = State.Session!;

        // A local change of the notes page collides with an external change of the same line.
        var notesPath = Path.Combine(_vault.Root, NotesPath);
        var external = NotesText.Replace("- Notiz B\n", "- Notiz B extern\n");
        await cut.InvokeAsync(() =>
        {
            session.Vault.FindPageByPath(notesPath)!.AllBlocks().Single(b => b.Content == "Notiz B").SetContent("Notiz B lokal");
            File.WriteAllText(notesPath, external);
            session.HandleExternalChange(notesPath);
        });
        Assert.True(session.HasOpenConflict(notesPath));

        await BackspaceAtAsync(cut, "Zweiter Text");

        cut.WaitForAssertion(() => Assert.Equal(Text("EditorConflict"), cut.Find(".ne-editor-error").TextContent));
        Assert.Equal(BookText, _vault.Read(BookPath));
        Assert.Equal(external, _vault.Read(NotesPath));
        Assert.False(session.Undo.CanUndo);
    }

    private string Text(string key) =>
        Services.GetRequiredService<IStringLocalizer<Strings>>()[key].Value;
}
