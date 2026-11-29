using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NoteEvolution.Core.Books;
using NoteEvolution.Core.Vaults;
using NoteEvolution.TestSupport;
using NoteEvolution.UI.Editor;
using NoteEvolution.UI.State;

namespace NoteEvolution.UI.Tests;

/// <summary>The book views behind <see cref="AppState"/>: the main view, and the second one while its tab is shown, the position members forwarding to the active one.</summary>
public class BookViewTests : IDisposable
{
    private const string BookText =
        "title:: Alpha\ntype:: book\n\n" +
        "- # Eins\n" +
        "\t- Text eins\n" +
        "- # Zwei\n" +
        "\t- Text zwei\n";

    private readonly TestVault _vault = TestVault.Create(
        ("pages/Buch - Alpha.md", BookText),
        ("pages/Buch - Beta.md", "title:: Beta\ntype:: book\n\n- # Anderes\n\t- Beta Text\n"));

    private readonly Vault _opened;

    private readonly FakeTimeProvider _time = new();

    public BookViewTests()
    {
        _opened = _vault.Open();
        State = new AppState(_time) { CurrentBook = _opened.FindBook("Buch - Alpha") };
    }

    private AppState State { get; }

    private Book Book => State.CurrentBook!;

    public void Dispose() => _vault.Dispose();

    private Guid KeyOf(string content) => Book.Page.AllBlocks().Single(b => b.Content == content).Key;

    private CursorInfo CursorOf(string content, int offset = 0)
    {
        var element = BookElements.Find(Book, KeyOf(content))!;
        return new CursorInfo(element.Kind, element.Key, BookElements.TextBlockOf(Book, element)?.Key, offset);
    }

    [Fact]
    public void MainViewAlone_ForwardsAsBefore()
    {
        var cursor = CursorOf("# Eins");
        State.Cursor = cursor;
        State.CurrentSectionKey = cursor.Key;

        Assert.Single(State.Views);
        Assert.False(State.SecondViewShown);
        Assert.Same(State.Views[0], State.ActiveView);
        Assert.Equal(cursor, State.Views[0].Cursor);
        Assert.Equal(State.ActiveView.CurrentSectionKey, State.CurrentSectionKey);
        Assert.Equal(cursor.Key, State.Views[0].CurrentSectionKey);
    }

