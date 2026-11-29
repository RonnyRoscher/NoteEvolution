# Buch Zweitansicht, Brotkrumen, Backspace, kurze Einträge — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Die zweite Buchansicht wird ein Tab „Buch Zweitansicht“ rechts (Split-Ansicht entfällt), Tabs werden umsortiert, alle Textansichten bekommen Brotkrumen, Backspace am Blockanfang verbindet mit dem vorigen Block, und „Verwendete ausblenden“ blendet kurze Einträge mit verwendeten Unterpunkten aus.

**Architecture:** Die vorhandene zweite `BookView` bleibt das Modell der Zweitansicht; `AppState` zeigt sie statt als Split als Tab und behält sie beim Schließen. Brotkrumen leiten den Pfad aus dem obersten sichtbaren Block ab, den Editor bzw. Leseansicht melden; ein gemeinsamer `BreadcrumbBar` zeigt ihn. Backspace ruft einen neuen Abschnittsbefehl, der die vorhandene Zusammenfügen-Logik für zwei Blöcke nutzt. Das Ausblenden ist eine Regel in `NoteBlock.IsHiddenWhenUsedHidden`.

**Tech Stack:** .NET 10, Blazor Hybrid, bUnit/xUnit, TipTap/ProseMirror (`editor.js`, Bundle per `npm run build`, Tests `npm test`).

**Spec:** `docs/superpowers/specs/2026-11-29-zweitansicht-design.md`

## Global Constraints

- Tab-Name „Buch Zweitansicht“; Reihenfolge Journal, Relevant, Wiederholungen, Suche, Abdeckung, Buch Zweitansicht.
- Wortgrenze: eigener Text **weniger als 10 Wörter** (Wörter = Folgen von Buchstaben/Ziffern wie `ComparisonText`; Verweise, Quellen, Bilder zählen nicht).
- Backspace-Verbinden nach denselben Regeln wie „Zusammenfügen“ (`ManuscriptCommands.Merge`, Undo „Rückgängig: Zusammenfügen“).
- Alle sichtbaren Texte in `Resources/Strings.resx` mit `<comment>`, keine deutschen Literale in Komponenten.
- Nach JS-Änderungen `npm run build`; das Bundle `wwwroot/js/editor.bundle.js` wird mitcommittet.
- Tests: `dotnet test NoteEvolution.slnx`, `npm test` in `src/NoteEvolution.UI/Editor/js`.
- Commit-Trailer: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. Ungespeicherter Text in der Zweitansicht, wenn der Tab gewechselt oder der rechte Bereich eingeklappt wird: er muss gespeichert sein, bevor ihr Editor verschwindet (Task 4).
2. Ein Vault mit gespeicherten alten Einstellungen `SplitView: true` / `SplitRatio`: die App startet ohne Fehler, ohne Split (Task 4).
3. Backspace am Anfang des ersten Textblocks nach einer Überschrift oder am Anfang des Vorspanns: nichts wird verbunden, nichts geht verloren (Task 2).
4. Brotkrumen in einem sehr großen Buch: Scrollen bleibt flüssig (Meldung höchstens einmal pro Bild, Pfad nur bei geändertem Block neu berechnet) (Task 3).
5. Ein kurzer Eintrag, dessen Unterpunkte nur teilweise verwendet sind, bleibt sichtbar — auch wenn er selbst „ohne Unterpunkte übernommen“ ist (Task 1).

---

### Task 1: Kurze Einträge mit verwendeten Unterpunkten ausblenden

**Files:**
- Modify: `src/NoteEvolution.Core/Vaults/NoteBlock.cs` (`IsHiddenWhenUsedHidden`), ein Wortzähler (siehe unten)
- Test: `tests/NoteEvolution.Core.Tests/Vaults/NoteBlockTests.cs` (oder die bestehende Testdatei zu `IsHiddenWhenUsedHidden`), ein UI-Test in `JournalTabTests.cs`

