using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NoteEvolution.Core.Books;
using NoteEvolution.Core.Format;
using NoteEvolution.UI.Resources;
using NoteEvolution.UI.State;

namespace NoteEvolution.UI.Tests;

/// <summary>The heading path of a place in the book (spec 4, "Brotkrumen"): outside in, the prologue and the appendix named.</summary>
public class BreadcrumbsTests : UiTestContext
{
    private static readonly Book Book = Book.Load(LogseqParser.Parse("Buch - Test.md", Encoding.UTF8.GetBytes(
        "type:: book\n\n" +
        "- Vorweg gesagt\n" +
        "- # Eins\n" +
        "\t- Erster Text\n" +
        "\t- ## Unter\n" +
        "\t\t- Tiefer Text\n" +
        "\t\t\t- Ein Detail\n" +
        "- # Glossar\n" +
        "  anhang:: glossar\n" +
        "\t- Achtsamkeit\n")));

    private IStringLocalizer<Strings> L => Services.GetRequiredService<IStringLocalizer<Strings>>();

    private static Guid KeyOf(string content) => Book.Page.AllBlocks().First(b => b.Content.StartsWith(content, StringComparison.Ordinal)).Key;

    private static Guid HeadingKey(string title) => Book.Root.Children.SelectMany(n => n.Children.Prepend(n)).Single(n => n.Title == title).Key;

    private IReadOnlyList<Crumb> PathOf(Guid? key) => Breadcrumbs.PathOf(Book, key, L);

    [Fact]
    public void PathOf_TextBlockInSubsection_GivesTheHeadingsOutsideIn()
    {
        Assert.Equal([new Crumb(HeadingKey("Eins"), "Eins"), new Crumb(HeadingKey("Unter"), "Unter")], PathOf(KeyOf("Tiefer Text")));
        Assert.Equal([new Crumb(HeadingKey("Eins"), "Eins")], PathOf(KeyOf("Erster Text")));
        // A detail stands where its text block stands.
        Assert.Equal(PathOf(KeyOf("Tiefer Text")), PathOf(KeyOf("Ein Detail")));
    }

    [Fact]
    public void PathOf_Heading_EndsWithItself()
    {
        Assert.Equal([new Crumb(HeadingKey("Eins"), "Eins")], PathOf(HeadingKey("Eins")));
        Assert.Equal([new Crumb(HeadingKey("Eins"), "Eins"), new Crumb(HeadingKey("Unter"), "Unter")], PathOf(HeadingKey("Unter")));
    }

    [Fact]
    public void PathOf_Preface_IsVorspann()
    {
        Assert.Equal([new Crumb(null, "Vorspann")], PathOf(KeyOf("Vorweg gesagt")));
    }

    [Fact]
    public void PathOf_Appendix_StartsWithAnhang()
    {
        Assert.Equal([new Crumb(null, "Anhang"), new Crumb(HeadingKey("Glossar"), "Glossar")], PathOf(KeyOf("Achtsamkeit")));
        Assert.Equal([new Crumb(null, "Anhang"), new Crumb(HeadingKey("Glossar"), "Glossar")], PathOf(HeadingKey("Glossar")));
    }

    [Fact]
    public void PathOf_UnknownKey_IsEmpty()
    {
        Assert.Empty(PathOf(Guid.NewGuid()));
        Assert.Empty(PathOf(null));
    }
}