    [Fact]
    public async Task Show_SecondViewStartsAtTheActiveSection_WithoutCursor()
    {
        State.CurrentSectionKey = KeyOf("# Zwei");
        State.Cursor = CursorOf("# Zwei");
        var changed = 0;
        State.Changed += () => changed++;

        await State.ShowSecondViewAsync(true);

        Assert.True(State.SecondViewShown);
        Assert.Equal(2, State.Views.Count);
        Assert.Equal(KeyOf("# Zwei"), State.Views[1].CurrentSectionKey);
        Assert.Null(State.Views[1].Cursor);
        Assert.NotNull(State.Views[0].Cursor);
        Assert.Same(State.Views[0], State.ActiveView);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task Views_KeepTheirOwnCursorSectionAndRange()
    {
        State.CurrentSectionKey = KeyOf("# Eins");
        State.Cursor = CursorOf("# Eins");
        State.RangeLevel = 1;
        await State.ShowSecondViewAsync(true);

        await State.ActivateAsync(State.Views[1]);
        State.CurrentSectionKey = KeyOf("# Zwei");
        State.Cursor = CursorOf("# Zwei");

        Assert.Equal(KeyOf("# Eins"), State.Views[0].Cursor!.Key);
        Assert.Equal(1, State.Views[0].RangeLevel);
        Assert.Equal(KeyOf("# Eins"), State.Views[0].CurrentSectionKey);
        Assert.Equal(KeyOf("# Zwei"), State.CurrentElement!.Key);
        Assert.Equal(0, State.RangeLevel);
    }

    [Fact]
    public async Task Activate_FlushesThePreviousViewFirst()
    {
        var log = new List<string>();
        await State.ShowSecondViewAsync(true);
        State.Views[0].FlushEditor = () =>
        {
            log.Add("flush0");
            return Task.CompletedTask;
        };
        State.Changed += () => log.Add("notify");

        await State.ActivateAsync(State.Views[1]);
        await State.ActivateAsync(State.Views[1]);

        Assert.Equal(["flush0", "notify"], log);
        Assert.Same(State.Views[1], State.ActiveView);
    }

    [Fact]
    public async Task RevealElement_GoesToTheActiveViewOnly()
    {
        await State.ShowSecondViewAsync(true);
        await State.ActivateAsync(State.Views[1]);
        var first = new List<Guid>();
        var second = new List<Guid>();
        var state = new List<Guid>();
        State.Views[0].RevealRequested += first.Add;
        State.Views[1].RevealRequested += second.Add;
        State.RevealRequested += state.Add;

        State.RevealElement(KeyOf("Text zwei"));

        Assert.Empty(first);
        Assert.Equal([KeyOf("Text zwei")], second);
        Assert.Equal([KeyOf("Text zwei")], state);
        Assert.Null(State.Views[0].PendingReveal);
        Assert.Equal(KeyOf("Text zwei"), State.Views[1].PendingReveal);
        Assert.Equal(KeyOf("Text zwei"), State.TakePendingReveal());
        Assert.Null(State.Views[1].PendingReveal);
    }

    [Fact]
    public async Task OtherBook_ResetsTheInactiveView()
    {
        State.CurrentSectionKey = KeyOf("# Eins");
        State.Cursor = CursorOf("# Eins");
        await State.ShowSecondViewAsync(true);
        State.Views[1].Cursor = CursorOf("Text zwei");
        State.Views[1].CurrentSectionKey = KeyOf("# Zwei");
        State.Views[1].RangeLevel = 1;

        var beta = _opened.FindBook("Buch - Beta")!;
        State.CurrentBook = beta;

        Assert.Equal(beta.Root.Key, State.Views[1].CurrentSectionKey);
        Assert.Null(State.Views[1].Cursor);
        Assert.Equal(0, State.Views[1].RangeLevel);

        // The same book taken from the vault again does not reset anything.
        State.Views[1].CurrentSectionKey = beta.Root.Key;
        State.Views[1].Cursor = new CursorInfo(ElementKind.TextBlock, Guid.NewGuid(), null, 0);
        State.CurrentBook = _opened.FindBook("Buch - Beta");
        Assert.NotNull(State.Views[1].Cursor);

        // Refresh checks the inactive view's section as well.
        State.Views[1].CurrentSectionKey = Guid.NewGuid();
        State.RefreshBook();
        Assert.Equal(beta.Root.Key, State.Views[1].CurrentSectionKey);
        Assert.Null(State.Views[1].Cursor);
    }

    [Fact]
    public async Task Hide_WhileSecondActive_MainBecomesActive_KeepsItsPlace()
    {
        State.CurrentSectionKey = KeyOf("# Eins");
        State.Cursor = CursorOf("# Eins");
        await State.ShowSecondViewAsync(true);
        await State.ActivateAsync(State.Views[1]);
        State.CurrentSectionKey = KeyOf("# Zwei");
        State.Cursor = CursorOf("# Zwei");

        await State.ShowSecondViewAsync(false);

        Assert.False(State.SecondViewShown);
        Assert.Single(State.Views);
        Assert.Same(State.Views[0], State.ActiveView);
        Assert.Equal(KeyOf("# Eins"), State.CurrentSectionKey);
        Assert.Equal(KeyOf("# Eins"), State.CurrentElement!.Key);
    }

    [Fact]
    public async Task Flush_And_Warn_AskEveryView()
    {
        Assert.Null(State.FlushEditor);
        Assert.Null(State.WarnUnsavedText);
        Assert.Null(State.HasUnsavedEditorText);

        await State.ShowSecondViewAsync(true);
        var log = new List<string>();
        State.Views[0].FlushEditor = () =>
        {
            log.Add("flush0");
            return Task.CompletedTask;
        };
        State.Views[1].FlushEditor = () =>
        {
            log.Add("flush1");
            return Task.CompletedTask;
        };
        State.Views[0].WarnUnsavedText = () =>
        {
            log.Add("warn0");
            return false;
        };
        State.Views[1].WarnUnsavedText = () =>
        {
            log.Add("warn1");
            return true;
        };
        State.Views[1].HasUnsavedEditorText = () => true;

        Assert.True(State.WarnUnsavedText!());
        Assert.True(State.HasUnsavedEditorText!());
        await State.FlushEditor!();

        Assert.Equal(["warn0", "warn1", "flush0", "flush1"], log);

        State.Views[1].WarnUnsavedText = () => true;
        State.Views[0].WarnUnsavedText = () =>
        {
            log.Add("asked");
            return true;
        };
        Assert.True(State.WarnUnsavedText!());
        Assert.Contains("asked", log);
    }

    [Fact]
    public void FlushEditor_Setter_SetsTheFirstView()
    {
        Func<Task> flush = () => Task.CompletedTask;
        State.FlushEditor = flush;

        Assert.Same(flush, State.Views[0].FlushEditor);
        Assert.Same(flush, State.FlushEditor);
        State.FlushEditor = null;
        Assert.Null(State.FlushEditor);
    }

    [Fact]
    public async Task Activate_WhenTheSecondViewIsHiddenDuringTheFlush_DoesNotActivateIt()
    {
        await State.ShowSecondViewAsync(true);
        var second = State.Views[1];
        State.Views[0].FlushEditor = () =>
        {
            State.HideSecondView();
            return Task.CompletedTask;
        };

        await State.ActivateAsync(second);

        Assert.Single(State.Views);
        Assert.Same(State.Views[0], State.ActiveView);
    }

    [Fact]
    public async Task Activate_ThrowingFlush_LeavesTheActiveViewUnchanged()
    {
        await State.ShowSecondViewAsync(true);
        State.Views[0].FlushEditor = () => throw new InvalidOperationException("save failed");

        await Assert.ThrowsAsync<InvalidOperationException>(() => State.ActivateAsync(State.Views[1]));

        Assert.Same(State.Views[0], State.ActiveView);
    }

    [Fact]
    public async Task TryActivate_ThrowingFlush_ReturnsFalse_LeavesTheActiveViewUnchanged()
    {
        await State.ShowSecondViewAsync(true);
        State.Views[0].FlushEditor = () => throw new InvalidOperationException("save failed");

        Assert.False(await State.TryActivateAsync(State.Views[1], NullLogger.Instance));

        Assert.Same(State.Views[0], State.ActiveView);
    }

    [Fact]
    public async Task TryActivate_ActiveView_True_RemovedView_False()
    {
        await State.ShowSecondViewAsync(true);
        var second = State.Views[1];
        Assert.True(await State.TryActivateAsync(State.Views[0], NullLogger.Instance));
        Assert.True(await State.TryActivateAsync(second, NullLogger.Instance));
        Assert.Same(second, State.ActiveView);

        await State.ShowSecondViewAsync(false);

        Assert.False(await State.TryActivateAsync(second, NullLogger.Instance));
        Assert.Same(State.Views[0], State.ActiveView);
    }

    [Fact]
    public async Task Activate_PreviousEditorStillHoldsUnsavedText_StaysActive_AndNotifies()
    {
        await State.ShowSecondViewAsync(true);
        var unsaved = true;
        var log = new List<string>();
        State.Views[0].FlushEditor = () =>
        {
            log.Add("flush0");
            return Task.CompletedTask;
        };
        State.Views[0].HasFailedEditorText = () => unsaved;
        State.Changed += () => log.Add("notify");

        Assert.False(await State.TryActivateAsync(State.Views[1], NullLogger.Instance));

        Assert.Same(State.Views[0], State.ActiveView);
        Assert.Equal(["flush0", "notify"], log);

        // Once the text is saved, the switch goes through.
        unsaved = false;
        Assert.True(await State.TryActivateAsync(State.Views[1], NullLogger.Instance));
        Assert.Same(State.Views[1], State.ActiveView);
    }

    [Fact]
    public async Task Show_SecondViewRevealsTheActiveSection_WithoutTakingTheFocus()
    {
        State.CurrentSectionKey = KeyOf("# Zwei");
        State.Cursor = CursorOf("Text eins");

        await State.ShowSecondViewAsync(true);

        Assert.Equal(KeyOf("# Zwei"), State.Views[1].PendingReveal);
        Assert.Equal(0, State.Views[1].PendingRevealOffset);
        Assert.False(State.Views[1].PendingRevealFocus);
        Assert.Null(State.Views[0].PendingReveal);
        Assert.Null(State.PendingReveal);

        // A reveal asked for later (a jump) takes the focus again.
        State.Views[1].TakePendingReveal();
        await State.ActivateAsync(State.Views[1]);
        State.RevealElement(KeyOf("Text zwei"));
        Assert.True(State.Views[1].PendingRevealFocus);
    }

    [Fact]
    public async Task Hide_WhileSecondActive_RestartsTheDwell_ForTheMainViewsCursor()
    {
        State.Cursor = CursorOf("# Eins");
        await State.ShowSecondViewAsync(true);
        await State.ActivateAsync(State.Views[1]);
        State.Cursor = CursorOf("# Zwei");

        await State.ShowSecondViewAsync(false);
        _time.Advance(NavigationHistory.DwellTime);

        // The dwell recorded "Eins" (the active block now), not "Zwei" of the hidden view.
        Assert.False(State.CanGoBack);
        Assert.Equal(KeyOf("# Eins"), State.Position!.ElementKey);
    }

    [Fact]
    public async Task CombinedFlush_TriesEveryEditor_ThenRethrows()
    {
        await State.ShowSecondViewAsync(true);
        var log = new List<string>();
        var first = new InvalidOperationException("oben");
        State.Views[0].FlushEditor = () =>
        {
            log.Add("flush0");
            return Task.FromException(first);
        };
        State.Views[1].FlushEditor = () =>
        {
            log.Add("flush1");
            return Task.CompletedTask;
        };

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => State.FlushEditor!());

        Assert.Same(first, thrown);
        Assert.Equal(["flush0", "flush1"], log);

        // Both failing: both are tried, both reported.
        var second = new IOException("unten");
        State.Views[1].FlushEditor = () =>
        {
            log.Add("flush1");
            throw second;
        };
        log.Clear();

        var both = await Assert.ThrowsAsync<AggregateException>(() => State.FlushEditor!());

        Assert.Equal(["flush0", "flush1"], log);
        Assert.Equal([first, second], both.InnerExceptions);
    }

