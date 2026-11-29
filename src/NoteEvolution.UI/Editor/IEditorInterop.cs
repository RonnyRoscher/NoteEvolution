using Microsoft.AspNetCore.Components;
using NoteEvolution.Core.Books;

namespace NoteEvolution.UI.Editor;

/// <summary>The element at the editor cursor (spec 2, "Aktueller Abschnitt und Markierung").</summary>
/// <param name="Kind">Whether the cursor is in a heading's title, a text block's own text or a detail.</param>
/// <param name="Key">The key of the heading, the text block or the detail.</param>
/// <param name="TextBlockKey">The text block of a text block or detail; <c>null</c> for a heading.</param>
/// <param name="Offset">The cursor's character offset in the title or paragraph.</param>
public sealed record CursorInfo(ElementKind Kind, Guid Key, Guid? TextBlockKey, int Offset);

/// <summary>The first occurrence of a glossary term the editor marks (appendix spec 3.3), as a decoration.</summary>
/// <param name="ParagraphKey">The text block (its own text) or detail that holds it.</param>
/// <param name="Start">The offset in the paragraph's text as the editor shows it (see <see cref="GlossaryHit"/>).</param>
/// <param name="Length">The length in the same units.</param>
/// <param name="Title">The tooltip: the term and its explanation.</param>
/// <param name="EntryKey">The <see cref="GlossaryEntry.Key"/> of the entry, for the glossary window.</param>
public sealed record GlossaryMark(Guid ParagraphKey, int Start, int Length, string Title, Guid EntryKey);

/// <summary>
/// The structure commands of the current element (spec 3), the commands of the range (package B, spec 2) and the
/// status commands; the editor sends all but <see cref="Delete"/>, <see cref="Merge"/>, <see cref="Wrap"/> and
/// <see cref="AddRemark"/> as shortcuts.
/// </summary>
public enum SectionCommand
{
    /// <summary>Alt+Enter: a new empty element after the current one.</summary>
    InsertAfter,

    /// <summary>Alt+Shift+Enter: a new empty first child of the current element.</summary>
    InsertChild,

    /// <summary>Button only, at a text block or detail: a new heading of the section's level splits the section there.</summary>
    InsertHeadingAfter,

    /// <summary>
    /// Button only, at a text block or detail: a new heading one level below the section after its text block; the text
    /// blocks up to the next heading go under it, the following headings stay.
    /// </summary>
    InsertSubheadingAfter,

    /// <summary>Tab in a heading: one level deeper.</summary>
    Indent,

    /// <summary>Shift+Tab in a heading: one level higher.</summary>
    Outdent,

    /// <summary>Backspace at the start of a heading's title: the heading goes, its content stays.</summary>
    RemoveHeading,

    /// <summary>
    /// Button only: the element with everything below it (sub-sections, details). At range level −1, which marks the
    /// element alone, it is only possible on an element without sub-elements.
    /// </summary>
    Delete,

    /// <summary>Alt+Up: the range one level higher.</summary>
    RangeUp,

    /// <summary>Alt+Down: the range one level lower.</summary>
    RangeDown,

    /// <summary>Button only: merges the text blocks of the range per heading.</summary>
    Merge,

    /// <summary>Button only: puts the range under a new, empty heading.</summary>
    Wrap,

    /// <summary>
    /// Ctrl+Shift+N: the text block or detail at the cursor becomes a remark, or a draft again if it is one (spec
    /// "Ändern").
    /// </summary>
    ToggleRemark,

    /// <summary>Button only: a new empty remark detail at the end of the details of the cursor's text block.</summary>
    AddRemark,

    /// <summary>
    /// Button: splits the text block at the cursor in two, as Ctrl+Enter does in the editor itself
    /// (<see cref="IEditorInterop.SplitAtCursorAsync"/>); the editor saves the result like typed text.
    /// </summary>
    Split,

    /// <summary>
    /// Tab in the first paragraph of a text block: the text block becomes a sub-point of the text block before it, as
    /// „Einrücken ⇥“ does (<see cref="State.ManuscriptCommands.IndentAsync"/>).
    /// </summary>
    IndentText,