**Interfaces:**
- Produces: `public const int ShortEntryWords = 10;` in `NoteBlock`; `public static int WordCount(string content)` — eine öffentliche Hilfe, die denselben Wortbegriff wie `ComparisonText` nutzt (sichtbarer Text ohne Verweise, Quellen und Bilder; Wort = Buchstaben/Ziffern-Folge). Lege sie dort ab, wo `ComparisonText` sie ohne Doppelung nutzen kann (z. B. `ComparisonText.WordCount(string)` öffentlich machen und in `NoteBlock` aufrufen).
- `IsHiddenWhenUsedHidden(block)` ist zusätzlich wahr, wenn `block.Children.Count > 0`, alle Kinder `IsHiddenWhenUsedHidden` sind und `WordCount(block.Content) < ShortEntryWords`.

- [ ] **Step 1: Tests**

```csharp
[Fact] public void ShortEntry_AllSubPointsUsed_IsHidden()            // 9 Wörter, zwei Kinder mit used-in → true
[Fact] public void TenWords_AllSubPointsUsed_StaysShown()            // genau 10 Wörter → false
[Fact] public void ShortEntry_OneSubPointOpen_StaysShown()
[Fact] public void ShortEntry_WithoutSubPoints_StaysAsBefore()       // nicht verwendet → false
[Fact] public void ShortEntry_ReferencesAndImagesDoNotCount()         // 8 Wörter + Blockverweis + Bild → hidden
[Fact] public void ShortEntry_AdoptedWithoutChildren_OneChildOpen_StaysShown()   // Review Focus 5
// UI (JournalTabTests): mit "Verwendete ausblenden" verschwindet der kurze Eintrag samt Unterpunkten; ohne Haken sichtbar
```

- [ ] **Step 2:** FAIL. **Step 3:** umsetzen; Doc-Kommentar von `IsHiddenWhenUsedHidden` und README-Absatz zu „Verwendete ausblenden“ ergänzen. **Step 4:** Core- und UI-Tests PASS.
- [ ] **Step 5:** Commit `Notes: short entries whose sub-points are all used are hidden with the used ones`.

### Task 2: Backspace am Blockanfang verbindet mit dem vorigen Block

**Files:**
- Modify: `src/NoteEvolution.UI/Editor/js/editor.js` (Backspace-Handler ~Zeile 1083), `src/NoteEvolution.UI/Editor/IEditorInterop.cs` (`SectionCommand.JoinPrevious`), `src/NoteEvolution.UI/State/ManuscriptCommands.cs`
- Test: `src/NoteEvolution.UI/Editor/js/test/backspacejoin.test.mjs`, `tests/NoteEvolution.UI.Tests/` (Abschnittsbefehl-Tests, z. B. neue `JoinPreviousTests.cs`)

**Interfaces:**
- Produces: `SectionCommand.JoinPrevious` (Doc: Backspace am Anfang des eigenen Texts eines Textblocks: verbindet ihn mit dem Textblock davor wie „Zusammenfügen“).
- JS: Backspace mit leerer Auswahl, Cursor am Anfang des **ersten Absatzes** eines `textBlock`, und der Knoten davor im Dokument ist ein `textBlock` → `section('JoinPrevious')()`; sonst bisheriges Verhalten (Sterne, Überschrift, Verweis, Standard).
- C#: `JoinPrevious` gilt (in `Fits`), wenn das Element ein Textblock ist (kein Unterpunkt, keine Überschrift), nicht ausgeschlossen (Bild/Status wie bei „Zusammenfügen“) und direkt davor im selben Abschnitt ein Textblock steht. Ausführung: `Merge(session, book, [[previousKey, currentKey]], logger)`, Undo-Text „Rückgängig: Zusammenfügen“; danach Cursor an der Nahtstelle (Reveal des vorderen Blocks mit dem Offset, an dem der angehängte Text beginnt). Gilt der Befehl nicht, passiert nichts.

