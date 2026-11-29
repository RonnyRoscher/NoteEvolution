# Buch Zweitansicht, Brotkrumen, Backspace, kurze Einträge

Fünf Anpassungen, gemeinsam geplant, weil sie dieselben Teile berühren (rechter Bereich, Buchansichten, Notizlisten).

## 1. Ziel

Der Autor will:

- eine zweite Ansicht des Buchs **neben** der Hauptansicht statt darunter: als Tab „Buch Zweitansicht“ im rechten
  Bereich; die Split-Ansicht entfällt ganz,
- die Tabs rechts in der Reihenfolge **Journal, Relevant, Wiederholungen, Suche, Abdeckung, Buch Zweitansicht**,
- in jeder Ansicht des Buchtexts oben einen anklickbaren Überschriftenpfad (Brotkrumen),
- dass **Backspace** am Anfang eines Textblocks ihn mit dem vorigen Block verbindet, ohne Quellen zu verlieren,
- dass kurze Notizeinträge, deren Unterpunkte alle im Buch verwendet sind, mit „Verwendete ausblenden“ verschwinden.

### Erfolgskriterien

- Mit offenem Tab „Buch Zweitansicht“ stehen zwei bearbeitbare Stellen desselben Buchs nebeneinander; die Gliederung
  links bedient die Ansicht, die zuletzt den Fokus hatte.
- In Hauptansicht, Zweitansicht und der Leseansicht des Tabs „Wiederholungen“ zeigt eine Leiste oben den Pfad der
  sichtbaren Stelle; ein Klick springt in dieser Ansicht zur Überschrift.
- Backspace am Textanfang eines Textblocks ergibt einen Block mit beiden Texten und allen Quellen; Strg+Z stellt beide
  wieder her.
- Ein Journaleintrag „Gedanken zum Wochenende“ (4 Wörter), dessen Unterpunkte alle übernommen sind, ist mit „Verwendete
  ausblenden“ weg.

### Nicht-Ziele

- Keine eigene Gliederung in der Zweitansicht.
- Keine dritte Ansicht, kein zweites Buch gleichzeitig (die Zweitansicht zeigt das aktuelle Buch).
- Keine neue Einstellung für die Wortgrenze.

## 2. Buch Zweitansicht

**Gewählter Ansatz:** Die App hat schon zwei Buchansichten (`BookView`, `AppState.Views`) mit eigenem Cursor, eigener
Scrollposition und eigener Leiste; heute stehen sie in der Split-Ansicht übereinander. Die zweite wandert in den Tab.
Verworfen: eine eigene Neuentwicklung (würde Cursor, Speichern, Konflikte und „Rückgängig“ doppeln).

- Neuer Tab **„Buch Zweitansicht“** (letzter Tab). Er enthält den Editor der zweiten Ansicht (`EditorPane` mit der
  zweiten `BookView`), voll bearbeitbar, mit Abschnittsleiste, Markierungen (Wiederholungen, Glossar, Daten) wie die
  Hauptansicht.
- Die zweite Ansicht besteht, solange ein Vault offen ist; sie zeigt immer das aktuelle Buch. Wechselt man den Tab und
  kommt zurück, steht sie wieder an derselben Stelle (Cursor und Scrollposition bleiben). Beim ersten Öffnen steht sie
  dort, wo die Hauptansicht gerade steht.
- **Aktive Ansicht:** Die Ansicht, die zuletzt den Fokus bekam (Klick oder Tippen in ihren Editor), ist aktiv. Die
  Gliederung links, „Rückgängig“, die Befehle, die auf „die aktive Ansicht“ wirken (Übernehmen an der Cursorstelle,
  Springen aus Notizen, Suche und Wiederholungen), richten sich nach ihr – wie heute zwischen den beiden Hälften.
  Schließt man den Tab (anderer Tab gewählt oder rechter Bereich eingeklappt), wird die Hauptansicht aktiv.
- Die aktive Ansicht ist sichtbar gekennzeichnet (dieselbe Kennzeichnung wie heute die aktive Hälfte).
- **Entfällt:** die Split-Ansicht in der Mitte, der Knopf ⇅ und sein Tastenkürzel, die Einstellungen `SplitView` und
  `SplitRatio` (beim Laden ignoriert), der Teiler `SplitDivider`. Was bisher die Split-Ansicht einschaltete, öffnet den
  Tab.
- Die Breite stellt man am vorhandenen Trenner zwischen Mitte und rechtem Bereich ein.

## 3. Reihenfolge der Tabs

Journal, Relevant, Wiederholungen, Suche, Abdeckung, Buch Zweitansicht. Der Standard-Tab beim Start bleibt, wie er
heute gewählt wird.

## 4. Brotkrumen

