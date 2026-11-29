using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using NoteEvolution.Core.Books;
using NoteEvolution.UI.State;

namespace NoteEvolution.UI.Editor;

/// <summary>
/// The TipTap editor in <c>wwwroot/js/editor.bundle.js</c> (built from <c>Editor/js</c>): one instance per editor
/// component (register it as transient). The script only forwards events; they arrive here and go to the callbacks.
/// </summary>
public sealed class TipTapInterop(IJSRuntime js, AppState state) : IEditorInterop
{
    private const string ModulePath = "./_content/NoteEvolution.UI/js/editor.bundle.js";

    /// <summary>
    /// The section bar's height in px (one line) until the script can measure it; the script then follows the bar's
    /// actual height (it may wrap into two lines) to keep its top that far above the pane's visible bottom.
    /// </summary>
    private const int BarHeight = 40;

    private IJSObjectReference? _module;
    private IJSObjectReference? _editor;
    private DotNetObjectReference<TipTapInterop>? _self;
    private IEditorCallbacks? _callbacks;

    public async Task InitAsync(ElementReference host, IEditorCallbacks callbacks)
    {
        _callbacks = callbacks;
        _self = DotNetObjectReference.Create(this);
        _module = await js.InvokeAsync<IJSObjectReference>("import", ModulePath);
        _editor = await _module.InvokeAsync<IJSObjectReference>("createEditor", host, _self, new { barHeight = BarHeight });
    }

    public async Task SetDocumentAsync(string docJson, bool showChips, bool keepCursor) =>
        await Initialized.InvokeVoidAsync("setDocument", docJson, showChips, keepCursor);

    public async Task RevealAsync(Guid elementKey, int offset = 0, bool focus = true) =>
        await Initialized.InvokeVoidAsync("reveal", elementKey == Guid.Empty ? null : elementKey.ToString("D"), offset, focus);

    public async Task RestorePlaceAsync(Guid? cursorKey, int offset, Guid? topKey) =>
        await Initialized.InvokeVoidAsync("restorePlace", cursorKey?.ToString("D"), offset, topKey?.ToString("D"));

    public async Task SplitAtCursorAsync() => await Initialized.InvokeVoidAsync("splitAtCursor");

    public async Task ShiftDepthAsync(int delta) => await Initialized.InvokeVoidAsync("shiftDepth", delta);

    public async Task ToggleMarkAsync(string mark) => await Initialized.InvokeVoidAsync("toggleMark", mark);

    /// <summary>Passes the nodes to the script as an array of <c>{ key, ownTextOnly }</c>.</summary>
    public async Task SetMarkedAsync(IReadOnlyList<MarkedNode> nodes) =>
        await Initialized.InvokeVoidAsync(
            "setMarked", [nodes.Select(node => new { key = node.Key.ToString("D"), ownTextOnly = node.OwnTextOnly }).ToArray()]);

    /// <summary>Passes the labels to the script as an array of <c>{ key, dates, datesTitle }</c>.</summary>
    public async Task SetBlockDatesAsync(IReadOnlyDictionary<Guid, BlockDateLabel?> dates) =>
        await Initialized.InvokeVoidAsync(
            "setBlockDates",
            [dates.Select(d => new { key = d.Key.ToString("D"), dates = d.Value?.Text, datesTitle = d.Value?.Title }).ToArray()]);

    public async Task<string?> TakePendingDocumentAsync() => await Initialized.InvokeAsync<string?>("takePendingDocument");

    /// <summary>
    /// Passes the marks to the script as an array of <c>{ key, start, length, kind, title }</c>, the kind as
    /// <c>literal</c>, <c>semantic</c> or <c>current</c>.
    /// </summary>
    public async Task SetRepetitionMarksAsync(IReadOnlyList<RepetitionTextMark> marks) =>
        await Initialized.InvokeVoidAsync(
            "setRepetitionMarks",
            [marks.Select(m => new
            {
                key = m.ParagraphKey.ToString("D"),
                start = m.Start,
                length = m.Length,
                kind = m.Kind switch
                {
                    RepetitionMarkKind.Semantic => "semantic",
                    RepetitionMarkKind.Current => "current",
                    _ => "literal",
                },
                title = m.Title,
            }).ToArray()]);

    /// <summary>Passes the labels to the script as an array of <c>{ id, label, title, missing, foreign }</c>.</summary>
    public async Task SetRefLabelsAsync(IReadOnlyDictionary<Guid, RefLabel> labels) =>
        await Initialized.InvokeVoidAsync(
            "setRefLabels",
            [labels.Select(l => new { id = l.Key.ToString("D"), label = l.Value.Text, title = l.Value.Title, missing = l.Value.Missing, foreign = l.Value.Foreign }).ToArray()]);