- [ ] **Step 1: Tests**

```js
test('Backspace at the start of a text block after a text block asks JoinPrevious')
test('Backspace at the start of the first text block after a heading does not ask JoinPrevious')
test('Backspace at the start of a sub-point keeps the old behaviour')
test('Backspace inside the text deletes a character as before')
```
```csharp
[Fact] public async Task JoinPrevious_MergesTheTwoBlocks_SourcesUnited_UsagesMoved()
[Fact] public async Task JoinPrevious_Undo_RestoresBothBlocks()
[Fact] public async Task JoinPrevious_CursorStandsAtTheSeam()
[Fact] public async Task JoinPrevious_FirstBlockAfterHeading_ChangesNothing()     // Review Focus 3
[Fact] public async Task JoinPrevious_OpenConflict_ChangesNothing()
```

- [ ] **Step 2:** FAIL. **Step 3:** umsetzen; `npm run build`; README: Backspace-Absatz. **Step 4:** `npm test`, UI-Tests PASS.
- [ ] **Step 5:** Commit `Editor: Backspace at the start of a text block joins it with the one before`.

### Task 3: Brotkrumen in Haupt- und Zweitansicht

**Files:**
- Create: `src/NoteEvolution.UI/Components/BreadcrumbBar.razor`, `src/NoteEvolution.UI/State/Breadcrumbs.cs`
- Modify: `editor.js` (Meldung des obersten sichtbaren Blocks), `IEditorInterop.cs`/`TipTapInterop.cs` (Callback), `EditorPane.razor` (Leiste oben, Klick), `src/NoteEvolution.UI/State/BookView.cs` (`TopKey`), `app.css`, `Strings.resx`
- Test: `tests/NoteEvolution.UI.Tests/BreadcrumbsTests.cs`, `BreadcrumbBarTests.cs`, `EditorPane…Tests`, `src/NoteEvolution.UI/Editor/js/test/topblock.test.mjs`

**Interfaces:**
- Produces:
  - `public sealed record Crumb(Guid? HeadingKey, string Title);`
  - `public static IReadOnlyList<Crumb> Breadcrumbs.PathOf(Book book, Guid? elementKey, IStringLocalizer l)`: die Überschriften von außen nach innen, in denen das Element steht (Text- oder Überschriftenschlüssel; für eine Überschrift endet der Pfad mit ihr selbst). Im Vorspann `[Crumb(null, "Vorspann")]`, im Anhang beginnt er mit `Crumb(null, "Anhang")`. Unbekannter Schlüssel oder `null`: leer.
  - `BreadcrumbBar` mit `[Parameter] IReadOnlyList<Crumb> Path`, `EventCallback<Crumb> OnPick`; CSS-Klassen `.ne-crumbs`, `.ne-crumb` (Button), `.ne-crumb-sep`; kürzt vorne auf höchstens 4 Glieder mit „…“ (`.ne-crumb-more`), `title` = voller Pfad mit „ › “.
  - Editor: Callback `Task OnTopBlockChanged(Guid? elementKey)` (Default-Implementierung `Task.CompletedTask` wie `OnTyping`); JS meldet den Schlüssel des obersten sichtbaren Elements (Überschrift oder Textblock) beim Scrollen höchstens einmal pro Animationsbild und nur bei Änderung, außerdem nach `setDocument` und `reveal`.
  - `BookView.TopKey : Guid?` hält den zuletzt gemeldeten Schlüssel (Task 4 nutzt ihn, um die Zweitansicht wieder an ihrer Stelle zu zeigen).
  - `EditorPane` zeigt `BreadcrumbBar` über dem Editor; Klick: die Ansicht wird aktiv (`AppState.ActivateAsync`) und zeigt die Überschrift (`RevealElement` in dieser Ansicht).

- [ ] **Step 1: Tests**

