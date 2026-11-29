using System.Diagnostics;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NoteEvolution.Core.Books;
using NoteEvolution.Core.Links;
using NoteEvolution.Core.Model;
using NoteEvolution.Core.Storage;
using NoteEvolution.Core.Vaults;
using NoteEvolution.UI.Editor;
using NoteEvolution.UI.History;
using NoteEvolution.UI.Resources;

namespace NoteEvolution.UI.State;

/// <summary>
/// What an insert picker of the section bar chose (<see cref="ManuscriptCommands.InsertAppendixRefAsync"/>): a person or
/// a source by its <see cref="Block.Key"/> (it may have no <c>id::</c> yet), or <c>null</c> for „Neu anlegen …“, and for
/// a source the locator typed (<c>null</c>: none).
/// </summary>
public sealed record AppendixPick(AppendixKind Kind, Guid? EntryKey, string? Locator);

/// <summary>Where a dragged range is dropped.</summary>
public abstract record RangeDrop
{
    private RangeDrop()
    {
    }

    /// <summary>In an editor, on the element with this key (heading, text block or detail); null: above the first element.</summary>
    public sealed record InEditor(Guid? ElementKey) : RangeDrop;

    /// <summary>On a heading of an outline (Guid.Empty = prologue).</summary>
    public sealed record OnSection(Guid SectionKey) : RangeDrop;

    /// <summary>In front of a heading of an outline.</summary>
    public sealed record BeforeSection(Guid SectionKey) : RangeDrop;

    /// <summary>At the end of an outline.</summary>
    public sealed record AtEnd : RangeDrop;
}

/// <summary>
/// The structure commands of the manuscript (spec 3) on the element at the editor cursor
/// (<see cref="AppState.CurrentElement"/>), and Merge and Wrap on the marked range (<see cref="AppState.CurrentRange"/>,
/// package B, spec 4, 5), shared by the editor's shortcuts and the buttons of the marking. Every command is one entry
/// of the session's undo stack.
/// </summary>
public static class ManuscriptCommands
{
    /// <summary>
    /// Whether <paramref name="command"/> is possible now: the book is writable, no conflict is open for it (R26), and
    /// the command fits the cursor element (e.g. no indent without a previous heading of the same level, no outdent
    /// on level 1, indent, outdent and remove only on headings, ToggleRemark and AddRemark only on a text block or
    /// detail). Delete and ToggleRemark only take the element the cursor itself is in (<see cref="TargetOf"/>). An
    /// irregular section (a heading in it that is not deeper) is no exception: the editor marks what the book tree holds
    /// (package B), which is what the commands act on. At range level −1 Delete, Indent and Outdent are not possible on an element with sub-elements (<see cref="HasSubElements"/>): the box marks the
    /// element alone, but they would take its sub-elements along. Merge needs a group of at least two text blocks in the
    /// marked range (<see cref="RangeInfo.MergeGroups"/>) or a text block or detail with its details as the range that
    /// has a detail to merge into its text (<see cref="RangeInfo.MergesDetails"/>), Wrap a range head that
    /// <see cref="ManuscriptEditor.CanWrap"/> takes (not the whole book, no detail).
    /// </summary>
    public static bool CanRun(AppState state, SectionCommand command) =>
        state is { Session: { } session, CurrentBook: { Page.IsReadOnly: false } book }
        && !session.HasOpenConflict(book.Page.FilePath)
        && Applies(state, book, command);

    /// <summary>
    /// Runs <paramref name="command"/> on the cursor element. The editor saves its text first; text it could not save
    /// refuses the command before anything changes. A read-only book or an open conflict refuses it too; a command
    /// that does not fit the element (<see cref="CanRun"/>) does nothing. The structure commands save the page through
    /// <see cref="VaultSession.TrySave"/> and push an undo action (<paramref name="undoDescription"/>) that is refused
    /// once the page changed after the command; removing a heading gets a targeted undo instead
    /// (<see cref="RemovedHeading"/>), which later edits elsewhere do not block. Deleting a text block, a heading or a
    /// detail with linked blocks goes through the link service, which also removes the usages from the notes; it is
    /// refused while a conflict is open for one of those notes' pages (R26). Merge goes through the link service as well
    /// (with its own undo action), refused the same way for the note pages of the merged blocks' sources, and refused
    /// with <c>SectionMergeRefused</c> when the link service refuses it (<see cref="MergeRefusedException"/>); it reveals
    /// the first remaining block. JoinPrevious merges the text block at the cursor with the one before it in the same
    /// way (<see cref="TryJoinPreviousAsync"/>) and reveals the remaining block at the seam. On a text block or detail
    /// range Merge merges its details into its text instead
    /// (<see cref="ILinkService.MergeDetails"/>, refused the same way for the note pages of the blocks in its subtree)
    /// and reveals the head. Wrap gets a targeted undo (<see cref="WrapUndo"/>) and reveals the new heading. Merge
    /// and Wrap do nothing when saving the editor's text changed the marked range (another head or level, e.g. the
    /// cursor's detail the book did not know before). ToggleRemark makes the text block or detail at the cursor a
    /// remark, or a draft again if it is one (<see cref="ManuscriptEditor.SetStatus"/>), and reveals nothing (the
    /// cursor stays); AddRemark adds an empty remark detail to the cursor's text block
    /// (<see cref="ManuscriptEditor.AddRemark"/>) and reveals it. Both save the page with a <see cref="StructureUndo"/>
    /// and never go through the structure commands' switch, so neither can delete a detail. Whatever
    /// happens, the book view is taken from the vault again, the new or moved element is revealed (the cursor goes
    /// there, the range back to level 0) and <see cref="AppState.Notify"/> is raised.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the command ran (or did nothing) without remark.</returns>
    public static async Task<AdoptMessage?> RunAsync(AppState state, SectionCommand command, string undoDescription, ILogger logger)
    {
        Guid? reveal = null;
        var offset = 0;
        try
        {
            AdoptMessage? message;
            if (command == SectionCommand.JoinPrevious)
            {
                (message, reveal, offset) = await TryJoinPreviousAsync(state, logger);
            }
            else
            {
                (message, reveal) = await TryRunAsync(state, command, undoDescription, logger);
            }

            return message;
        }
        finally
        {
            // On success the book changed; after a failure the vault holds the page as it is on disk again.
            state.RefreshBook();
            if (reveal is { } key)
            {
                state.RevealElement(key, offset);
            }

            state.Notify();
        }
    }

    /// <summary>
    /// The status of the text block or detail with the cursor's own key in the current book (as for Delete, never the
    /// fallback element), which the status selection shows and <see cref="SetStatusAsync"/> changes; <c>null</c> on a
    /// heading or without such an element.
    /// </summary>
    public static BlockStatus? StatusAt(AppState state) =>
        state.CurrentBook is { } book && StatusTargetOf(state, book) is { } element
            ? BlockStatuses.Of(BlockOf(book, element))
            : null;

    /// <summary>
    /// Whether <see cref="SetStatusAsync"/> is possible now: the book is writable, no conflict is open for it (R26), and
    /// the cursor is in a text block or detail (<see cref="StatusAt"/>).
    /// </summary>
    public static bool CanSetStatus(AppState state) =>
        state is { Session: { } session, CurrentBook: { Page.IsReadOnly: false } book }
        && !session.HasOpenConflict(book.Page.FilePath)
        && StatusTargetOf(state, book) is not null;

    /// <summary>
    /// Sets the status of the text block or detail at the cursor (<see cref="StatusAt"/>) to <paramref name="status"/>
    /// (<see cref="ManuscriptEditor.SetStatus"/>), in the same order as <see cref="RunAsync"/>: the editor saves its
    /// text first, and text it could not save refuses the change; a read-only book or an open conflict refuses it too.
    /// On a heading, without an element at the cursor or when the element already has the status nothing changes.
    /// The page is saved with an undo action (<paramref name="undoDescription"/>) that is refused once the page changed
    /// after the change. The cursor stays where it is; the book view is taken from the vault again and
    /// <see cref="AppState.Notify"/> is raised.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the status was set (or nothing changed) without remark.</returns>
    public static async Task<AdoptMessage?> SetStatusAsync(AppState state, BlockStatus status, string undoDescription, ILogger logger)
    {
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null || StatusTargetOf(state, book) is not { } element
                || BlockStatuses.Of(BlockOf(book, element)) == status)
            {
                return message;
            }