    /// <summary>
    /// Shift+Tab in a sub-point of level 1: it becomes a text block of its own after its text block, as „⇤ Ausrücken“
    /// does (<see cref="State.ManuscriptCommands.OutdentAsync"/>).
    /// </summary>
    OutdentDetail,

    /// <summary>
    /// Backspace at the start of a text block's own text: joins it with the text block before it as „Zusammenfügen“
    /// does for those two (<see cref="State.ManuscriptCommands.RunAsync"/>).
    /// </summary>
    JoinPrevious,
}

/// <summary>The picture of an image node.</summary>
/// <param name="Src">A data URL; <c>null</c> when the image cannot be shown.</param>
/// <param name="Error">The text to show instead (missing, outside the vault, too large); <c>null</c> with a picture.</param>
public sealed record ImageView(string? Src, string? Error);

/// <summary>What the editor reports; implemented by the component that shows it (<c>EditorPane</c>).</summary>
public interface IEditorCallbacks
{
    /// <summary>
    /// The document changed; <paramref name="docJson"/> is the whole document (see <see cref="EditorDocMapper"/>). The
    /// editor sends it once the typing pauses, not with every keystroke; what it has not sent yet is taken with
    /// <see cref="IEditorInterop.TakePendingDocumentAsync"/>.
    /// </summary>
    Task OnDocumentChanged(string docJson);

    /// <summary>The user typed (at most about once a second, without the document).</summary>
    Task OnTyping() => Task.CompletedTask;

    /// <summary>
    /// Another element is now the top visible one (the breadcrumbs, spec 4): <paramref name="elementKey"/> is the key of
    /// the first heading or text block not scrolled above the pane's visible top, <c>null</c> for none (an empty or
    /// hidden document). Reported at most once per frame while scrolling, and after each document load and reveal.
    /// </summary>
    Task OnTopBlockChanged(Guid? elementKey) => Task.CompletedTask;

    /// <summary>The cursor moved to another element or offset; <c>null</c> when it is in no element.</summary>
    Task OnCursorChanged(CursorInfo? cursor);

    /// <summary>
    /// The editor got the focus (a click or tab into it, also where its cursor already is); raised before the cursor
    /// report that may follow. In a split view this makes its half the active one.
    /// </summary>
    Task OnEditorFocused();

    /// <summary>A structure command's shortcut was pressed for the element at the cursor.</summary>
    Task OnSectionCommand(SectionCommand command);

    /// <summary>
    /// The marking box moved (selection change, scrolling, resizing). <paramref name="barTop"/> is the box's bottom in
    /// px relative to <c>.ne-editor-pane</c>, held above the pane's visible bottom by the bar's height;
    /// <paramref name="visible"/> says whether the box is in the visible part of the pane.
    /// </summary>
    Task OnSectionBoxMoved(double barTop, bool visible);

    /// <summary>A source chip was clicked; <paramref name="noteId"/> is the note's <c>id::</c>.</summary>
    Task OnChipClicked(Guid noteId);

    /// <summary>The × of a source chip was clicked.</summary>
    Task OnChipRemoved(Guid textBlockKey, Guid noteId);

    /// <summary>A cross reference was clicked; <paramref name="targetId"/> is the <c>id::</c> it refers to.</summary>
    Task OnReferenceClicked(Guid targetId);

    /// <summary>
    /// A note card was dropped into the editor. <paramref name="afterTextBlockKey"/> is the key of the text block the
    /// drop point follows, or of the heading it directly follows (the start of that section), or <c>null</c> for the
    /// start of the document (before its first element).
    /// </summary>
    Task OnNoteDropped(Guid noteBlockKey, Guid? afterTextBlockKey);

    /// <summary>
    /// The marked range dragged by the grip of the section bar (<see cref="NoteEvolution.UI.State.AppState.DraggedRange"/>) was dropped
    /// into the editor: <paramref name="elementKey"/> is the innermost element under the pointer (a detail, else the
    /// text block or heading), or <c>null</c> above the first element.
    /// </summary>
    Task OnRangeDropped(Guid? elementKey);