```csharp
[Fact] public void PathOf_TextBlockInSubsection_GivesTheHeadingsOutsideIn()
[Fact] public void PathOf_Heading_EndsWithItself()
[Fact] public void PathOf_Preface_IsVorspann()
[Fact] public void PathOf_Appendix_StartsWithAnhang()
[Fact] public void PathOf_UnknownKey_IsEmpty()
[Fact] public void Bar_LongPath_ShowsTheLastFour_WithTheFullPathAsTitle()
[Fact] public async Task Pane_TopBlockChanged_ShowsItsPath()
[Fact] public async Task Pane_CrumbClick_RevealsTheHeading_InThisView()
```
```js
test('scrolling reports the top visible element once per change')     // Review Focus 4
test('setDocument and reveal report the top element')
```

- [ ] **Step 2:** FAIL. **Step 3:** umsetzen; `npm run build`. **Step 4:** PASS.
- [ ] **Step 5:** Commit `Book views: breadcrumbs of the top visible place`.

### Task 4: Tab „Buch Zweitansicht“ statt Split-Ansicht, neue Tab-Reihenfolge

**Files:**
- Modify: `src/NoteEvolution.UI/State/AppState.cs` (`SetSplit`/`IsSplit` → Zweitansicht), `NotesPane.razor` (Tabs, Reihenfolge, neuer Tab), `Shell.razor` (keine Hälften mehr, `SplitDivider` raus), `HeaderBar.razor` (⇅ raus), Tastenkürzel-Liste, `UiSettings.cs` (`SplitView`, `SplitRatio` raus — beim Laden ignoriert), `EditorPane.razor` (Kennzeichnung der aktiven Ansicht), `ManuscriptCommands`/Aufrufer von `SetSplit`, `app.css`, `Strings.resx`, README
- Delete: `src/NoteEvolution.UI/Components/SplitDivider.razor` (und Tests)
- Create: `src/NoteEvolution.UI/Components/SecondViewTab.razor`
- Test: `tests/NoteEvolution.UI.Tests/SecondViewTabTests.cs`; bestehende Split-Tests (`SplitSyncTests`, `BookViewPaneTests`, Shell/HeaderBar) anpassen oder ersetzen

**Interfaces:**
- Consumes: `BookView.TopKey` (Task 3), `BreadcrumbBar` über `EditorPane` (Task 3).
- Produces:
  - `AppState`: `BookView SecondView` (für die Sitzung erzeugt, beim ersten Zeigen an `ActiveView.TopKey ?? ActiveView.CurrentSectionKey` positioniert), `bool SecondViewShown`, `Task ShowSecondViewAsync(bool shown)` (ersetzt `SetSplit`; beim Verbergen speichert vorher der Editor der Zweitansicht — Review Focus 1 —, sie verlässt `Views`, die Hauptansicht wird aktiv, die Zweitansicht behält ihre `BookView` samt Cursor und `TopKey`; beim erneuten Zeigen fordert sie ein Reveal ihres `TopKey` ohne Fokus an). `IsSplit` entfällt; Aufrufer prüfen `SecondViewShown`.
  - `NotesTab.SecondView`; Tab-Reihenfolge Journal, Relevant, Repetitions, Search, Coverage, SecondView; Tab-Klasse `.ne-tab-second-view`, Text `NotesTabSecondView` = „Buch Zweitansicht“.
  - `SecondViewTab` rendert `EditorPane View="State.SecondView"` und ruft beim Erscheinen `ShowSecondViewAsync(true)`, beim Verschwinden (anderer Tab, Bereich eingeklappt, Dispose) `ShowSecondViewAsync(false)`.
  - Die aktive Ansicht trägt die Klasse `active` an ihrem `EditorPane` (auch die Hauptansicht, sobald die Zweitansicht gezeigt wird).
  - Wer bisher die Split-Ansicht einschaltete (z. B. `OpenRepetitionAsync` ist schon weg; prüfen: Notiz-/Suchaktionen, Tastenkürzel), fordert stattdessen den Tab an (`RequestNotesTab(NotesTab.SecondView)`).