- Eine schmale Leiste oben in **Hauptansicht, Zweitansicht und der Leseansicht des Tabs „Wiederholungen“**, über dem
  scrollenden Text, scrollt nicht mit.
- Sie zeigt den Überschriftenpfad des obersten sichtbaren Blocks: `Kapitel › Unterkapitel › …`, jede Überschrift ein
  Glied. Vor dem ersten Kapitel (Vorspann) und im Anhang steht, was dort gilt („Vorspann“, „Anhang › …“).
- Sie folgt dem Scrollen (höchstens einmal pro Bild aktualisiert) und dem Springen.
- Ein Klick auf ein Glied springt **in dieser Ansicht** zu der Überschrift (in der Leseansicht: scrollt sie dorthin, ohne
  den Treffer zu wechseln). In Haupt- und Zweitansicht macht der Klick die Ansicht aktiv.
- Ein zu langer Pfad wird vorne gekürzt („… › Unterkapitel › Abschnitt“); der volle Pfad steht im Tooltip.

## 5. Backspace am Anfang eines Textblocks

- Steht der Cursor ohne Auswahl am Anfang des **eigenen Texts** eines Textblocks und davor steht im selben Abschnitt ein
  Textblock, verbindet Backspace die beiden: genau wie „Zusammenfügen“ für diese zwei Blöcke (Texte durch eine Leerzeile
  getrennt, Unterpunkte wandern mit, Quellen vereinigt, `used-in::`-Verweise der Notizen zeigen danach auf den
  verbleibenden Block, der verbleibende ist der vordere und behält seinen Status). Der Cursor steht danach an der
  Nahtstelle. Ein Schritt für „Rückgängig“ („Rückgängig: Zusammenfügen“).
- Unverändert: Backspace am Anfang eines Unterpunkts, am Anfang einer Überschrift, wenn davor eine Überschrift steht,
  in einem Bild- oder Ausschlussblock, und überall sonst im Text.
- Bei offenem Konflikt oder gesperrtem Editor passiert nichts (wie bei „Zusammenfügen“).

## 6. Kurze Einträge ausblenden

- „Verwendete ausblenden“ blendet zusätzlich einen Notizblock aus (mit allem darunter), wenn
  - er **Unterpunkte** hat,
  - **alle** Unterpunkte von „Verwendete ausblenden“ ausgeblendet werden, und
  - sein **eigener Text weniger als 10 Wörter** hat (Wörter wie in den Wiederholungen gezählt: Folgen von Buchstaben
    und Ziffern; Verweise, Quellen und Bilder zählen nicht).
- Gilt überall, wo „Verwendete ausblenden“ wirkt (Journal, Relevant, Suche, Zähler).
- Ein Eintrag ohne Unterpunkte bleibt wie bisher (er verschwindet nur, wenn er selbst verwendet ist).

## 7. Fehler

Nichts Neues: die Zweitansicht speichert, lädt und behandelt Konflikte wie heute die zweite Hälfte; Backspace verhält
sich bei Fehlern wie „Zusammenfügen“ (Meldung, nichts geändert).

## 8. Tests

- Zweitansicht: Tab zeigt einen Editor der zweiten Ansicht; Fokus wechselt die aktive Ansicht und die Gliederung;
  Tabwechsel behält die Stelle; Schließen macht die Hauptansicht aktiv; ⇅ und Split-Einstellungen sind fort; was die
  Split-Ansicht öffnete, öffnet den Tab.
- Reihenfolge der Tabs.
- Brotkrumen: Pfad des obersten sichtbaren Blocks, Vorspann/Anhang, Kürzung mit Tooltip, Klick springt in der
  jeweiligen Ansicht (Leseansicht ohne Trefferwechsel), Aktualisierung beim Scrollen.
- Backspace: verbindet am Textanfang mit dem vorigen Block, Quellen und Verweise vereinigt, Undo; unverändert in den
  Ausnahmefällen.
- Ausblenden: 9 Wörter + alle Unterpunkte verwendet → weg; 10 Wörter → bleibt; ein Unterpunkt offen → bleibt; ohne
  Unterpunkte → bleibt; wirkt in Journal, Relevant, Suche.

## Entscheidungen des Bauenden (vom Autor nicht festgelegt)

- Die Zweitansicht hat keine eigene Gliederung, die Gliederung links folgt der aktiven Ansicht (vom Autor so gewünscht).
- Beim ersten Öffnen steht die Zweitansicht an der Stelle der Hauptansicht.
- Schließen des Tabs macht die Hauptansicht aktiv.
- Brotkrumen folgen dem obersten sichtbaren Block, nicht dem Cursor; lange Pfade vorne gekürzt.
- Backspace nur am Anfang des eigenen Texts und nur mit einem Textblock davor im selben Abschnitt.
- Wortzählung wie bei den Wiederholungen.
