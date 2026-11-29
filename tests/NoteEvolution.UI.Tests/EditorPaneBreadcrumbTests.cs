using Bunit;
using NoteEvolution.Core.Books;
using NoteEvolution.TestSupport;
using NoteEvolution.UI.Components;
using NoteEvolution.UI.State;

namespace NoteEvolution.UI.Tests;

/// <summary>
/// The breadcrumbs above each book view (spec 4): they show the heading path of the top visible element the editor
/// reports, and a click on a heading jumps there in that view, which becomes the active one.
/// </summary>
public class EditorPaneBreadcrumbTests : UiTestContext
{
    private readonly TestVault _vault = TestVault.Create(
        ("pages/Buch - Alpha.md",
            "title:: Alpha\ntype:: book\n\n" +
            "- # Eins\n" +
            "\t- Erster Text\n" +
            "- # Zwei\n" +
            "\t- ## Zwei-A\n" +
            "\t\t- Dritter Text\n"));

    private Book Book => State.CurrentBook!;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _vault.Dispose();
        }
    }

    private Guid KeyOf(string content) => Book.Page.AllBlocks().Single(b => b.Content.EndsWith(content, StringComparison.Ordinal)).Key;

    private static string[] Crumbs(IRenderedComponent<EditorPane> pane) =>
        [.. pane.FindAll(".ne-crumbs .ne-crumb").Select(c => c.TextContent.Trim())];

    [Fact]
    public async Task Pane_TopBlockChanged_ShowsItsPath()
    {
        await OpenSessionAsync(_vault);
        var pane = Render<EditorPane>();
        pane.WaitForAssertion(() => Assert.NotEmpty(Editor.Documents));
        Assert.Empty(Crumbs(pane));

        var key = KeyOf("Dritter Text");
        await pane.InvokeAsync(() => Editor.Callbacks!.OnTopBlockChanged(key));

        Assert.Equal(key, State.Views[0].TopKey);
        pane.WaitForAssertion(() => Assert.Equal(["Zwei", "Zwei-A"], Crumbs(pane)));
        Assert.Equal("Zwei › Zwei-A", pane.Find(".ne-crumbs").GetAttribute("title"));

        await pane.InvokeAsync(() => Editor.Callbacks!.OnTopBlockChanged(null));
        pane.WaitForAssertion(() => Assert.Empty(Crumbs(pane)));
    }

    [Fact]
    public async Task Pane_CrumbClick_RevealsTheHeading_InThisView()
    {
        UseEditorPerPane();
        await OpenSessionAsync(_vault);
        await State.ShowSecondViewAsync(true);
        var upper = Render<EditorPane>(p => p.Add(e => e.View, State.Views[0]));
        var lower = Render<EditorPane>(p => p.Add(e => e.View, State.Views[1]));
        upper.WaitForAssertion(() => Assert.NotEmpty(Editors[0].Documents));
        lower.WaitForAssertion(() => Assert.NotEmpty(Editors[1].Documents));
        Assert.Same(State.Views[0], State.ActiveView);
        var upperReveals = Editors[0].Reveals.Count;

        await lower.InvokeAsync(() => Editors[1].Callbacks!.OnTopBlockChanged(KeyOf("Dritter Text")));
        lower.WaitForAssertion(() => Assert.Equal(["Zwei", "Zwei-A"], Crumbs(lower)));
        lower.FindAll(".ne-crumbs .ne-crumb")[0].Click();

        var heading = Book.Root.Children.Single(n => n.Title == "Zwei").Key;
        Assert.Same(State.Views[1], State.ActiveView);
        lower.WaitForAssertion(() => Assert.Equal(heading, Editors[1].Reveals[^1]));
        Assert.Equal(upperReveals, Editors[0].Reveals.Count);
        Assert.Equal(heading, State.Views[1].CurrentSectionKey);
    }
}