    /// <summary>
    /// Whole text blocks dragged out of the other editor of the split view were dropped into this one, to be moved
    /// there with their details; <paramref name="afterTextBlockKey"/> as for <see cref="OnNoteDropped"/>.
    /// </summary>
    Task OnBlocksDropped(IReadOnlyList<Guid> textBlockKeys, Guid? afterTextBlockKey);

    /// <summary>
    /// Ctrl+Z was pressed while the editor had nothing of its own to undo (e.g. its document was loaded again after a
    /// command): the undo of the header is meant.
    /// </summary>
    Task OnUndoRequested();

    /// <summary>A reference to a person was clicked; <paramref name="personId"/> is the entry's <c>id::</c>.</summary>
    Task OnPersonClicked(Guid personId);

    /// <summary>A source citation was clicked; <paramref name="sourceId"/> is the source's <c>id::</c>.</summary>
    Task OnSourceClicked(Guid sourceId);

    /// <summary>
    /// A source citation was double-clicked to change its locator: <paramref name="elementKey"/> is the text block or
    /// detail holding it and <paramref name="offset"/> its position in the text the editor shows there.
    /// </summary>
    Task OnCitationEdit(Guid sourceId, Guid elementKey, int offset);

    /// <summary>A marked glossary term was clicked with Ctrl; <paramref name="entryKey"/> is the entry's block key.</summary>
    Task OnGlossaryClicked(Guid entryKey);

    /// <summary>The picture for an image node: a data URL, or the text to show instead (missing, outside the vault, too large).</summary>
    Task<ImageView> OnLoadImage(string path);

    /// <summary>
    /// An image was double-clicked to change its caption: <paramref name="elementKey"/> is the text block or detail
    /// holding it and <paramref name="offset"/> its position in the text the editor shows there.
    /// </summary>
    Task OnImageEdit(Guid elementKey, int offset);

    /// <summary>An image was pasted into the editor: its bytes as base64 and its MIME type.</summary>
    Task OnImagePasted(string base64, string mime);
}

/// <summary>The TipTap editor behind a narrow interface, so components can be tested without JavaScript.</summary>
public interface IEditorInterop : IAsyncDisposable
{
    /// <summary>Creates the editor inside <paramref name="host"/>; events go to <paramref name="callbacks"/>.</summary>
    Task InitAsync(ElementReference host, IEditorCallbacks callbacks);

    /// <summary>
    /// Replaces the shown document without raising <see cref="IEditorCallbacks.OnDocumentChanged"/> (the editor's
    /// undo history starts anew). <paramref name="showChips"/> shows the source chips below the text blocks. With
    /// <paramref name="keepCursor"/> (the same book again) the cursor stays near where it was and is reported if one
    /// had been reported for the previous document; otherwise (another book or session, the first document) the
    /// selection goes to the document's start without a report, so no cursor is invented before the user places one.
    /// </summary>
    Task SetDocumentAsync(string docJson, bool showChips, bool keepCursor);

    /// <summary>
    /// Puts the cursor at the start of the element's text, or <paramref name="offset"/> characters into it (clamped to
    /// the text), scrolls it into view and gives the editor the focus (unless a text field has it, or
    /// <paramref name="focus"/> is <c>false</c>: the focus stays where it is, e.g. in the other half of a split view);
    /// <see cref="Guid.Empty"/> is the start of the book. An element the editor does not show is ignored.
    /// </summary>
    Task RevealAsync(Guid elementKey, int offset = 0, bool focus = true);

    /// <summary>
    /// Shows the book again at a view's place (the second view's tab opened again, spec 2): the cursor goes back to the
    /// element <paramref name="cursorKey"/>, <paramref name="offset"/> characters into its text, without scrolling to it
    /// and without the focus; the element <paramref name="topKey"/> is scrolled to the top of the visible area. Without
    /// <paramref name="topKey"/> the cursor's element is scrolled into view if it is not; unknown elements are ignored.
    /// </summary>
    Task RestorePlaceAsync(Guid? cursorKey, int offset, Guid? topKey);

