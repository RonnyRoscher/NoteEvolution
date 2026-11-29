using Bunit;
using Microsoft.AspNetCore.Components;
using NoteEvolution.UI.Components;
using NoteEvolution.UI.State;

namespace NoteEvolution.UI.Tests;

/// <summary>The breadcrumb bar (spec 4): one button per heading, a long path cut at the front, the full path as tooltip.</summary>
public class BreadcrumbBarTests : UiTestContext
{
    private IRenderedComponent<BreadcrumbBar> RenderBar(IReadOnlyList<Crumb> path, Action<Crumb>? pick = null) =>
        Render<BreadcrumbBar>(p => p
            .Add(c => c.Path, path)
            .Add(c => c.OnPick, EventCallback.Factory.Create<Crumb>(this, c => pick?.Invoke(c))));

    [Fact]
    public void Bar_LongPath_ShowsTheLastFour_WithTheFullPathAsTitle()
    {
        var path = new[] { "A", "B", "C", "D", "E", "F" }.Select(t => new Crumb(Guid.NewGuid(), t)).ToList();
        Crumb? picked = null;
        var cut = RenderBar(path, c => picked = c);

        var bar = cut.Find(".ne-crumbs");
        Assert.Equal("A › B › C › D › E › F", bar.GetAttribute("title"));
        Assert.Equal(["C", "D", "E", "F"], cut.FindAll("button.ne-crumb").Select(b => b.TextContent.Trim()));
        Assert.Single(cut.FindAll(".ne-crumb-more"));
        Assert.Empty(cut.FindAll("button.ne-crumb-more"));
        Assert.Equal(4, cut.FindAll(".ne-crumb-sep").Count);

        cut.FindAll("button.ne-crumb")[1].Click();
        Assert.Equal(path[3], picked);
    }

    [Fact]
    public void Bar_ShortPath_ShowsAll_WithoutEllipsis()
    {
        var path = new[] { new Crumb(null, "Anhang"), new Crumb(Guid.NewGuid(), "Glossar") };
        var cut = RenderBar(path);

        Assert.Equal(["Anhang", "Glossar"], cut.FindAll(".ne-crumb").Select(b => b.TextContent.Trim()));
        Assert.Empty(cut.FindAll(".ne-crumb-more"));
        Assert.Single(cut.FindAll(".ne-crumb-sep"));
        // "Anhang" names no heading: nothing to jump to.
        Assert.True(cut.FindAll(".ne-crumb")[0].HasAttribute("disabled"));
    }

    [Fact]
    public void Bar_EmptyPath_ShowsAnEmptyBar()
    {
        var cut = RenderBar([]);

        Assert.Empty(cut.Find(".ne-crumbs").Children);
    }
}