    [Fact]
    public async Task Activate_RestartsTheDwell_ForTheNewViewsCursor()
    {
        State.Cursor = CursorOf("# Eins");
        await State.ShowSecondViewAsync(true);
        State.Views[1].Cursor = CursorOf("# Zwei");

        await State.ActivateAsync(State.Views[1]);
        _time.Advance(NavigationHistory.DwellTime);

        // The dwell recorded "Zwei" (the active block), not "Eins" of the old view.
        Assert.False(State.CanGoBack);
    }

    [Fact]
    public async Task Show_FirstTime_StartsAtTheActiveViewsTopElement()
    {
        State.CurrentSectionKey = KeyOf("# Eins");
        State.ActiveView.TopKey = KeyOf("Text zwei");

        await State.ShowSecondViewAsync(true);

        Assert.True(State.SecondViewShown);
        Assert.Same(State.SecondView, State.Views[1]);
        Assert.Equal(KeyOf("# Eins"), State.SecondView.CurrentSectionKey);
        Assert.Equal(KeyOf("Text zwei"), State.SecondView.PendingReveal);
        Assert.False(State.SecondView.PendingRevealFocus);
    }

    [Fact]
    public async Task OtherBook_WhileHidden_SecondViewOpensAtTheMainViewsPlace()
    {
        await State.ShowSecondViewAsync(true);
        var second = State.SecondView;
        second.TakePendingReveal();
        second.Cursor = CursorOf("Text zwei");
        second.TopKey = KeyOf("# Zwei");
        await State.ShowSecondViewAsync(false);

        State.CurrentBook = _opened.FindBook("Buch - Beta");
        var place = Guid.NewGuid();
        State.ActiveView.TopKey = place;
        await State.ShowSecondViewAsync(true);

        // A fresh start, not a restore of the old book's place.
        Assert.Null(second.PendingRestore);
        Assert.Equal(place, second.PendingReveal);
    }

