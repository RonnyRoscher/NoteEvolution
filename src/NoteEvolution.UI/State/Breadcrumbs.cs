using Microsoft.Extensions.Localization;
using NoteEvolution.Core.Books;

namespace NoteEvolution.UI.State;

/// <summary>One link of the breadcrumbs (spec 4).</summary>
/// <param name="HeadingKey">The heading it stands for; <c>null</c> for a name that is no heading ("Vorspann", "Anhang").</param>
/// <param name="Title">What it shows.</param>
public sealed record Crumb(Guid? HeadingKey, string Title);

/// <summary>The heading path of a place in the book, as the breadcrumbs above a book view show it (spec 4).</summary>
public static class Breadcrumbs
{
    /// <summary>
    /// The headings <paramref name="elementKey"/> stands in, outside in: for a heading the path ends with the heading
    /// itself, for a text block or detail with the heading of its section. Before the first heading the path is
    /// "Vorspann" alone; in the appendix it starts with "Anhang". An unknown key or <c>null</c> gives an empty path.
    /// </summary>
    public static IReadOnlyList<Crumb> PathOf(Book book, Guid? elementKey, IStringLocalizer l)
    {
        if (elementKey is not { } key || SectionOf(book, key) is not { } section)
        {
            return [];
        }

        var headings = new List<OutlineNode>();
        for (var node = section; node.Parent is not null; node = node.Parent)
        {
            headings.Add(node);
        }

        if (headings.Count == 0)
        {
            return [new Crumb(null, l["OutlinePrologue"].Value)];
        }

        headings.Reverse();
        var path = headings.Select(h => new Crumb(h.Key, h.Title.Length > 0 ? h.Title : l["OutlineUntitled"].Value)).ToList();
        if (headings[0].AppendixKind != AppendixKind.None)
        {
            path.Insert(0, new Crumb(null, l["BreadcrumbAppendix"].Value));
        }

        return path;
    }

    /// <summary>
    /// The heading with <paramref name="key"/>, else the section of the text block or detail with it (the appendix
    /// included, which <see cref="BookElements.Find"/> leaves out); <c>null</c> if the book has none.
    /// </summary>
    private static OutlineNode? SectionOf(Book book, Guid key)
    {
        if (book.FindNode(key) is { Block: not null } heading)
        {
            return heading;
        }

        if (book.FindTextBlock(key) is { } textBlock)
        {
            return textBlock.Section;
        }

        return BookElements.Find(book, key) is { } element ? BookElements.TextBlockOf(book, element)?.Section : null;
    }
}