            return RunStatus(session, book, () =>
            {
                ManuscriptEditor.SetStatus(book, element, status, session.Clock.Now);
                return null;
            }, undoDescription, logger).Message;
        }
        finally
        {
            // On success the book changed; after a failure the vault holds the page as it is on disk again.
            state.RefreshBook();
            state.Notify();
        }
    }

    /// <summary>
    /// Whether <see cref="InsertReferenceAsync"/> is possible now: as for <see cref="CanSetStatus"/>, the book is
    /// writable, no conflict is open for it (R26), and the cursor is in a text block or detail (headings hold no
    /// references).
    /// </summary>
    public static bool CanInsertReference(AppState state) => CanSetStatus(state);

    /// <summary>
    /// Inserts a cross reference to the heading or text block <paramref name="targetKey"/> at the cursor of the text
    /// block or detail at the cursor (<see cref="ManuscriptEditor.InsertReference"/>, spec 2.2), in the same order as
    /// <see cref="RunAsync"/>: the editor saves its text first, and text it could not save refuses the command; a
    /// read-only book or an open conflict refuses it too. The editor reports the cursor's offset in the text it shows;
    /// it is converted to the offset in the block's Markdown (<see cref="ManuscriptEditor.ContentOffset"/>). On a
    /// heading or without an element at the cursor nothing changes; an invalid target shows <c>SectionCommandFailed</c>.
    /// The reference and an <c>id::</c> the target gets are saved together with one undo action
    /// (<paramref name="undoDescription"/>) that is refused once the page changed after the command. The element is
    /// revealed with the cursor right after the reference and the range level kept; the book view is taken from the
    /// vault again and <see cref="AppState.Notify"/> is raised. Should no place in the Markdown show the cursor's offset
    /// (not expected), a warning is logged and the reference goes at the end of the text.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the reference was inserted (or nothing changed) without remark.</returns>
    public static Task<AdoptMessage?> InsertReferenceAsync(AppState state, Guid targetKey, string undoDescription, ILogger logger) =>
        InsertAtCursorAsync(
            state, null, (book, key, offset, now) => ManuscriptEditor.InsertReference(book, key, offset, targetKey, now), undoDescription, logger);

    /// <summary>
    /// Whether the writing actions of the repetitions tab are possible now: a book is shown, it is writable (the
    /// editor is not locked) and no conflict is open for it (R26).
    /// </summary>
    public static bool CanChangeRepetition(AppState state) =>
        state is { Session: { } session, CurrentBook: { Page.IsReadOnly: false } book }
        && !session.HasOpenConflict(book.Page.FilePath);

    /// <summary>
    /// Appends a reference from the text block <paramref name="from"/> to the text block <paramref name="to"/>
    /// (<see cref="ManuscriptEditor.AppendReference"/>), with <paramref name="both"/> also one from <paramref name="to"/>
    /// to <paramref name="from"/>, in one saved change with one undo action (<paramref name="undoDescription"/>); a
    /// direction that exists already is skipped, and with none left nothing changes. The
    /// editor saves its text first (<see cref="PrepareAsync"/>). A block that is no longer in the book shows
    /// <c>RepetitionGone</c> and changes nothing.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the reference(s) were appended without remark.</returns>
    public static async Task<AdoptMessage?> AppendReferenceAsync(
        AppState state, Guid from, Guid to, bool both, string undoDescription, ILogger logger)
    {
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null)
            {
                return message;
            }

            if (book.FindTextBlock(from) is null || book.FindTextBlock(to) is null)
            {
                return RepetitionGone;
            }

            // A direction that exists already is not appended again; with nothing left the file stays as it is.
            var forward = !ManuscriptEditor.RefersTo(book, from, to);
            var back = both && !ManuscriptEditor.RefersTo(book, to, from);
            if (!forward && !back)
            {
                return null;
            }

            return RunStatus(session, book, () =>
            {
                if (forward)
                {
                    ManuscriptEditor.AppendReference(book, from, to, session.Clock.Now);
                }

                if (back)
                {
                    ManuscriptEditor.AppendReference(book, to, from, session.Clock.Now);
                }

                return null;
            }, undoDescription, logger).Message;
        }
        finally
        {
            state.RefreshBook();
            state.Notify();
        }
    }

    /// <summary>
    /// Sets or clears "Gewollt" for the pair of text blocks <paramref name="a"/> and <paramref name="b"/>
    /// (<see cref="AcceptedRepetitions.Set"/>). A block without an <c>id::</c> gets one first, saved with one undo action
    /// (<paramref name="undoDescription"/>); when both have one the book file is not touched and nothing is pushed. The
    /// editor saves its text first. A block that is no longer in the book shows <c>RepetitionGone</c> and changes
    /// nothing. Afterwards the session's repetitions are analysed anew.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the pair was set or cleared without remark.</returns>
    public static async Task<AdoptMessage?> SetRepetitionAcceptedAsync(
        AppState state, Guid a, Guid b, bool accepted, string undoDescription, ILogger logger)
    {
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null)
            {
                return message;
            }

            if (book.FindTextBlock(a)?.Block is not { } blockA || book.FindTextBlock(b)?.Block is not { } blockB)
            {
                return RepetitionGone;
            }

            var idsSaved = false;
            if (blockA.Id is null || blockB.Id is null)
            {
                message = RunStatus(session, book, () =>
                {
                    ManuscriptEditor.EnsureIds(book, a, b);
                    return null;
                }, undoDescription, logger).Message;
                if (message is not null)
                {
                    return message;
                }

                idsSaved = true;
            }

            var liveIds = new HashSet<Guid>();
            CollectTextBlockIds(book.Root, liveIds);
            try
            {
                session.AcceptedRepetitions.Set(book.LinkName, blockA.Id!.Value, blockB.Id!.Value, accepted, liveIds);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Everything stays as it was: the ids this command just saved are taken back, with their undo step.
                logger.LogWarning(ex, "Writing the accepted repetitions failed");
                if (idsSaved && !session.TryUndo(out var undoError))
                {
                    logger.LogError(undoError, "Taking back the ids after a failed write of the accepted repetitions failed");
                }

                return new AdoptMessage("SectionCommandFailed", true);
            }

            session.RefreshRepetitions();
            return null;
        }
        finally
        {
            state.RefreshBook();
            state.Notify();
        }
    }

    /// <summary>
    /// Shows the text block <paramref name="origin"/> (the origin of the repetitions tab's hit) in the active view, as
    /// <see cref="AppState.RevealElement"/> does; a split view stays as it is. A block that is no longer in the book
    /// shows <c>RepetitionGone</c> and changes nothing.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the block was revealed (or there is no book).</returns>
    public static Task<AdoptMessage?> RevealRepetitionAsync(AppState state, Guid origin)
    {
        if (state.CurrentBook is not { } book)
        {
            return Task.FromResult<AdoptMessage?>(null);
        }

        if (book.FindTextBlock(origin) is null)
        {
            return Task.FromResult<AdoptMessage?>(RepetitionGone);
        }

        state.RevealElement(origin);
        state.Notify();
        return Task.FromResult<AdoptMessage?>(null);
    }

    /// <summary>Adds the ids of all text blocks in <paramref name="node"/> and below it to <paramref name="ids"/>.</summary>
    private static void CollectTextBlockIds(OutlineNode node, HashSet<Guid> ids)
    {
        foreach (var item in node.Items)
        {
            switch (item)
            {
                case TextBlock { Block.Id: { } id }:
                    ids.Add(id);
                    break;
                case OutlineNode child:
                    CollectTextBlockIds(child, ids);
                    break;
            }
        }
    }

    /// <summary>
    /// Inserts a reference to the appendix entry <paramref name="entryKey"/> (its <see cref="Block.Key"/>) at the cursor
    /// (appendix spec 3), as <see cref="InsertReferenceAsync"/> inserts a cross reference: for a person
    /// (<see cref="AppendixKind.People"/>) a block reference <c>((id))</c>, for a source a citation
    /// <c>{{quelle ((id)) Fundstelle}}</c> with <paramref name="locator"/> (none if empty)
    /// (<see cref="ManuscriptEditor.InsertAppendixRef"/>). An entry without an <c>id::</c> gets one, saved with the
    /// reference under the same undo action. A key that is no person or source of the book shows
    /// <c>SectionCommandFailed</c>.
    /// </summary>
    /// <param name="at">
    /// The cursor to insert at instead of the current one, e.g. the one a picker opened at before the appendix window
    /// took the focus; <c>null</c>: <see cref="AppState.Cursor"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is neither people nor sources.</exception>
    public static Task<AdoptMessage?> InsertAppendixRefAsync(
        AppState state, AppendixKind kind, Guid entryKey, string? locator, string undoDescription, ILogger logger, CursorInfo? at = null)
    {
        if (kind is not (AppendixKind.People or AppendixKind.Sources))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only people and sources are referred to in the text.");
        }

        return InsertAtCursorAsync(
            state, at, (book, key, offset, now) => ManuscriptEditor.InsertAppendixRef(book, key, offset, kind, entryKey, locator, now),
            undoDescription, logger);
    }

    /// <summary>
    /// Gives the source citation of <paramref name="sourceId"/> at <paramref name="offset"/> (as the editor shows the text)
    /// of the text block or detail <paramref name="elementKey"/> the locator <paramref name="locator"/>
    /// (<see cref="ManuscriptEditor.SetCitationLocator"/>), refused like <see cref="SetStatusAsync"/> and saved with one
    /// undo action. The cursor goes right after the citation; the book view is taken from the vault again and
    /// <see cref="AppState.Notify"/> is raised. No such citation shows <c>SectionCommandFailed</c>.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the locator was set (or nothing changed) without remark.</returns>
    public static async Task<AdoptMessage?> SetCitationLocatorAsync(
        AppState state, Guid elementKey, int offset, Guid sourceId, string? locator, string undoDescription, ILogger logger)
    {
        Guid? reveal = null;
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null || BookElements.Find(book, elementKey) is not { Kind: not ElementKind.Heading } element)
            {
                return message;
            }

            (message, reveal) = RunStatus(session, book, () =>
            {
                ManuscriptEditor.SetCitationLocator(book, element.Key, offset, sourceId, locator, session.Clock.Now);
                return element.Key;
            }, undoDescription, logger);
            return message;
        }
        finally
        {
            state.RefreshBook();
            if (reveal is { } key)
            {
                state.RevealElement(key, offset + 1, keepRange: true);
            }

            state.Notify();
        }
    }

    /// <summary>
    /// Imports the file <paramref name="fileName"/> with <paramref name="bytes"/> into the vault's <c>assets</c> folder
    /// (<see cref="VaultAssets.Import"/>) and inserts an image block after the element at the cursor
    /// (<see cref="ManuscriptEditor.InsertImageBlock"/>; without a cursor element at the start of the current section), in
    /// the same order as <see cref="RunAsync"/>: the editor saves its text first, and a read-only book or an open conflict
    /// refuses the command before a file is written. A format that is no image shows <c>ImageFormatRefused</c>, no bytes or
    /// more than <see cref="VaultAssets.MaxBytes"/> <c>ImageTooLarge</c>, a file that cannot be written
    /// <c>ImageWriteFailed</c> (nothing changed in the book). The page is saved with one undo action
    /// (<paramref name="undoDescription"/>); the file stays when the undo is taken or saving the page fails. The new block
    /// is revealed, the book view is taken from the vault again and <see cref="AppState.Notify"/> is raised.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the image was inserted without remark.</returns>
    public static async Task<AdoptMessage?> InsertImageAsync(
        AppState state, string fileName, byte[] bytes, string undoDescription, ILogger logger)
    {
        Guid? reveal = null;
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null)
            {
                return message;
            }

            string path;
            try
            {
                path = VaultAssets.Import(session.Vault.Root, book.Page.FilePath, fileName, bytes);
            }
            catch (AssetRefusedException ex)
            {
                return new AdoptMessage(ex.Message == "size" ? "ImageTooLarge" : "ImageFormatRefused", true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "The image {Name} could not be written to the assets folder", fileName);
                return new AdoptMessage("ImageWriteFailed", true);
            }

            var current = (state.Cursor is { } cursor ? BookElements.Find(book, cursor.Key) : null) ?? state.CurrentElement
                ?? BookElements.Find(book, book.Root.Key);
            if (current is null)
            {
                return null;
            }

            (message, reveal) = RunStatus(
                session, book, () => ManuscriptEditor.InsertImageBlock(book, current, BlockImages.Format("", path), session.Clock.Now),
                undoDescription, logger);
            return message;
        }
        finally
        {
            state.RefreshBook();
            if (reveal is { } key)
            {
                state.RevealElement(key);
            }

            state.Notify();
        }
    }

    /// <summary>
    /// Gives the image at <paramref name="shownOffset"/> (as the editor shows the text) of the text block or detail
    /// <paramref name="elementKey"/> the caption <paramref name="caption"/> (<see cref="ManuscriptEditor.SetImageCaption"/>),
    /// refused like <see cref="SetStatusAsync"/> and saved with one undo action. The same caption changes nothing and
    /// pushes no undo action; no image there shows <c>SectionCommandFailed</c>. The book view is taken from the vault
    /// again and <see cref="AppState.Notify"/> is raised.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the caption was set (or nothing changed) without remark.</returns>
    public static async Task<AdoptMessage?> SetImageCaptionAsync(
        AppState state, Guid elementKey, int shownOffset, string caption, string undoDescription, ILogger logger)
    {
        Guid? reveal = null;
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null || BookElements.Find(book, elementKey) is not { Kind: not ElementKind.Heading } element)
            {
                return message;
            }

            var index = ManuscriptEditor.ImageIndexAt(book, element.Key, shownOffset);
            if (index is null)
            {
                return new AdoptMessage("SectionCommandFailed", true);
            }

            var page = book.Page;
            var before = PageStructureSnapshot.Capture(page);
            try
            {
                if (!ManuscriptEditor.SetImageCaption(book, element.Key, index.Value, caption, session.Clock.Now))
                {
                    return null;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                logger.LogWarning(ex, "Changing the image caption was refused");
                return new AdoptMessage("SectionCommandFailed", true);
            }

            if (!session.TrySave(page, out var error))
            {
                return SaveFailed(session, page, error);
            }

            session.Undo.Push(new StructureUndo(undoDescription, session, page.FilePath, before, PageStructureSnapshot.Capture(page)));
            reveal = element.Key;
            return null;
        }
        finally
        {
            state.RefreshBook();
            if (reveal is { } key)
            {
                state.RevealElement(key, shownOffset + 1, keepRange: true);
            }

            state.Notify();
        }
    }

    /// <summary>
    /// The picture of the image a book's Markdown <paramref name="path"/> names, as a data URL
    /// (<see cref="VaultAssets.Resolve"/> against the vault root and the book's file), or the text to show instead:
    /// <c>ImageMissing</c> for a path that is remote, outside the vault, not an image or not a readable file,
    /// <c>ImageTooLargeToShow</c> for a file over <see cref="VaultAssets.MaxBytes"/>. Never throws.
    /// </summary>
    public static ImageView LoadImage(VaultSession session, Book book, string path, IStringLocalizer<Strings> texts)
    {
        try
        {
            if (VaultAssets.Resolve(session.Vault.Root, book.Page.FilePath, path) is not { } full)
            {
                return new ImageView(null, texts["ImageMissing", path]);
            }

            if (new FileInfo(full).Length > VaultAssets.MaxBytes)
            {
                return new ImageView(null, texts["ImageTooLargeToShow", path]);
            }

            return new ImageView($"data:{VaultAssets.MimeOf(full)};base64,{Convert.ToBase64String(File.ReadAllBytes(full))}", null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new ImageView(null, texts["ImageMissing", path]);
        }
    }

    /// <summary>
    /// What <see cref="InsertReferenceAsync"/> and <see cref="InsertAppendixRefAsync"/> share: <paramref name="insert"/>
    /// gets the book, the element and the offset in its Markdown; the inserted text shows as one node.
    /// </summary>
    private static async Task<AdoptMessage?> InsertAtCursorAsync(
        AppState state, CursorInfo? at, Action<Book, Guid, int, DateTimeOffset> insert, string undoDescription, ILogger logger)
    {
        Guid? reveal = null;
        var after = 0;
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null || (at ?? state.Cursor) is not { } cursor
                || (at is null ? StatusTargetOf(state, book) : BookElements.Find(book, at.Key)) is not { Kind: not ElementKind.Heading } element)
            {
                return message;
            }

            (message, reveal) = RunStatus(session, book, () =>
            {
                var offset = ManuscriptEditor.ContentOffset(book, element.Key, cursor.Offset);
                if (offset is null)
                {
                    // The end of the text at least keeps the text around the reference as it is.
                    logger.LogWarning(
                        "No place in the Markdown of {Element} shows offset {Offset}; the reference goes at the end", element.Key, cursor.Offset);
                }

                // The editor shows the reference as one node: one position of its text.
                after = offset is null ? int.MaxValue : cursor.Offset + 1;
                insert(book, element.Key, offset ?? int.MaxValue, session.Clock.Now);
                return element.Key;
            }, undoDescription, logger);
            return message;
        }
        finally
        {
            // On success the book changed; after a failure the vault holds the page as it is on disk again.
            state.RefreshBook();
            if (reveal is { } key)
            {
                // The cursor goes right after the reference; the range stays.
                state.RevealElement(key, after, keepRange: true);
            }

            state.Notify();
        }
    }

    /// <summary>
    /// The level of the element at the cursor (as for Delete, never the fallback element) the level buttons show
    /// (spec 4.1): 0 (Text) for a text block or detail, 1–6 for a heading; <c>null</c> without such an element.
    /// </summary>
    public static int? LevelAt(AppState state) =>
        state.CurrentBook is { } book && LevelTargetOf(state, book) is { } element
            ? element.Kind == ElementKind.Heading ? book.FindNode(element.Key)!.Level : 0
            : null;

    /// <summary>
    /// Why the level button <paramref name="level"/> (0 = Text, 1–6 = H1–H6) cannot convert the element at the cursor
    /// (<see cref="ManuscriptEditor.LevelBlocked"/>), for its tooltip: the resource key of the reason; <c>null</c> if it
    /// can, or without an element.
    /// </summary>
    public static string? LevelBlocked(AppState state, int level) =>
        state.CurrentBook is { } book && LevelTargetOf(state, book) is { } element
            ? ManuscriptEditor.LevelBlocked(book, element, level)
            : null;

    /// <summary>
    /// Whether <see cref="SetLevelAsync"/> converts the element at the cursor to <paramref name="level"/> now: the book is
    /// writable, no conflict is open for it (R26), the element has another level and the conversion is possible
    /// (<see cref="LevelBlocked"/>).
    /// </summary>
    public static bool CanSetLevel(AppState state, int level) =>
        state is { Session: { } session, CurrentBook: { Page.IsReadOnly: false } book }
        && !session.HasOpenConflict(book.Page.FilePath)
        && LevelTargetOf(state, book) is { } element
        && LevelAt(state) != level
        && ManuscriptEditor.LevelBlocked(book, element, level) is null;

    /// <summary>
    /// Converts the element at the cursor (<see cref="LevelAt"/>) to <paramref name="level"/> (spec 4), in the same order
    /// as <see cref="RunAsync"/>: the editor saves its text first, and text it could not save refuses the conversion; a
    /// read-only book or an open conflict refuses it too. A text block or detail becomes a heading
    /// (<see cref="ManuscriptEditor.ToHeading"/>), a heading another level (<see cref="ManuscriptEditor.SetHeadingLevel"/>),
    /// each saved with a <see cref="StructureUndo"/>; Text on a heading removes it (<see cref="ManuscriptEditor.RemoveHeading"/>,
    /// with its targeted undo). The heading's own level places a heading with an indentation warning by that level
    /// (<see cref="CanPlace"/>; Einordnen spec 2); on any other element the same level changes nothing, as do a level
    /// <see cref="LevelBlocked"/> refuses (shows <c>SectionCommandFailed</c>) and no element. A conversion that fails after it changed the page reads the page from the file
    /// again. The converted element is revealed and stays the active one (no jump in the history); the book view is
    /// taken from the vault again and <see cref="AppState.Notify"/> is raised.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the element was converted (or nothing changed) without remark.</returns>
    public static async Task<AdoptMessage?> SetLevelAsync(AppState state, int level, string undoDescription, ILogger logger)
    {
        Guid? reveal = null;
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null || LevelTargetOf(state, book) is not { } element
                || (LevelAt(state) == level && !IsMisplaced(book, element)))
            {
                return message;
            }

            if (element.Kind == ElementKind.Heading && level == 0)
            {
                (message, reveal) = RunStructure(session, book, element, SectionCommand.RemoveHeading, undoDescription, logger);
                return message;
            }

            var page = book.Page;
            (message, reveal) = RunStatus(session, book, () =>
            {
                try
                {
                    if (element.Kind != ElementKind.Heading)
                    {
                        return ManuscriptEditor.ToHeading(book, element.Key, level, session.Clock.Now);
                    }

                    ManuscriptEditor.SetHeadingLevel(book, element.Key, level);
                    return element.Key;
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException && page.IsDirty)
                {
                    // Not expected (the conversion validates first): the page is not left half converted.
                    PageReload.FromDisk(session, page);
                    throw;
                }
            }, undoDescription, logger);
            return message;
        }
        finally
        {
            // On success the book changed; after a failure the vault holds the page as it is on disk again.
            state.RefreshBook();
            if (reveal is { } key)
            {
                state.RevealElement(key);
            }

            state.Notify();
        }
    }

    /// <summary>
    /// Whether the level button of the heading's own level places the heading at the cursor (Einordnen spec 2, „Gleiche
    /// Ebene“): the book is writable, no conflict is open for it (R26), the element is a heading with an indentation
    /// warning (<see cref="Book.Warnings"/>) and its level is possible (<see cref="LevelBlocked"/>).
    /// </summary>
    public static bool CanPlace(AppState state) =>
        state is { Session: { } session, CurrentBook: { Page.IsReadOnly: false } book }
        && !session.HasOpenConflict(book.Page.FilePath)
        && LevelTargetOf(state, book) is { } element
        && IsMisplaced(book, element)
        && ManuscriptEditor.LevelBlocked(book, element, book.FindNode(element.Key)!.Level) is null;

    /// <summary>Whether <paramref name="element"/> is a heading <paramref name="book"/> warns about (its place does not match its level).</summary>
    private static bool IsMisplaced(Book book, BookElement element) =>
        element.Kind == ElementKind.Heading && book.Warnings.Any(warning => warning.BlockKey == element.Key);

    /// <summary>
    /// Why „Einrücken ⇥“ cannot move the element at the cursor (as for Delete, never the fallback element;
    /// <see cref="ManuscriptEditor.IndentBlocked"/>), for its tooltip: the resource key of the reason; <c>null</c> if it
    /// can, or without an element.
    /// </summary>
    public static string? IndentBlocked(AppState state) =>
        state.CurrentBook is { } book && LevelTargetOf(state, book) is { } element ? ManuscriptEditor.IndentBlocked(book, element) : null;

    /// <summary>As <see cref="IndentBlocked"/>, for „⇤ Ausrücken“ (<see cref="ManuscriptEditor.OutdentBlocked"/>).</summary>
    public static string? OutdentBlocked(AppState state) =>
        state.CurrentBook is { } book && LevelTargetOf(state, book) is { } element ? ManuscriptEditor.OutdentBlocked(book, element) : null;

    /// <summary>
    /// Whether <see cref="IndentAsync"/> moves the element at the cursor now: the book is writable, no conflict is open
    /// for it (R26) and <see cref="IndentBlocked"/> has no reason. A heading goes as Tab takes it
    /// (<see cref="CanRun"/> with <see cref="SectionCommand.Indent"/>).
    /// </summary>
    public static bool CanIndent(AppState state) => CanShift(state, 1);

    /// <summary>As <see cref="CanIndent"/>, for <see cref="OutdentAsync"/>.</summary>
    public static bool CanOutdent(AppState state) => CanShift(state, -1);

    private static bool CanShift(AppState state, int delta) =>
        state is { Session: { } session, CurrentBook: { Page.IsReadOnly: false } book }
        && !session.HasOpenConflict(book.Page.FilePath)
        && LevelTargetOf(state, book) is { } element
        && (element.Kind == ElementKind.Heading
            ? CanRun(state, delta > 0 ? SectionCommand.Indent : SectionCommand.Outdent)
            : ShiftBlocked(book, element, delta) is null);

    private static string? ShiftBlocked(Book book, BookElement element, int delta) =>
        delta > 0 ? ManuscriptEditor.IndentBlocked(book, element) : ManuscriptEditor.OutdentBlocked(book, element);

    /// <summary>
    /// „Einrücken ⇥“ and Tab on the element at the cursor (Einordnen spec 4): a heading goes one level deeper under the
    /// previous heading of its level (<see cref="RunAsync"/> with <see cref="SectionCommand.Indent"/>), a text block
    /// becomes the last sub-point of the text block before it (<see cref="ManuscriptEditor.IndentTextBlock"/>), a
    /// detail goes one step deeper in the editor (<paramref name="shiftDepth"/> with +1), which saves it the normal
    /// way. In the same order as <see cref="RunAsync"/>: the editor saves its text first, and text it could not save
    /// refuses the command; a read-only book or an open conflict refuses it too; an element
    /// <see cref="IndentBlocked"/> refuses does not change. The text block is saved with a <see cref="StructureUndo"/>
    /// (<paramref name="undoDescription"/>) and revealed at the cursor's offset; the book view is taken from the vault
    /// again and <see cref="AppState.Notify"/> is raised.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the element moved (or nothing changed) without remark.</returns>
    public static Task<AdoptMessage?> IndentAsync(AppState state, Func<int, Task> shiftDepth, string undoDescription, ILogger logger) =>
        ShiftAsync(state, 1, shiftDepth, undoDescription, logger);

    /// <summary>
    /// „⇤ Ausrücken“ and Shift+Tab on the element at the cursor (Einordnen spec 4), as <see cref="IndentAsync"/>: a
    /// heading goes one level higher and takes what followed it in its section along (<see cref="SectionCommand.Outdent"/>),
    /// a detail of level 1 becomes a text block of its own after its text block (<see cref="ManuscriptEditor.OutdentDetail"/>),
    /// a deeper detail goes one step higher in the editor (<paramref name="shiftDepth"/> with −1); a text block cannot.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the element moved (or nothing changed) without remark.</returns>
    public static Task<AdoptMessage?> OutdentAsync(AppState state, Func<int, Task> shiftDepth, string undoDescription, ILogger logger) =>
        ShiftAsync(state, -1, shiftDepth, undoDescription, logger);

    private static async Task<AdoptMessage?> ShiftAsync(
        AppState state, int delta, Func<int, Task> shiftDepth, string undoDescription, ILogger logger)
    {
        // A heading goes exactly as its shortcut takes it.
        if (state.CurrentBook is { } shown && LevelTargetOf(state, shown) is { Kind: ElementKind.Heading })
        {
            return await RunAsync(state, delta > 0 ? SectionCommand.Indent : SectionCommand.Outdent, undoDescription, logger);
        }

        Guid? reveal = null;
        var offset = state.Cursor?.Offset ?? 0;
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null || LevelTargetOf(state, book) is not { } element
                || ShiftBlocked(book, element, delta) is not null)
            {
                return message;
            }

            switch (element.Kind)
            {
                case ElementKind.Heading:
                    // The save made the cursor's block a heading the book did not know before (not expected).
                    (message, reveal) = RunStructure(
                        session, book, element, delta > 0 ? SectionCommand.Indent : SectionCommand.Outdent, undoDescription, logger);
                    return message;
                case ElementKind.TextBlock:
                    (message, reveal) = RunStatus(
                        session, book, () => ManuscriptEditor.IndentTextBlock(book, element.Key, session.Clock.Now), undoDescription, logger);
                    return message;
                default:
                    if (delta < 0 && BlockOf(book, element).Parent == BookElements.TextBlockOf(book, element)!.Block)
                    {
                        (message, reveal) = RunStatus(
                            session, book, () => ManuscriptEditor.OutdentDetail(book, element.Key, session.Clock.Now), undoDescription, logger);
                        return message;
                    }

                    // A detail moves within its text block: the editor shifts it and saves it like typed text.
                    await shiftDepth(delta);
                    return null;
            }
        }
        finally
        {
            // On success the book changed; after a failure the vault holds the page as it is on disk again.
            state.RefreshBook();
            if (reveal is { } key)
            {
                state.RevealElement(key, offset);
            }

            state.Notify();
        }
    }

    /// <summary>
    /// „Gliederung nach Ebenen ordnen“ (Einordnen spec 3): places every heading of the current book with an indentation
    /// warning by its own level (<see cref="ManuscriptEditor.NormalizeOutline"/>), in the same order as
    /// <see cref="RunAsync"/>: the editor saves its text first, and text it could not save refuses the command; a
    /// read-only book or an open conflict refuses it too. When the headings to place are no longer
    /// <paramref name="expected"/> (the preview's <see cref="ManuscriptEditor.MisplacedHeadings"/>; the save or another
    /// change came in between), nothing changes and <c>NormalizeOutlineStale</c> is shown. The page is saved with one
    /// <see cref="StructureUndo"/> (<paramref name="undoDescription"/>) for the whole command; the cursor stays; the book
    /// view is taken from the vault again and <see cref="AppState.Notify"/> is raised.
    /// </summary>
    /// <returns>The message to show (<c>null</c> without remark) and the number of headings placed.</returns>
    public static async Task<(AdoptMessage? Message, int Placed)> NormalizeOutlineAsync(
        AppState state, IReadOnlyList<Guid> expected, string undoDescription, ILogger logger)
    {
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null)
            {
                return (message, 0);
            }

            if (!ManuscriptEditor.MisplacedHeadings(book).SequenceEqual(expected))
            {
                return (new AdoptMessage("NormalizeOutlineStale", true), 0);
            }

            if (expected.Count == 0)
            {
                return (null, 0);
            }

            var placed = 0;
            (message, _) = RunStatus(session, book, () =>
            {
                placed = ManuscriptEditor.NormalizeOutline(book, session.Clock.Now);
                return null;
            }, undoDescription, logger);

            // A change by another program merged with it still brings the placed headings into the file.
            return (message, message is { IsError: true } ? 0 : placed);
        }
        finally
        {
            // On success the book changed; after a failure the vault holds the page as it is on disk again.
            state.RefreshBook();
            state.Notify();
        }
    }

    /// <summary>
    /// Whether the change history may restore into the current book now: it is writable and no conflict is open for it
    /// (R26).
    /// </summary>
    public static bool CanRestore(AppState state) => RestoreBlocked(state) is null && state.Session is not null && state.CurrentBook is not null;

    /// <summary>Why the history cannot restore (for the tooltip): the resource key of the reason; <c>null</c> if it can, or without a book.</summary>
    public static string? RestoreBlocked(AppState state) =>
        state is not { Session: { } session, CurrentBook: { } book } ? null
        : book.Page.IsReadOnly ? "EditorReadOnly"
        : session.HasOpenConflict(book.Page.FilePath) ? "EditorConflict"
        : null;

    /// <summary>
    /// Replaces the text and the sub-points of the text block <paramref name="blockId"/> (its <c>id::</c>) by the
    /// <paramref name="version"/> of the change history (spec 6), in the same order as <see cref="NormalizeOutlineAsync"/>:
    /// the editor saves its text first, and text it could not save refuses the command; a read-only book or an open
    /// conflict refuses it too, as does one for the page of a note that is a source of a linked sub-point. The current stand
    /// is stored as a version first (<see cref="BlockHistoryTracker.SaveBeforeRestore"/>). Status, sources and properties of
    /// the block stay (<see cref="ManuscriptEditor.RestoreText"/>). The page is saved with one <see cref="StructureUndo"/>
    /// (<paramref name="undoDescription"/>) that also puts back the usage of a linked sub-point that went
    /// (<see cref="RestoreUndo"/>). A version with the text the block has already changes nothing.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the version was restored (or nothing changed) without remark.</returns>
    public static async Task<AdoptMessage?> RestoreVersionAsync(
        AppState state, Guid blockId, HistoryVersion version, string undoDescription, ILogger logger)
    {
        Guid? reveal = null;
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null)
            {
                return message;
            }

            if (book.FindTextBlockById(blockId) is not { } text)
            {
                return new AdoptMessage("SectionCommandFailed", true);
            }

            if (BlockStand.Of(text).SameText(version.Stand))
            {
                return null;
            }

            var notePages = NotePagesOf(session, text.Block.Children.SelectMany(SourceValue.LinkedBlocksIn).SelectMany(linked => linked.Sources));
            if (notePages.Any(session.HasOpenConflict))
            {
                return new AdoptMessage("EditorConflict", true);
            }

            session.HistoryTracker.SaveBeforeRestore(blockId, book.LinkName);
            IReadOnlyList<SyncEffect> effects = [];
            (message, reveal) = RunStatus(session, book, () =>
            {
                var result = ManuscriptEditor.RestoreText(
                    book, text.Key, version.Stand.Text, [.. version.Stand.Paragraphs.Select(p => (p.Text, p.Depth, p.Status))],
                    session.Vault, session.Clock.Now);
                effects = result.Effects;
                return text.Key;
            }, undoDescription, logger, undo => new RestoreUndo(undo, session, book.LinkName, effects));
            if (message is null)
            {
                ApplyNoteEffects(state, session, book, effects, notePages, logger);
            }

            return message;
        }
        finally
        {
            // On success the book changed; after a failure the vault holds the page as it is on disk again.
            state.RefreshBook();
            if (reveal is { } key)
            {
                state.RevealElement(key);
            }

            state.Notify();
        }
    }

    /// <summary>
    /// Puts a deleted text block of the change history back (spec 5), in the same order as <see cref="NormalizeOutlineAsync"/>
    /// (and refused in the same cases): behind its former predecessor (by its <c>id::</c>, else by its text), else at the
    /// end of its former section, else at the end of the book, before the appendix
    /// (<see cref="ManuscriptEditor.RestoreTextBlock"/>). It keeps its <c>id::</c>, so its history goes on and it leaves
    /// the list of deleted blocks. Its sources and those of its sub-points come back as far as the notes still exist, and
    /// those notes gain the usage again. The page is saved with one <see cref="StructureUndo"/>
    /// (<paramref name="undoDescription"/>) that also takes the added usages back (<see cref="RestoreUndo"/>). A block of another book than the current
    /// one is refused.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the block was restored without remark.</returns>
    public static async Task<AdoptMessage?> RestoreDeletedAsync(
        AppState state, DeletedBlock deleted, string undoDescription, ILogger logger)
    {
        Guid? reveal = null;
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null)
            {
                return message;
            }

            if (!string.Equals(book.LinkName, deleted.Book, StringComparison.OrdinalIgnoreCase)
                || book.Page.AllBlocks().Any(block => block.Id == deleted.BlockId))
            {
                return new AdoptMessage("SectionCommandFailed", true);
            }

            var sources = LivingNotes(session, deleted.Stand.Sources);
            var paragraphs = RestoredParagraphs(session, deleted);
            List<BlockSplit> usages =
            [
                .. paragraphs.Where(p => p.Id is not null).Select(p => new BlockSplit(p.Id!.Value, p.Sources ?? []))
                    .Prepend(new BlockSplit(deleted.BlockId, sources))
                    .Where(usage => usage.Sources.Count > 0),
            ];
            var notePages = NotePagesOf(session, usages.SelectMany(usage => usage.Sources));
            if (notePages.Any(session.HasOpenConflict))
            {
                return new AdoptMessage("EditorConflict", true);
            }

            (message, reveal) = RunStatus(session, book, () => ManuscriptEditor.RestoreTextBlock(
                book, deleted.BlockId, deleted.AfterBlockId, deleted.SectionPath, deleted.Stand.Text,
                paragraphs, deleted.Stand.Status, sources, session.Clock.Now, deleted.AfterText), undoDescription, logger,
                undo => new RestoreUndo(undo, session, book.LinkName, usages));
            if (message is null)
            {
                ApplyNoteEffects(state, session, book, usages, notePages, logger);
            }

            return message;
        }
        finally
        {
            // On success the book changed; after a failure the vault holds the page as it is on disk again.
            state.RefreshBook();
            if (reveal is { } key)
            {
                state.RevealElement(key);
            }

            state.Notify();
        }
    }

    /// <summary>The distinct <paramref name="sources"/> that still exist in the vault.</summary>
    private static List<Guid> LivingNotes(VaultSession session, IEnumerable<Guid> sources) =>
        [.. sources.Distinct().Where(id => session.Vault.FindBlockById(id) is not null)];

    /// <summary>
    /// The sub-points of a deleted block for putting it back. A sub-point keeps its <c>id::</c> unless a block in the vault
    /// has that id by now; without an id it can have no sources, since a usage names the block by its id.
    /// </summary>
    private static List<RestoredParagraph> RestoredParagraphs(VaultSession session, DeletedBlock deleted)
    {
        var used = new HashSet<Guid> { deleted.BlockId };
        var result = new List<RestoredParagraph>();
        foreach (var point in deleted.Stand.Paragraphs)
        {
            var free = point.Id is { } id && used.Add(id) && session.Vault.FindBlockById(id) is null;
            result.Add(free
                ? new RestoredParagraph(point.Text, point.Depth, point.Status, point.Id, LivingNotes(session, point.Sources ?? []))
                : new RestoredParagraph(point.Text, point.Depth, point.Status));
        }

        return result;
    }

    /// <summary>
    /// Passes the effects of a saved restore to the notes (as <see cref="BookTextSaver"/> does after saving) and updates the
    /// search index for the notes whose usage changed. A removed sub-point loses its usage without an undo action of the
    /// link service (it would clash with the <see cref="StructureUndo"/> the restore pushed). The book is saved: a failure
    /// is logged, the link check repairs the notes.
    /// </summary>
    private static void ApplyNoteEffects(
        AppState state, VaultSession session, Book book, IReadOnlyList<SyncEffect> effects, IReadOnlyList<string> notePages, ILogger logger)
    {
        if (effects.Count == 0)
        {
            return;
        }

        try
        {
            session.Links.ApplySyncEffects(
                book, [.. effects.Select(effect => effect is BlockDeleted deleted ? new BlockDeleted(deleted.BookBlockId, deleted.Sources) : effect)]);
            session.Links.RetryPending();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Updating the notes after restoring in {Path} failed", book.Page.FilePath);
        }

        var paths = notePages.Concat(NotePagesOf(session, effects.OfType<BlockSplit>().SelectMany(split => split.Sources))).Distinct();
        foreach (var path in paths)
        {
            try
            {
                session.Search.UpdatePage(session.Notes, path);
            }
            catch (Exception ex)
            {
                // A stale index (an aid, rebuilt on opening) must not hide that the notes were updated.
                logger.LogWarning(ex, "Updating the search index for {Path} failed", path);
            }
        }

        state.NotifyNotesChanged();
    }

    /// <summary>
    /// <see cref="SectionCommand.JoinPrevious"/> on the text block at the cursor: after the editor saved its text, it is
    /// merged with the text block before it (<see cref="PreviousToJoin"/>) as „Zusammenfügen“ merges a group of two
    /// (<see cref="Merge"/>); nothing happens when that does not apply (any more).
    /// </summary>
    /// <returns>
    /// The message; the remaining block to reveal (none if nothing was merged) and the offset there where the joined
    /// text starts, as the editor shows it.
    /// </returns>
    private static async Task<(AdoptMessage? Message, Guid? Reveal, int Offset)> TryJoinPreviousAsync(AppState state, ILogger logger)
    {
        var (message, session, book) = await PrepareAsync(state, logger);
        if (session is null || book is null
            || TargetOf(state, book, SectionCommand.JoinPrevious) is not { } element
            || !Fits(book, element, SectionCommand.JoinPrevious))
        {
            return (message, null, 0);
        }

        var previous = PreviousToJoin(book, element)!;
        // The texts are joined by a blank line (two line breaks in the editor); a blank first text is left out.
        var seam = string.IsNullOrWhiteSpace(previous.Block.Content) ? 0 : ManuscriptEditor.ShownLength(book, previous.Key) + 2;
        var (merged, reveal) = Merge(session, book, [[previous.Key, element.Key]], logger);
        return (merged, reveal, reveal is null ? 0 : seam);
    }

    /// <summary>
    /// The text block <see cref="SectionCommand.JoinPrevious"/> joins the text block <paramref name="element"/> with:
    /// the one right before it among its heading's own text blocks (no heading in between); <c>null</c> if there is
    /// none, if <paramref name="element"/> is no text block, or if either of the two is an image block or has an
    /// excluded status (<see cref="BlockStatuses.IsExcluded"/>).
    /// </summary>
    private static TextBlock? PreviousToJoin(Book book, BookElement element)
    {
        if (element.Kind != ElementKind.TextBlock || book.FindTextBlock(element.Key) is not { } textBlock)
        {
            return null;
        }

        var items = textBlock.Section.Items;
        var index = items.ToList().IndexOf(textBlock);
        return index > 0 && items[index - 1] is TextBlock previous && Joinable(previous) && Joinable(textBlock) ? previous : null;

        static bool Joinable(TextBlock block) => !BlockStatuses.IsExcluded(block.Status) && !IsImageBlock(block.Text);
    }

    /// <summary>Whether <paramref name="text"/> has images and nothing else.</summary>
    private static bool IsImageBlock(string text)
    {
        var images = BlockImages.Find(text);
        if (images.Count == 0)
        {
            return false;
        }

        var rest = text;
        foreach (var image in images.Reverse())
        {
            rest = rest.Remove(image.Start, image.Length);
        }

        return string.IsNullOrWhiteSpace(rest);
    }

    private static async Task<(AdoptMessage? Message, Guid? Reveal)> TryRunAsync(
        AppState state, SectionCommand command, string undoDescription, ILogger logger)
    {
        // Merge and Wrap act on the range the user sees now; the save may change it (e.g. make the cursor's detail known).
        var onRange = command is SectionCommand.Merge or SectionCommand.Wrap;
        var range = onRange ? HeadOf(state.CurrentRange) : null;
        var (message, session, book) = await PrepareAsync(state, logger);
        if (session is null || book is null)
        {
            return (message, null);
        }

        if (!Applies(state, book, command))
        {
            return (null, null);
        }

        if (onRange && !Nullable.Equals(range, HeadOf(RangeOf(state, book))))
        {
            // The same level now marks another range than the one the command was given for: nothing changes.
            return (null, null);
        }

        if (command == SectionCommand.Merge)
        {
            var merged = RangeOf(state, book)!;
            return merged.MergeGroups.Count > 0
                ? Merge(session, book, merged.MergeGroups, logger)
                : MergeDetails(session, book, merged.Head!, logger);
        }

        // Wrap acts on the head of the range, every other command on its target element.
        var element = command == SectionCommand.Wrap ? RangeOf(state, book)!.Head! : TargetOf(state, book, command)!;
        if (command == SectionCommand.ToggleRemark)
        {
            var toggled = BlockStatuses.Of(BlockOf(book, element)) == BlockStatus.Remark ? BlockStatus.Draft : BlockStatus.Remark;
            return RunStatus(session, book, () =>
            {
                ManuscriptEditor.SetStatus(book, element, toggled, session.Clock.Now);
                return null;
            }, undoDescription, logger);
        }

        if (command == SectionCommand.AddRemark)
        {
            return RunStatus(session, book, () => ManuscriptEditor.AddRemark(book, element, session.Clock.Now), undoDescription, logger);
        }

        if (command != SectionCommand.Delete)
        {
            return RunStructure(session, book, element, command, undoDescription, logger);
        }

        // The notes whose usages a delete removes are written directly by the link service (R26).
        var linked = SourceValue.LinkedBlocksIn(BlockOf(book, element)).ToList();
        var notePages = NotePagesOf(session, linked.SelectMany(block => block.Sources));
        if (notePages.Any(session.HasOpenConflict))
        {
            return (new AdoptMessage("EditorConflict", true), null);
        }

        return element.Kind != ElementKind.Detail || linked.Count > 0
            ? (Delete(session, book, element, notePages, logger), null)
            : RunStructure(session, book, element, command, undoDescription, logger);
    }

    /// <summary>
    /// Moves whole text blocks with their details to <paramref name="position"/> (<see cref="ManuscriptEditor.MoveTextBlocks"/>),
    /// dragged into the other half of the split view: in the same order as <see cref="RunAsync"/> every editor saves its
    /// text first, and text one could not save refuses the move; a read-only book or an open conflict refuses it too.
    /// Ids, sources and dates stay, so the notes are not touched. The page is saved with an undo action
    /// (<paramref name="undoDescription"/>) that is refused once the page changed after the move. A refused position or
    /// block shows <c>SectionCommandFailed</c>; a move to where the blocks are changes nothing. Whatever happens, the
    /// book view is taken from the vault again (both halves show the new state), the first moved block is revealed and
    /// <see cref="AppState.Notify"/> is raised.
    /// </summary>
    /// <returns>The message to show, or <c>null</c> if the blocks were moved (or nothing changed) without remark.</returns>
    /// <param name="position">The place, chosen in the book as it is after the editors saved.</param>
    public static async Task<AdoptMessage?> MoveTextBlocksAsync(
        AppState state, IReadOnlyList<Guid> textBlockKeys, Func<Book, InsertPosition> position, string undoDescription, ILogger logger)
    {
        Guid? reveal = null;
        try
        {
            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null)
            {
                return message;
            }

            var page = book.Page;
            var before = PageStructureSnapshot.Capture(page);
            try
            {
                if (!ManuscriptEditor.MoveTextBlocks(book, textBlockKeys, position(book)))
                {
                    return null;
                }
            }
            catch (ArgumentException ex)
            {
                // Refused before anything changed.
                logger.LogWarning(ex, "Moving text blocks was refused");
                return new AdoptMessage("SectionCommandFailed", true);
            }

            if (!session.TrySave(page, out var error))
            {
                return SaveFailed(session, page, error);
            }

            session.Undo.Push(new StructureUndo(undoDescription, session, page.FilePath, before, PageStructureSnapshot.Capture(page)));
            reveal = textBlockKeys[0];
            return null;
        }
        finally
        {
            state.RefreshBook();
            if (reveal is { } key)
            {
                state.RevealElement(key);
            }

            state.Notify();
        }
    }

    /// <summary>
    /// Moves the head of the marked range (<see cref="AppState.MovableRangeHead"/>) with everything below it to
    /// <paramref name="drop"/> (Markierung verschieben, spec 5): a heading with its section and its read tail
    /// (<see cref="OutlineEditor.MoveSectionAfter"/> in an editor, <see cref="OutlineEditor.MoveSection"/> on an outline),
    /// a text block with its details (<see cref="ManuscriptEditor.MoveTextBlocks"/>), a detail with its deeper details
    /// (<see cref="ManuscriptEditor.MoveDetail"/>; onto a heading it becomes a text block). A text block or detail
    /// dropped before a heading or at the end of an outline does nothing (<see cref="HasRangeTarget"/>). In the same order as
    /// <see cref="MoveTextBlocksAsync"/>: every editor saves its text first, text one could not save refuses the move,
    /// a read-only book or an open conflict refuses it too, and a failed save shows its message. A section that would
    /// get a heading deeper than level 6 shows <c>MoveRangeTooDeep</c>; a section's target inside the section itself or
    /// in the appendix shows <c>OutlineMoveInvalid</c>; any refusal of a text block or a detail, and a head or a drop
    /// element that is no longer in the book, shows <c>MoveRangeInvalid</c>; nothing changes then. The move is computed
    /// on the book as it is at the drop: a change by another program since the drag started is no refusal as long as
    /// the head is the same kind of element and the drop element is still there. A drop at the place the range already
    /// has changes nothing (also on a page that held unsaved changes before). The page is saved with one <see cref="StructureUndo"/>
    /// (<paramref name="undoDescription"/>), which restores the file byte for byte (also the dates a detail made a text
    /// block got). Whatever happens, the book view is taken from the vault again; after a move the head is revealed in
    /// the active view (the caller makes the view it was dropped in active first) and is the current element with range
    /// level 0; <see cref="AppState.Notify"/> is raised.
    /// </summary>
    /// <param name="head">The head of the dragged range, as the book had it when the drag started.</param>
    /// <returns>The message to show, or <c>null</c> if the range was moved (or nothing changed) without remark.</returns>
    public static async Task<AdoptMessage?> MoveRangeAsync(
        AppState state, BookElement head, RangeDrop drop, string undoDescription, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(drop);
        Guid? reveal = null;
        try
        {
            if (!HasRangeTarget(head.Kind, drop))
            {
                return null;
            }

            var (message, session, book) = await PrepareAsync(state, logger);
            if (session is null || book is null)
            {
                return message;
            }

            // The move is computed on the book as it is now (a change by another program merged in since the drag
            // started included); refused only when the head is gone or another kind of element, or the drop element gone.
            var gone = new AdoptMessage(MoveRangeInvalid, true);
            var invalid = head.Kind == ElementKind.Heading ? new AdoptMessage(OutlineMoveInvalid, true) : gone;
            if (BookElements.Find(book, head.Key) != head)
            {
                return gone;
            }

            var (move, refusal) = head.Kind switch
            {
                ElementKind.Heading => SectionMove(book, head.Key, drop),
                ElementKind.TextBlock => TextBlockMove(book, head.Key, drop),
                _ => DetailMove(book, head.Key, drop, session.Clock.Now),
            };
            if (move is null)
            {
                return refusal is null ? null : new AdoptMessage(refusal, true);
            }

            var page = book.Page;
            var before = PageStructureSnapshot.Capture(page);
            try
            {
                if (!move())
                {
                    return null;
                }
            }
            catch (ArgumentOutOfRangeException ex)
            {
                // Not expected: the index is computed from the book.
                logger.LogWarning(ex, "Moving the range was refused");
                return invalid;
            }
            catch (ArgumentException ex) when (head.Kind == ElementKind.Heading)
            {
                // Every other refusal of a section move (unknown or appendix target, a target inside the section) was
                // checked before; what the core still refuses is a heading deeper than level 6.
                logger.LogInformation(ex, "Moving the section was refused");
                return new AdoptMessage("MoveRangeTooDeep", true);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // Refused before anything changed.
                logger.LogWarning(ex, "Moving the range was refused");
                return invalid;
            }

            if (!session.TrySave(page, out var error))
            {
                return SaveFailed(session, page, error);
            }

            session.Undo.Push(new StructureUndo(undoDescription, session, page.FilePath, before, PageStructureSnapshot.Capture(page)));
            reveal = head.Key;
            return null;
        }
        finally
        {
            state.RefreshBook();
            if (reveal is { } key)
            {
                state.RevealElement(key);
            }

            state.Notify();
        }
    }

    /// <summary>The refusal of an action on a repetition whose block is gone.</summary>
    private static readonly AdoptMessage RepetitionGone = new("RepetitionGone", true);

    /// <summary>The refusal of a heading's move: a target in its own section or in the appendix.</summary>
    private const string OutlineMoveInvalid = "OutlineMoveInvalid";

    /// <summary>The refusal of a text block's or a detail's move, and of a head or a drop element that is gone.</summary>
    private const string MoveRangeInvalid = "MoveRangeInvalid";

    /// <summary>
    /// Whether <paramref name="drop"/> is a target for a dragged range whose head is of <paramref name="headKind"/>: a text
    /// block or a detail has none before a heading or at the end of an outline, where its drop does nothing.
    /// </summary>
    public static bool HasRangeTarget(ElementKind headKind, RangeDrop drop) =>
        headKind == ElementKind.Heading || drop is not (RangeDrop.BeforeSection or RangeDrop.AtEnd);

    /// <summary>
    /// The move of the section <paramref name="key"/> to <paramref name="drop"/>, or why there is none: <c>null</c> for a
    /// drop in front of itself (its own place), <c>MoveRangeInvalid</c> for a drop element or target that is gone,
    /// <c>OutlineMoveInvalid</c> for a target in the appendix or inside the section (<see cref="IsInOwnSection"/>). In an
    /// editor the target is the section the book reads the drop element in (<see cref="OutlineEditor.ReadSectionOf"/>):
    /// a text block on a heading's indentation after it belongs to that heading. What the core refuses after these
    /// checks is the level limit.
    /// </summary>
    private static (Func<bool>? Move, string? Refusal) SectionMove(Book book, Guid key, RangeDrop drop)
    {
        switch (drop)
        {
            case RangeDrop.InEditor { ElementKey: var elementKey }:
            {
                // The section the drop lies in; a heading is its own section, above the first element the prologue.
                var anchor = Guid.Empty;
                if (elementKey is { } elementAt)
                {
                    if (BookElements.Find(book, elementAt) is null)
                    {
                        return (null, MoveRangeInvalid);
                    }

                    anchor = OutlineEditor.ReadSectionOf(book, elementAt);
                }

                return anchor != Guid.Empty && IsInOwnSection(book, key, anchor)
                    ? (null, OutlineMoveInvalid)
                    : (() => Changes(book, () => OutlineEditor.MoveSectionAfter(book, key, anchor)), null);
            }

            case RangeDrop.OnSection { SectionKey: var sectionKey }:
            {
                if (book.FindNode(sectionKey) is null)
                {
                    return (null, MoveRangeInvalid);
                }

                if (!IsTextSection(book, sectionKey) || (sectionKey != Guid.Empty && IsInOwnSection(book, key, sectionKey)))
                {
                    return (null, OutlineMoveInvalid);
                }

                var last = book.FindNode(sectionKey)!.Children.Count(child => child.Key != key);
                return (() => Changes(book, () => OutlineEditor.MoveSection(book, key, sectionKey, last)), null);
            }

            case RangeDrop.BeforeSection { SectionKey: var sectionKey }:
            {
                if (sectionKey == key)
                {
                    return (null, null);
                }

                if (sectionKey != Guid.Empty && book.FindNode(sectionKey) is null)
                {
                    return (null, MoveRangeInvalid);
                }

                if (sectionKey == Guid.Empty || !IsTextSection(book, sectionKey) || IsInOwnSection(book, key, sectionKey))
                {
                    return (null, OutlineMoveInvalid);
                }

                var parent = book.FindNode(sectionKey)!.Parent!;
                if (parent.Block is not null && IsInOwnSection(book, key, parent.Key))
                {
                    return (null, OutlineMoveInvalid);
                }

                var index = parent.Children.Where(child => child.Key != key).ToList().FindIndex(child => child.Key == sectionKey);
                return (() => Changes(book, () => OutlineEditor.MoveSection(book, key, parent.Key, index)), null);
            }

            default:
            {
                // The end of the outline: the last top-level section (the core keeps it before the appendix).
                var last = book.Root.Children.Count(child => child.Key != key);
                return (() => Changes(book, () => OutlineEditor.MoveSection(book, key, Guid.Empty, last)), null);
            }
        }
    }

    /// <summary>
    /// The move of the text block <paramref name="key"/> to <paramref name="drop"/>: on a heading in an editor the first
    /// text block of its section, on a text block or one of its details after that whole text block, above the first
    /// element the first of the prologue; on an outline's heading the end of its text (as the outline moves dragged
    /// text blocks). An element no longer in the book refuses it.
    /// </summary>
    private static (Func<bool>? Move, string? Refusal) TextBlockMove(Book book, Guid key, RangeDrop drop)
    {
        InsertPosition? position = drop switch
        {
            RangeDrop.InEditor { ElementKey: null } => new InsertPosition.SectionStart(Guid.Empty),
            RangeDrop.InEditor { ElementKey: { } at } => BookElements.Find(book, at) switch
            {
                null => null,
                { Kind: ElementKind.Heading } => new InsertPosition.SectionStart(at),
                var element => new InsertPosition.After(BookElements.TextBlockOf(book, element)!.Key),
            },
            RangeDrop.OnSection { SectionKey: var sectionKey } => new InsertPosition.SectionEnd(sectionKey),
            _ => null,
        };
        return position is null
            ? (null, MoveRangeInvalid)
            : (() => ManuscriptEditor.MoveTextBlocks(book, [key], position), null);
    }

    /// <summary>
    /// The move of the detail <paramref name="key"/> to <paramref name="drop"/> (spec 5.3): on a heading in an editor
    /// the first text block of its section, on a text block its first sub-point, on a detail after it at its depth,
    /// above the first element the first text block of the prologue; on an outline's heading its last text block.
    /// </summary>
    private static (Func<bool>? Move, string? Refusal) DetailMove(Book book, Guid key, RangeDrop drop, DateTimeOffset now)
    {
        DetailTarget? target = drop switch
        {
            RangeDrop.InEditor { ElementKey: null } => new DetailTarget.SectionStart(Guid.Empty),
            RangeDrop.InEditor { ElementKey: { } at } => BookElements.Find(book, at)?.Kind switch
            {
                null => null,
                ElementKind.Heading => new DetailTarget.SectionStart(at),
                ElementKind.TextBlock => new DetailTarget.FirstOf(at),
                _ => new DetailTarget.After(at),
            },
            RangeDrop.OnSection { SectionKey: var sectionKey } => new DetailTarget.SectionEnd(sectionKey),
            _ => null,
        };
        return target is null
            ? (null, MoveRangeInvalid)
            : (() => ManuscriptEditor.MoveDetail(book, key, target, now), null);
    }

    /// <summary>
    /// Runs a section move, which reports no change itself: whether it changed the page (compared with the page before
    /// it, so a page that held a change before is no reason to save).
    /// </summary>
    private static bool Changes(Book book, Action move)
    {
        var before = PageStructureSnapshot.Capture(book.Page);
        move();
        return !before.Matches(book.Page);
    }

    /// <summary>Whether <paramref name="sectionKey"/> is a section of the book's text (the root included), not of the appendix.</summary>
    private static bool IsTextSection(Book book, Guid sectionKey) =>
        sectionKey == Guid.Empty || sectionKey == book.Root.Key || BookElements.Find(book, sectionKey) is { Kind: ElementKind.Heading };

    /// <summary>
    /// Whether the heading <paramref name="sectionKey"/> is the section <paramref name="headKey"/> itself, lies below it
    /// or in its read tail (<see cref="OutlineEditor.ReadTail"/>), or below a tail block: the targets the core refuses
    /// as part of the moved section. For a drop in an editor <paramref name="sectionKey"/> is the section the book reads
    /// the drop element in (<see cref="OutlineEditor.ReadSectionOf"/>), so a text block of the section's own tail is
    /// part of it as well.
    /// </summary>
    private static bool IsInOwnSection(Book book, Guid headKey, Guid sectionKey)
    {
        var tail = OutlineEditor.ReadTail(book, headKey);
        for (var block = book.FindNode(sectionKey)?.Block; block is not null; block = block.Parent)
        {
            if (block.Key == headKey || tail.Contains(block))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// What every command does before it changes anything: the editor saves its text (text it could not save refuses
    /// the command), then the book is taken from the vault and checked for being writable and free of an open conflict
    /// (R26).
    /// </summary>
    /// <returns>
    /// The session and the book to change; or, when the command may not run, no book and the message to show
    /// (<c>null</c> when there is simply no book).
    /// </returns>
    internal static async Task<(AdoptMessage? Message, VaultSession? Session, Book? Book)> PrepareAsync(AppState state, ILogger logger)
    {
        try
        {
            if (state.FlushEditor is { } flush)
            {
                await flush();
            }
        }
        catch (Exception ex)
        {
            // The editor's text may not be saved, so the page is not changed behind it.
            logger.LogError(ex, "Saving the editor before a structure command failed");
            return (new AdoptMessage("SectionCommandUnsaved", true), null, null);
        }

        return Prepare(state);
    }

    /// <summary>
    /// The part of <see cref="PrepareAsync"/> after the editor was flushed: text it could not save refuses the command,
    /// then the book is taken from the vault and checked for being writable and free of an open conflict (R26).
    /// </summary>
    internal static (AdoptMessage? Message, VaultSession? Session, Book? Book) Prepare(AppState state)
    {
        if (state.HasUnsavedEditorText?.Invoke() == true)
        {
            return (new AdoptMessage("SectionCommandUnsaved", true), null, null);
        }

        // The flush may have saved the page or changed the state, so everything is read after it, the book from the vault.
        if (state.Session is not { } session || state.CurrentBook is not { } current
            || session.Vault.FindBook(current.LinkName) is not { } book)
        {
            return (null, null, null);
        }

        if (book.Page.IsReadOnly)
        {
            return (new AdoptMessage("EditorReadOnly", true), null, null);
        }

        return session.HasOpenConflict(book.Page.FilePath)
            ? (new AdoptMessage("EditorConflict", true), null, null)
            : (null, session, book);
    }

    /// <summary>
    /// Whether <paramref name="command"/> applies in <paramref name="book"/> now: Merge and Wrap to the marked range
    /// (<see cref="RangeOf"/>), every other command to its target element (<see cref="TargetOf"/>, <see cref="Fits"/>).
    /// </summary>
    private static bool Applies(AppState state, Book book, SectionCommand command) => command switch
    {
        SectionCommand.Merge => RangeOf(state, book) is { MergeGroups.Count: > 0 } or { MergesDetails: true },
        SectionCommand.Wrap => RangeOf(state, book) is { Head: { } head } && ManuscriptEditor.CanWrap(book, head),
        _ => TargetOf(state, book, command) is { } element && Fits(book, element, command)
             && !(command is SectionCommand.Delete or SectionCommand.Indent or SectionCommand.Outdent
                  && state.RangeLevel < 0 && HasSubElements(book, element)),
    };

    /// <summary>
    /// Whether <paramref name="element"/> (in <paramref name="book"/>) has sub-elements the range of level −1 does not
    /// mark, but Delete, Indent and Outdent would take along: sub-headings of a heading, details of a text block,
    /// deeper details of a detail.
    /// </summary>
    private static bool HasSubElements(Book book, BookElement element) => element.Kind == ElementKind.Heading
        ? book.FindNode(element.Key)!.Children.Any()
        : BlockOf(book, element).Children.Count > 0;

    /// <summary>The head and the level of <paramref name="range"/>, to tell whether it is still the same range; <c>null</c> without one.</summary>
    private static (Guid? Head, int Level)? HeadOf(RangeInfo? range) => range is null ? null : (range.Head?.Key, range.Level);

    /// <summary>
    /// The marked range in <paramref name="book"/>, as <see cref="AppState.CurrentRange"/> has it: the range of
    /// <see cref="AppState.RangeLevel"/> around <see cref="AppState.CurrentElement"/>; <c>null</c> if the book does not
    /// have that element.
    /// </summary>
    private static RangeInfo? RangeOf(AppState state, Book book) =>
        state.CurrentElement is { } element && BookElements.Find(book, element.Key) == element
            ? BookRanges.Of(book, element, state.RangeLevel)
            : null;

    /// <summary>The distinct files of the pages holding the notes with the block ids <paramref name="noteIds"/>.</summary>
    private static List<string> NotePagesOf(VaultSession session, IEnumerable<Guid> noteIds) =>
        [.. noteIds.Distinct().Select(id => session.Vault.FindBlockById(id)?.Page.FilePath).OfType<string>().Distinct()];

    /// <summary>
    /// The element <paramref name="command"/> acts on: <see cref="AppState.CurrentElement"/>, but for Delete and
    /// ToggleRemark only the element with the cursor's own key in <paramref name="book"/>, never the fallback (a text
    /// block or a whole section the user may not see as the cursor's place); <c>null</c> if there is none.
    /// </summary>
    private static BookElement? TargetOf(AppState state, Book book, SectionCommand command) =>
        command is not (SectionCommand.Delete or SectionCommand.ToggleRemark or SectionCommand.Split or SectionCommand.JoinPrevious)
            ? state.CurrentElement
        : state.Cursor is { } cursor ? BookElements.Find(book, cursor.Key)
        : null;

    /// <summary>
    /// The text block or detail whose status the status selection shows and <see cref="SetStatusAsync"/> changes: the
    /// element with the cursor's own key in <paramref name="book"/> (as for Delete); <c>null</c> on a heading or
    /// without one.
    /// </summary>
    private static BookElement? StatusTargetOf(AppState state, Book book) =>
        TargetOf(state, book, SectionCommand.ToggleRemark) is { Kind: not ElementKind.Heading } element ? element : null;

    /// <summary>
    /// The element the level buttons convert: the element with the cursor's own key in <paramref name="book"/> (as for
    /// Delete); <c>null</c> without one.
    /// </summary>
    private static BookElement? LevelTargetOf(AppState state, Book book) => TargetOf(state, book, SectionCommand.Delete);

    /// <summary>Whether <paramref name="command"/> fits <paramref name="element"/>, which must be in <paramref name="book"/>.</summary>
    private static bool Fits(Book book, BookElement element, SectionCommand command) =>
        BookElements.Find(book, element.Key) == element
        && command switch
        {
            SectionCommand.InsertAfter or SectionCommand.Delete => true,
            SectionCommand.InsertChild => ManuscriptEditor.CanInsertChild(book, element),
            SectionCommand.Indent => element.Kind == ElementKind.Heading && ManuscriptEditor.CanIndent(book, element.Key),
            SectionCommand.Outdent => element.Kind == ElementKind.Heading && ManuscriptEditor.CanOutdent(book, element.Key),
            SectionCommand.RemoveHeading => element.Kind == ElementKind.Heading,
            SectionCommand.ToggleRemark or SectionCommand.AddRemark or SectionCommand.Split or SectionCommand.InsertHeadingAfter =>
                element.Kind != ElementKind.Heading,
            SectionCommand.InsertSubheadingAfter => element.Kind != ElementKind.Heading
                && BookElements.TextBlockOf(book, element)?.Section.Level < OutlineEditor.MaxLevel,
            SectionCommand.JoinPrevious => PreviousToJoin(book, element) is not null,
            _ => false,
        };

    /// <summary>The block of <paramref name="element"/>, which must be in <paramref name="book"/>.</summary>
    private static Block BlockOf(Book book, BookElement element) => element.Kind switch
    {
        ElementKind.Heading => book.FindNode(element.Key)!.Block!,
        ElementKind.TextBlock => book.FindTextBlock(element.Key)!.Block,
        _ => BookElements.TextBlockOf(book, element)!.Paragraphs.First(p => p.Block.Key == element.Key).Block,
    };

    /// <summary>
    /// Runs a <see cref="ManuscriptEditor"/> command on the page, saves it and pushes its undo action (for removing a
    /// heading the targeted <see cref="RemoveHeadingUndo"/>, for Wrap on the range head <paramref name="element"/> the
    /// targeted <see cref="WrapUndo"/>, otherwise <see cref="StructureUndo"/>). If saving fails
    /// for another reason than a change by another program or a conflict (both handled by the session), the page is
    /// read from the file again.
    /// </summary>
    /// <returns>The message, and the element to reveal (none after deleting a detail).</returns>
    private static (AdoptMessage? Message, Guid? Reveal) RunStructure(
        VaultSession session, Book book, BookElement element, SectionCommand command, string undoDescription, ILogger logger)
    {
        var page = book.Page;
        var before = PageStructureSnapshot.Capture(page);
        RemovedHeading? removed = null;
        WrappedSection? wrapped = null;
        Guid? reveal = null;
        try
        {
            switch (command)
            {
                case SectionCommand.InsertAfter:
                    reveal = ManuscriptEditor.InsertAfter(book, element, session.Clock.Now);
                    break;
                case SectionCommand.InsertChild:
                    reveal = ManuscriptEditor.InsertChild(book, element, session.Clock.Now);
                    break;
                case SectionCommand.InsertHeadingAfter:
                    reveal = ManuscriptEditor.InsertHeadingAfter(book, element);
                    break;
                case SectionCommand.InsertSubheadingAfter:
                    reveal = ManuscriptEditor.InsertSubheadingAfter(book, element);
                    break;
                case SectionCommand.Indent:
                    ManuscriptEditor.Indent(book, element.Key);
                    reveal = element.Key;
                    break;
                case SectionCommand.Outdent:
                    ManuscriptEditor.Outdent(book, element.Key);
                    reveal = element.Key;
                    break;
                case SectionCommand.RemoveHeading:
                    removed = ManuscriptEditor.RemoveHeading(book, element.Key, session.Clock.Now);
                    reveal = removed.Reveal;
                    break;
                case SectionCommand.Wrap:
                    wrapped = ManuscriptEditor.Wrap(book, element);
                    reveal = wrapped.NewHeadingKey;
                    break;
                case SectionCommand.Delete:
                    ManuscriptEditor.DeleteDetail(book, element.Key, session.Clock.Now);
                    break;
                default:
                    // Every other command has its own path; none may fall through to a change of the page.
                    throw new UnreachableException($"{command} is not a structure command.");
            }
        }
        catch (ArgumentException ex)
        {
            // Refused before anything changed.
            logger.LogWarning(ex, "The structure command {Command} was refused", command);
            return (new AdoptMessage("SectionCommandFailed", true), null);
        }

        if (!session.TrySave(page, out var error))
        {
            return (SaveFailed(session, page, error), null);
        }

        session.Undo.Push(
            removed is not null ? new RemoveHeadingUndo(undoDescription, session, page.FilePath, removed)
            : wrapped is not null ? new WrapUndo(undoDescription, session, book.LinkName, wrapped)
            : new StructureUndo(undoDescription, session, page.FilePath, before, PageStructureSnapshot.Capture(page)));
        return (null, reveal);
    }

    /// <summary>
    /// Runs a change of block text or properties on the page (<paramref name="change"/>:
    /// <see cref="ManuscriptEditor.SetStatus"/>, <see cref="ManuscriptEditor.AddRemark"/>,
    /// <see cref="ManuscriptEditor.InsertReference"/> or a level conversion), saves it and pushes a <see cref="StructureUndo"/>
    /// (<paramref name="undoDescription"/>). A change refused before anything changed (a heading, a block without place
    /// for properties, an invalid reference target) shows <c>SectionCommandFailed</c>; a failed save is handled like
    /// that of a structure command.
    /// </summary>
    /// <returns>
    /// The message, and the element to reveal (the new remark, the referring element, the converted element; none after a
    /// status change).
    /// </returns>
    private static (AdoptMessage? Message, Guid? Reveal) RunStatus(
        VaultSession session, Book book, Func<Guid?> change, string undoDescription, ILogger logger,
        Func<StructureUndo, IUndoAction>? wrapUndo = null)
    {
        var page = book.Page;
        var before = PageStructureSnapshot.Capture(page);
        Guid? reveal;
        try
        {
            reveal = change();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Refused before anything changed.
            logger.LogWarning(ex, "The block change was refused");
            return (new AdoptMessage("SectionCommandFailed", true), null);
        }

        if (!session.TrySave(page, out var error))
        {
            return (SaveFailed(session, page, error), null);
        }

        var undo = new StructureUndo(undoDescription, session, page.FilePath, before, PageStructureSnapshot.Capture(page));
        session.Undo.Push(wrapUndo is null ? undo : wrapUndo(undo));
        return (null, reveal);
    }

    /// <summary>
    /// Takes back a restore of the change history: the page as <see cref="StructureUndo"/> restores it, then the notes'
    /// usages the restore changed, each the other way round (a usage that was removed comes back, one that was added goes).
    /// A page that changed after the restore refuses the undo before any note is touched. A session with an open conflict
    /// does not undo at all (<see cref="VaultSession.TryUndo"/>).
    /// </summary>
    private sealed class RestoreUndo(
        StructureUndo page, VaultSession session, string linkName, IReadOnlyList<SyncEffect> effects) : IUndoAction
    {
        public string Description => page.Description;

        /// <exception cref="InvalidOperationException">The page cannot be restored, or saving it failed.</exception>
        public void Undo()
        {
            page.Undo();
            foreach (var effect in effects)
            {
                switch (effect)
                {
                    case BlockDeleted deleted:
                        foreach (var note in deleted.Sources.Distinct())
                        {
                            session.Links.AddUsage(note, new UsedInEntry(linkName, deleted.BookBlockId));
                        }

                        break;
                    case BlockSplit split:
                        foreach (var note in split.Sources.Distinct())
                        {
                            session.Links.RemoveUsage(note, linkName, split.NewBookBlockId);
                        }

                        break;
                }
            }

            session.Links.RetryPending();
        }
    }

    /// <summary>
    /// The message after <see cref="VaultSession.TrySave"/> failed. A change by another program was merged or reported
    /// as a conflict by the session, and an open conflict keeps the local page for its resolution; after any other
    /// failure the page is read from the file again, so the editor shows what is on disk. A merged external change
    /// brings the command's change into the file together with it, but without an undo entry (none is pushed after a
    /// failed save).
    /// </summary>
    internal static AdoptMessage SaveFailed(VaultSession session, Page page, Exception? error)
    {
        if (session.HasOpenConflict(page.FilePath))
        {
            return new AdoptMessage("EditorConflict", true);
        }

        if (error is FileChangedExternallyException)
        {
            return new AdoptMessage("EditorExternalChange", false);
        }

        PageReload.FromDisk(session, page);
        return new AdoptMessage("SectionCommandFailed", true);
    }

    /// <summary>
    /// Deletes a text block, a heading with its section or a detail through the link service, which removes the usages
    /// from the notes (on <paramref name="notePages"/>) and pushes its own undo action („Löschen“).
    /// </summary>
    private static AdoptMessage? Delete(
        VaultSession session, Book book, BookElement element, IReadOnlyList<string> notePages, ILogger logger) =>
        RunLinked(session, book, notePages, logger, $"Deleting a {element.Kind}", () =>
        {
            switch (element.Kind)
            {
                case ElementKind.Heading:
                    session.Links.DeleteSection(book, element.Key);
                    break;
                case ElementKind.TextBlock:
                    session.Links.DeleteTextBlock(book, element.Key);
                    break;
                default:
                    session.Links.DeleteDetail(book, element.Key);
                    break;
            }
        });

    /// <summary>
    /// Merges the text blocks of each of <paramref name="groups"/> (the range's <see cref="RangeInfo.MergeGroups"/>)
    /// through the link service, which moves the notes' usages of the removed blocks to the remaining one and pushes its
    /// own undo action („Zusammenfügen“). Refused while a conflict is open for the page of a note that is a source of a
    /// merged block (R26).
    /// </summary>
    /// <returns>The message, and the first remaining block to reveal (none if the merge failed).</returns>
    private static (AdoptMessage? Message, Guid? Reveal) Merge(
        VaultSession session, Book book, IReadOnlyList<IReadOnlyList<Guid>> groups, ILogger logger)
    {
        var notePages = NotePagesOf(session, groups.SelectMany(group => group)
            .Select(book.FindTextBlock).OfType<TextBlock>().SelectMany(textBlock => textBlock.Sources));
        if (notePages.Any(session.HasOpenConflict))
        {
            return (new AdoptMessage("EditorConflict", true), null);
        }

        Guid? first = null;
        var message = RunLinked(session, book, notePages, logger, "Merging text blocks",
            () => first = session.Links.MergeTextBlocks(book, groups));
        return (message, first);
    }

    /// <summary>
    /// Merges the details of the range head <paramref name="head"/> (a text block or a detail with its details) into its
    /// text through the link service, which moves the notes' usages of merged linked details to the text block and
    /// pushes its own undo action („Zusammenfügen“). Refused while a conflict is open for the page of a note that is a
    /// source of a block in the head's subtree (R26).
    /// </summary>
    /// <returns>The message, and the head to reveal (none if the merge failed).</returns>
    private static (AdoptMessage? Message, Guid? Reveal) MergeDetails(
        VaultSession session, Book book, BookElement head, ILogger logger)
    {
        var notePages = NotePagesOf(
            session, SourceValue.LinkedBlocksIn(BlockOf(book, head)).SelectMany(linked => linked.Sources));
        if (notePages.Any(session.HasOpenConflict))
        {
            return (new AdoptMessage("EditorConflict", true), null);
        }

        Guid? kept = null;
        var message = RunLinked(session, book, notePages, logger, "Merging details",
            () => kept = session.Links.MergeDetails(book, head.Key));
        return (message, kept);
    }

    /// <summary>
    /// Changes <paramref name="book"/> and the notes on <paramref name="notePages"/> through the link service
    /// (<paramref name="change"/>, which writes the files and pushes its own undo action), then updates the search index
    /// for those notes. A change of the book by another program is handled by the session.
    /// </summary>
    /// <param name="what">What <paramref name="change"/> does, for the log.</param>
    private static AdoptMessage? RunLinked(
        VaultSession session, Book book, IReadOnlyList<string> notePages, ILogger logger, string what, Action change)
    {
        var bookPath = book.Page.FilePath;
        try
        {
            change();
        }
        catch (FileChangedExternallyException)
        {
            session.HandleExternalChange(bookPath);
            return session.HasOpenConflict(bookPath)
                ? new AdoptMessage("EditorConflict", true)
                : new AdoptMessage("EditorExternalChange", false);
        }
        catch (ReadOnlyPageException)
        {
            return new AdoptMessage("EditorReadOnly", true);
        }
        catch (MergeRefusedException ex)
        {
            // Different properties or a reference elsewhere to a block that would go: nothing was changed.
            logger.LogInformation(ex, "{What} was refused", what);
            return new AdoptMessage("SectionMergeRefused", true);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Includes the page writer refusing a result that would not parse safely (nothing was written).
            logger.LogWarning(ex, "{What} failed", what);
            return new AdoptMessage("SectionCommandFailed", true);
        }

        // The search index knows which notes are used; it is updated for the notes whose used-in changed.
        foreach (var path in notePages)
        {
            try
            {
                session.Search.UpdatePage(session.Notes, path);
            }
            catch (Exception ex)
            {
                // The change is done; a stale search index (an aid, rebuilt on opening) must not hide that.
                logger.LogWarning(ex, "Updating the search index for {Path} failed", path);
            }
        }

        return null;
    }

    /// <summary>
    /// Undoes removing a heading (<see cref="RemovedHeading.RestoreInto"/>) and saves the page: the heading comes back
    /// around the blocks it held, also after later edits elsewhere or in those blocks' text, and the text block made
    /// from its title goes. Refused (no change) when the heading's former parent is gone, a moved block is gone or was
    /// moved elsewhere, the heading is back, or the title's text block was edited, got details or was moved elsewhere
    /// (undo would lose that).
    /// </summary>
    private sealed class RemoveHeadingUndo(string description, VaultSession session, string path, RemovedHeading removed) : IUndoAction
    {
        public string Description => description;

        /// <exception cref="InvalidOperationException">The heading cannot be put back, or saving the page failed.</exception>
        public void Undo()
        {
            var page = session.Vault.FindPageByPath(path);
            if (page is null || !removed.CanRestore(page))
            {
                throw new InvalidOperationException($"The heading removed from '{path}' cannot be put back; it is not undone.");
            }

            removed.RestoreInto(page);
            StructureUndo.SaveUndone(session, page, path);
        }
    }

    /// <summary>
    /// Undoes putting a range under a new heading (<see cref="WrappedSection.RestoreInto"/>) in the book
    /// <paramref name="linkName"/> and saves its page: the new heading goes and the moved blocks come back, also after
    /// later edits of the heading's title or of those blocks' text. Refused (no change) when the new heading is gone or
    /// holds other blocks, or a moved block was moved elsewhere.
    /// </summary>
    private sealed class WrapUndo(string description, VaultSession session, string linkName, WrappedSection wrapped) : IUndoAction
    {
        public string Description => description;

        /// <exception cref="InvalidOperationException">The structure cannot be put back, or saving the page failed.</exception>
        public void Undo()
        {
            var book = session.Vault.FindBook(linkName);
            if (book is null || !wrapped.CanRestore(book))
            {
                throw new InvalidOperationException($"The range put under a new heading in '{linkName}' cannot be put back; it is not undone.");
            }

            wrapped.RestoreInto(book);
            StructureUndo.SaveUndone(session, book.Page, book.Page.FilePath);
        }
    }
}