    [Fact]
    public async Task HiddenAndShownAgain_KeepsItsView_RestoresItsCursorAndTop()
    {
        await State.ShowSecondViewAsync(true);
        var second = State.SecondView;
        second.TakePendingReveal();
        second.Cursor = CursorOf("Text zwei");
        second.CurrentSectionKey = KeyOf("# Zwei");

        await State.ShowSecondViewAsync(false);

        Assert.False(State.SecondViewShown);
        Assert.Single(State.Views);
        Assert.Same(second, State.SecondView);
        Assert.Equal(KeyOf("Text zwei"), second.Cursor!.Key);

        // Its cursor goes back where it was (no reveal moves it), with its top element if it reported one.
        State.CurrentSectionKey = KeyOf("# Eins");
        await State.ShowSecondViewAsync(true);
        Assert.Null(second.PendingReveal);
        Assert.Equal((CursorOf("Text zwei"), (Guid?)null), second.PendingRestore);
        Assert.Equal(KeyOf("# Zwei"), second.CurrentSectionKey);

        second.TakePendingRestore();
        second.Cursor = CursorOf("Text zwei", 5);
        second.TopKey = KeyOf("# Zwei");
        await State.ShowSecondViewAsync(false);
        await State.ShowSecondViewAsync(true);
        Assert.Equal((CursorOf("Text zwei", 5), (Guid?)KeyOf("# Zwei")), second.PendingRestore);
        Assert.Equal(CursorOf("Text zwei", 5), second.Cursor);

        // A jump asked for afterwards replaces the restore.
        await State.ActivateAsync(second);
        State.RevealElement(KeyOf("Text eins"));
        Assert.Null(second.PendingRestore);
        Assert.Equal(KeyOf("Text eins"), second.PendingReveal);
    }