    /// <summary>
    /// Passes the people and sources as arrays of <c>{ id, label, title, missing }</c> and the marks as an array of
    /// <c>{ key, start, length, title, entryKey }</c>.
    /// </summary>
    public async Task SetAppendixLabelsAsync(
        IReadOnlyDictionary<Guid, RefLabel> people, IReadOnlyDictionary<Guid, RefLabel> sources, IReadOnlyList<GlossaryMark> marks) =>
        await Initialized.InvokeVoidAsync(
            "setAppendixLabels",
            Labels(people),
            Labels(sources),
            marks.Select(m => new { key = m.ParagraphKey.ToString("D"), start = m.Start, length = m.Length, title = m.Title, entryKey = m.EntryKey.ToString("D") }).ToArray());

    [JSInvokable]
    public Task PersonClicked(string? personId) =>
        _callbacks is not null && Guid.TryParse(personId, out var id) ? _callbacks.OnPersonClicked(id) : Task.CompletedTask;

    [JSInvokable]
    public Task SourceClicked(string? sourceId) =>
        _callbacks is not null && Guid.TryParse(sourceId, out var id) ? _callbacks.OnSourceClicked(id) : Task.CompletedTask;

    /// <summary>A citation was double-clicked: its source, the key of the text block or detail and its offset there.</summary>
    [JSInvokable]
    public Task CitationEdit(string? sourceId, string? elementKey, int offset) =>
        _callbacks is not null && Guid.TryParse(sourceId, out var id) && Guid.TryParse(elementKey, out var key)
            ? _callbacks.OnCitationEdit(id, key, offset)
            : Task.CompletedTask;

    [JSInvokable]
    public Task GlossaryClicked(string? entryKey) =>
        _callbacks is not null && Guid.TryParse(entryKey, out var key) ? _callbacks.OnGlossaryClicked(key) : Task.CompletedTask;

    /// <summary>The script asks for the picture of an image node; without callbacks it gets no picture and asks again later.</summary>
    [JSInvokable]
    public Task<ImageView> LoadImage(string path) =>
        _callbacks?.OnLoadImage(path) ?? Task.FromResult(new ImageView(null, null));

    /// <summary>An image was double-clicked: the key of the text block or detail and its offset there.</summary>
    [JSInvokable]
    public Task ImageEdit(string? elementKey, int offset) =>
        _callbacks is not null && Guid.TryParse(elementKey, out var key) ? _callbacks.OnImageEdit(key, offset) : Task.CompletedTask;

    /// <summary>An image was pasted: its bytes as base64 and its MIME type.</summary>
    [JSInvokable]
    public Task ImagePasted(string? base64, string? mime) =>
        _callbacks is not null && !string.IsNullOrEmpty(base64) ? _callbacks.OnImagePasted(base64, mime ?? "") : Task.CompletedTask;

    [JSInvokable]
    public Task DocumentChanged(string docJson) => _callbacks?.OnDocumentChanged(docJson) ?? Task.CompletedTask;

    [JSInvokable]
    public Task Typing() => _callbacks?.OnTyping() ?? Task.CompletedTask;

    /// <summary>The top visible element changed: its key, <c>null</c> for none; a key that is not a GUID is ignored.</summary>
    [JSInvokable]
    public Task TopBlockChanged(string? key) =>
        _callbacks is null ? Task.CompletedTask
        : key is null ? _callbacks.OnTopBlockChanged(null)
        : Guid.TryParse(key, out var elementKey) ? _callbacks.OnTopBlockChanged(elementKey)
        : Task.CompletedTask;

    /// <summary>
    /// The cursor moved: <paramref name="kind"/> is <c>heading</c>, <c>textBlock</c> or <c>detail</c> (<c>null</c>
    /// when the cursor is in no element). A call with an unknown kind or a key that is not a GUID is ignored.
    /// </summary>
    [JSInvokable]
    public Task CursorChanged(string? kind, string? key, string? textBlockKey, int offset)
    {
        if (_callbacks is null)
        {
            return Task.CompletedTask;
        }

        if (kind is null)
        {
            return _callbacks.OnCursorChanged(null);
        }

        ElementKind? parsed = kind switch
        {
            "heading" => ElementKind.Heading,
            "textBlock" => ElementKind.TextBlock,
            "detail" => ElementKind.Detail,
            _ => null,
        };
        if (parsed is not { } elementKind || !Guid.TryParse(key, out var elementKey))
        {
            return Task.CompletedTask;
        }

        if (elementKind == ElementKind.Heading)
        {
            return _callbacks.OnCursorChanged(new CursorInfo(elementKind, elementKey, null, offset));
        }

        return Guid.TryParse(textBlockKey, out var blockKey)
            ? _callbacks.OnCursorChanged(new CursorInfo(elementKind, elementKey, blockKey, offset))
            : Task.CompletedTask;
    }

    /// <summary>The editor got the focus.</summary>
    [JSInvokable]
    public Task EditorFocused() => _callbacks?.OnEditorFocused() ?? Task.CompletedTask;

    /// <summary>A structure command's shortcut; <paramref name="name"/> is a <see cref="Editor.SectionCommand"/> member name, others are ignored.</summary>
    [JSInvokable]
    public Task SectionCommand(string name) =>
        // TryParse also takes numbers; only the exact member name counts.
        _callbacks is not null && Enum.TryParse<SectionCommand>(name, out var command) && name == command.ToString()
            ? _callbacks.OnSectionCommand(command)
            : Task.CompletedTask;