- [ ] **Step 1: Tests**

```csharp
[Fact] public async Task Tabs_InTheNewOrder()
[Fact] public async Task SecondViewTab_ShowsAnEditorOfTheSecondView_AtTheMainViewsPlace()
[Fact] public async Task FocusInTheSecondView_MakesItActive_OutlineFollows()
[Fact] public async Task SwitchingTabsAndBack_KeepsTheSecondViewsPlace()
[Fact] public async Task ClosingTheTab_SavesItsText_MainViewBecomesActive()        // Review Focus 1
[Fact] public async Task OldSplitSettings_AreIgnored_NoSplit()                     // Review Focus 2
[Fact] public void HeaderBar_HasNoSplitButton()
[Fact] public async Task CollapsingTheNotesPane_HidesTheSecondView_MainViewActive()
```

- [ ] **Step 2:** FAIL. **Step 3:** umsetzen; README (Split-Ansicht → Buch Zweitansicht). **Step 4:** ganze Lösung PASS.
- [ ] **Step 5:** Commit `Book second view as a tab on the right; the split view is gone`.

### Task 5: Brotkrumen in der Leseansicht des Tabs „Wiederholungen“

**Files:**
- Modify: `src/NoteEvolution.UI/Components/BookReader.razor`, `src/NoteEvolution.UI/Components/RepetitionsTab.razor`, `src/NoteEvolution.Desktop/wwwroot/index.html` (Meldung des obersten sichtbaren `.ne-reader-block`/Überschrift), `app.css`
- Test: `tests/NoteEvolution.UI.Tests/BookReaderTests.cs`, `RepetitionsTabTests.cs`

**Interfaces:**
- Consumes: `Breadcrumbs.PathOf`, `BreadcrumbBar` (Task 3).
- Produces: Überschriften der Leseansicht bekommen `id="ne-reader-{key}"` wie die Blöcke; JS `neLayout.watchTop(container, dotNetRef)` meldet den Schlüssel des obersten sichtbaren Elements (einmal pro Bild, nur bei Änderung) an `[JSInvokable] TopChanged(string? key)` des `BookReader`; `BookReader` zeigt die `BreadcrumbBar` oben über seinem Scrollbereich; Klick scrollt die Leseansicht zur Überschrift (`neLayout.scrollReaderTo`), ohne den Treffer zu wechseln.

- [ ] **Step 1: Tests**

```csharp
[Fact] public void Reader_ShowsTheBreadcrumbsOfTheReportedTopElement()
[Fact] public void Reader_CrumbClick_ScrollsTheReader_HitUnchanged()
[Fact] public void Reader_HeadingsHaveReaderIds()
```

- [ ] **Step 2:** FAIL. **Step 3:** umsetzen. **Step 4:** PASS.
- [ ] **Step 5:** Commit `Repetitions reader: breadcrumbs of the top visible place`.

### Task 6: Prüfung im Programmfenster

- [ ] **Step 1:** `ui.json` sichern; Testinstanz mit der Kopie des Hauptbuchs starten (wie beim letzten Plan).
- [ ] **Step 2:** Prüfen:
  - Tabs in der neuen Reihenfolge, kein ⇅.
  - Die Zweitansicht neben der Hauptansicht, bearbeitbar.
  - Die Gliederung folgt dem Fokus; Tabwechsel behält die Stelle.
  - Brotkrumen in allen drei Ansichten folgen dem Scrollen; ein Klick springt.
  - Backspace am Blockanfang verbindet die Blöcke und behält die Quellen; Strg+Z stellt den vorherigen Zustand wieder her.
  - Kurze verwendete Einträge im Journal sind ausgeblendet.
- [ ] **Step 3:** `ui.json` wiederherstellen; `dotnet test NoteEvolution.slnx`, `npm test` grün.