    [Fact]
    public async Task Hide_FlushesItsEditorFirst_StaysShownWhileTheTextCouldNotBeSaved()
    {
        await State.ShowSecondViewAsync(true);
        await State.ActivateAsync(State.SecondView);
        var unsaved = true;
        var log = new List<string>();
        State.SecondView.FlushEditor = () =>
        {
            log.Add("flush");
            return Task.CompletedTask;
        };
        State.SecondView.HasUnsavedEditorText = () => unsaved;

        await State.ShowSecondViewAsync(false);

        Assert.Equal(["flush"], log);
        Assert.True(State.SecondViewShown);
        Assert.Same(State.SecondView, State.ActiveView);

        unsaved = false;
        await State.ShowSecondViewAsync(false);

        Assert.False(State.SecondViewShown);
        Assert.Same(State.Views[0], State.ActiveView);

        // A flush that throws changes nothing either.
        await State.ShowSecondViewAsync(true);
        State.SecondView.FlushEditor = () => throw new IOException("locked");
        await Assert.ThrowsAsync<IOException>(() => State.ShowSecondViewAsync(false));
        Assert.True(State.SecondViewShown);
    }

    [Fact]
    public async Task OtherBook_ResetsTheHiddenSecondView_Too()
    {
        await State.ShowSecondViewAsync(true);
        var second = State.SecondView;
        second.Cursor = CursorOf("Text zwei");
        second.CurrentSectionKey = KeyOf("# Zwei");
        second.TopKey = KeyOf("# Zwei");
        await State.ShowSecondViewAsync(false);

        var beta = _opened.FindBook("Buch - Beta")!;
        State.CurrentBook = beta;

        Assert.Equal(beta.Root.Key, second.CurrentSectionKey);
        Assert.Null(second.Cursor);
        Assert.Null(second.TopKey);
        Assert.Single(State.Views);
    }
}

/// <summary>What the session's focus feed gets from the active view.</summary>
public class BookViewFocusTests : UiTestContext
{
    private readonly TestVault _vault = TestVault.Create(
        ("pages/Buch - Alpha.md", "title:: Alpha\ntype:: book\n\n- # Eins\n\t- Text eins\n- # Zwei\n\t- Text zwei\n"));

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _vault.Dispose();
        }
    }

    [Fact]
    public async Task SetFocus_GetsTheActiveViewsSection_AfterActivate()
    {
        var session = await OpenSessionAsync(_vault);
        var book = State.CurrentBook!;
        var zwei = book.Page.AllBlocks().Single(b => b.Content == "# Zwei").Key;
        await State.ShowSecondViewAsync(true);
        State.Views[1].CurrentSectionKey = zwei;

        await State.ActivateAsync(State.Views[1]);

        var focus = typeof(VaultSession).GetField("_focusSection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Assert.Equal(zwei, (Guid)focus.GetValue(session)!);
    }

    [Fact]
    public async Task SameVaultOpenedAgain_SameBook_ResetsTheInactiveView()
    {
        var old = await OpenSessionAsync(_vault);
        var book = State.CurrentBook!;
        var zwei = book.Page.AllBlocks().Single(b => b.Content == "# Zwei").Key;
        var text = book.Page.AllBlocks().Single(b => b.Content == "Text zwei").Key;
        await State.ShowSecondViewAsync(true);
        State.Views[1].CurrentSectionKey = zwei;
        State.Views[1].Cursor = new CursorInfo(ElementKind.TextBlock, text, text, 0);
        State.Views[1].RangeLevel = 1;

        // As the shell opens a vault: the new session, then its book (the same link name), then the active view's place.
        var reopened = await OpenSessionAsync(_vault);
        old.Dispose();
        Assert.Equal(book.LinkName, State.CurrentBook!.LinkName);

        Assert.Equal(State.CurrentBook!.Root.Key, State.Views[1].CurrentSectionKey);
        Assert.Null(State.Views[1].Cursor);
        Assert.Equal(0, State.Views[1].RangeLevel);

        // Taking the same book from the vault again (a refresh) resets nothing.
        State.Views[1].CurrentSectionKey = zwei;
        State.Views[1].Cursor = new CursorInfo(ElementKind.TextBlock, text, text, 0);
        State.CurrentBook = reopened.Vault.FindBook(book.LinkName);
        Assert.NotNull(State.Views[1].Cursor);
    }
}