    [JSInvokable]
    public Task SectionBoxMoved(double barTop, bool visible) =>
        _callbacks?.OnSectionBoxMoved(barTop, visible) ?? Task.CompletedTask;

    [JSInvokable]
    public Task ChipClicked(string noteId) =>
        _callbacks is not null && Guid.TryParse(noteId, out var id) ? _callbacks.OnChipClicked(id) : Task.CompletedTask;

    [JSInvokable]
    public Task ChipRemoved(string textBlockKey, string noteId) =>
        _callbacks is not null && Guid.TryParse(textBlockKey, out var key) && Guid.TryParse(noteId, out var id)
            ? _callbacks.OnChipRemoved(key, id)
            : Task.CompletedTask;

    [JSInvokable]
    public Task ReferenceClicked(string? targetId) =>
        _callbacks is not null && Guid.TryParse(targetId, out var id) ? _callbacks.OnReferenceClicked(id) : Task.CompletedTask;

    /// <summary>
    /// Something was dropped into the editor from outside. The marked range dragged by the grip of the section bar
    /// (<see cref="AppState.DraggedRange"/>) goes onto the element under the pointer (<paramref name="elementKey"/>);
    /// else only a note card counts: it records itself in <see cref="AppState.DraggedNoteKey"/> while it is dragged
    /// (R27) and goes after <paramref name="afterKey"/>; anything else (a file, text from another program) is ignored.
    /// </summary>
    [JSInvokable]
    public Task NoteDropped(string? afterKey, string? elementKey)
    {
        if (_callbacks is null)
        {
            return Task.CompletedTask;
        }

        if (state.DraggedRange is not null)
        {
            return _callbacks.OnRangeDropped(ParseOrNull(elementKey));
        }

        return state.DraggedNoteKey is { } noteKey ? _callbacks.OnNoteDropped(noteKey, ParseOrNull(afterKey)) : Task.CompletedTask;
    }

    /// <summary>
    /// Whole text blocks are dragged out of this editor (<paramref name="keysJson"/>: their keys as a JSON array): recorded
    /// in <see cref="AppState.DraggedTextBlockKeys"/>, so the other half's outline can take them. A range a grip drag left
    /// behind (<see cref="AppState.DraggedRange"/>, its end never reached Blazor) is cleared, so it is not moved instead.
    /// </summary>
    [JSInvokable]
    public Task BlocksDragStarted(string keysJson)
    {
        state.DraggedRange = null;
        state.DraggedTextBlockKeys = ParseKeys(keysJson);
        return Task.CompletedTask;
    }

    /// <summary>
    /// A drag out of this editor ended (dropped anywhere, or given up): cleared, and if it was still set (not taken by a
    /// drop) everyone is told, so an outline's drop hint goes.
    /// </summary>
    [JSInvokable]
    public Task BlocksDragEnded()
    {
        if (state.DraggedTextBlockKeys is not null)
        {
            state.DraggedTextBlockKeys = null;
            state.Notify();
        }

        return Task.CompletedTask;
    }

    /// <summary>Whole text blocks dragged out of the other editor were dropped here (see <see cref="IEditorCallbacks.OnBlocksDropped"/>).</summary>
    [JSInvokable]
    public Task BlocksDropped(string keysJson, string? afterKey) =>
        _callbacks is not null && ParseKeys(keysJson) is { Count: > 0 } keys
            ? _callbacks.OnBlocksDropped(keys, ParseOrNull(afterKey))
            : Task.CompletedTask;

    /// <summary>Ctrl+Z with nothing to undo in the editor (see <see cref="IEditorCallbacks.OnUndoRequested"/>).</summary>
    [JSInvokable]
    public Task UndoRequested() => _callbacks?.OnUndoRequested() ?? Task.CompletedTask;

    /// <summary>The keys of a JSON array of strings; none if it is not one.</summary>
    private static IReadOnlyList<Guid>? ParseKeys(string? json)
    {
        try
        {
            var keys = System.Text.Json.JsonSerializer.Deserialize<string[]>(json ?? "");
            return keys is null ? null : [.. keys.Select(ParseOrNull).OfType<Guid>()];
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_editor is not null)
            {
                await _editor.InvokeVoidAsync("destroy");
                await _editor.DisposeAsync();
            }

            if (_module is not null)
            {
                await _module.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The window is closing; there is nothing left to clean up.
        }

        _self?.Dispose();
        _callbacks = null;
    }

    private IJSObjectReference Initialized => _editor ?? throw new InvalidOperationException("The editor is not initialized.");

    private static object[] Labels(IReadOnlyDictionary<Guid, RefLabel> labels) =>
        [.. labels.Select(l => new { id = l.Key.ToString("D"), label = l.Value.Text, title = l.Value.Title, missing = l.Value.Missing })];

    private static Guid? ParseOrNull(string? value) => Guid.TryParse(value, out var guid) ? guid : null;
}