    /// <summary>Splits the text block at the cursor in two, as Ctrl+Enter does, and gives the editor the focus back.</summary>
    Task SplitAtCursorAsync();

    /// <summary>
    /// Moves the sub-points at the cursor (or in the selection) <paramref name="delta"/> steps deeper (+1) or higher (−1),
    /// as Tab and Shift+Tab do there, and gives the editor the focus back; the editor saves the result like typed text.
    /// </summary>
    Task ShiftDepthAsync(int delta);

    /// <summary>
    /// Sets or removes bold (<c>"bold"</c>) or italic (<c>"italic"</c>) on the selected text, or at a cursor for what is
    /// typed next, as Ctrl+B and Ctrl+I do, and gives the editor the focus back; the editor saves the result like typed
    /// text.
    /// </summary>
    Task ToggleMarkAsync(string mark);

    /// <summary>
    /// Marks the nodes of the range (<see cref="RangeInfo.Nodes"/>); the editor draws a box per contiguous piece and
    /// keeps the list for later documents, ignoring keys it does not show. An empty list removes the marking.
    /// </summary>
    Task SetMarkedAsync(IReadOnlyList<MarkedNode> nodes);

    /// <summary>
    /// Sets the dates labels of the shown text blocks by key (<c>null</c>: none) without replacing the document: the
    /// cursor and the undo history stay, and no <see cref="IEditorCallbacks.OnDocumentChanged"/> is raised. Keys the
    /// editor does not show are ignored.
    /// </summary>
    Task SetBlockDatesAsync(IReadOnlyDictionary<Guid, BlockDateLabel?> dates);

    /// <summary>
    /// Sets the repetition marks (repetitions tab spec 3) as decorations: the list is the whole set, an empty one removes
    /// all. Like the glossary marks of <see cref="SetAppendixLabelsAsync"/> they are shown only (no
    /// <see cref="IEditorCallbacks.OnDocumentChanged"/>, no undo step, the cursor stays), move along with typing and are
    /// kept for later documents. Marks of paragraphs the editor does not show are ignored.
    /// </summary>
    Task SetRepetitionMarksAsync(IReadOnlyList<RepetitionTextMark> marks);

    /// <summary>
    /// The whole document if the user edited it since it was last sent or shown (it is then not sent later as
    /// <see cref="IEditorCallbacks.OnDocumentChanged"/>); <c>null</c> if nothing is unsent. Called before a save.
    /// </summary>
    Task<string?> TakePendingDocumentAsync();

    /// <summary>
    /// Sets the labels of the shown cross references by target id without replacing the document (spec 2.3
    /// "Aktualität"): reference nodes take the new labels, and a reference typed as text becomes a reference node
    /// (unless the cursor is inside it). The cursor and the undo history stay, and no
    /// <see cref="IEditorCallbacks.OnDocumentChanged"/> is raised. Ids the editor does not show are ignored.
    /// </summary>
    Task SetRefLabelsAsync(IReadOnlyDictionary<Guid, RefLabel> labels);

    /// <summary>
    /// Sets what the editor shows of the appendix without replacing the document, as <see cref="SetRefLabelsAsync"/>
    /// does: <paramref name="people"/> are the labels of the people by <c>id::</c> (a reference to one shows as a person
    /// node, also one typed as text), <paramref name="sources"/> those of the sources and of cited ids that are no source
    /// (<see cref="AppendixLabels.Sources"/>; a citation typed as text becomes a citation node), and
    /// <paramref name="marks"/> the glossary terms to mark, kept for later documents. Ids and keys the editor does not
    /// show are ignored.
    /// </summary>
    Task SetAppendixLabelsAsync(
        IReadOnlyDictionary<Guid, RefLabel> people, IReadOnlyDictionary<Guid, RefLabel> sources, IReadOnlyList<GlossaryMark> marks);
}
