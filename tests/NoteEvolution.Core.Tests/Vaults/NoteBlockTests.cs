using NoteEvolution.Core.Vaults;
using NoteEvolution.TestSupport;

namespace NoteEvolution.Core.Tests.Vaults;

/// <summary>The "Verwendete ausblenden" rule: used blocks, and short entries whose sub-points are all used.</summary>
public class NoteBlockTests
{
    private const string Used = "\t  used-in:: [[Buch - Alpha]]\n";
    private const string NineWords = "eins zwei drei vier fünf sechs sieben acht neun";

    private static bool Hidden(string page, string content)
    {
        using var tv = TestVault.Create(("journals/2026_03_01.md", page));
        var vault = tv.Open();
        var note = new NoteRepository(vault).All().Single(n => n.Block.Content == content);
        return NoteBlock.IsHiddenWhenUsedHidden(note.Block);
    }

    [Fact]
    public void ShortEntry_AllSubPointsUsed_IsHidden() =>
        Assert.True(Hidden($"- {NineWords}\n\t- A\n{Used}\t- B\n{Used}", NineWords));

    [Fact]
    public void TenWords_AllSubPointsUsed_StaysShown()
    {
        var ten = NineWords + " zehn";
        Assert.False(Hidden($"- {ten}\n\t- A\n{Used}\t- B\n{Used}", ten));
    }

    [Fact]
    public void ShortEntry_OneSubPointOpen_StaysShown() =>
        Assert.False(Hidden($"- {NineWords}\n\t- A\n{Used}\t- B\n", NineWords));

    [Fact]
    public void ShortEntry_WithoutSubPoints_StaysAsBefore() =>
        Assert.False(Hidden($"- {NineWords}\n", NineWords));

    [Fact]
    public void ShortEntry_ReferencesAndImagesDoNotCount()
    {
        const string content =
            "eins zwei drei vier fünf sechs sieben acht ((11111111-1111-4111-8111-111111111111)) ![Bild](../assets/a.png) zehn";
        // 9 words: the reference and the image count for nothing.
        Assert.True(Hidden($"- {content}\n\t- A\n{Used}", content));
    }

    [Fact]
    public void ShortEntry_AdoptedWithoutChildren_OneChildOpen_StaysShown() =>
        Assert.False(Hidden(
            "- Kurz\n  used-in:: [[Buch - Alpha]]\n  used-without-children:: true\n\t- Offen\n", "Kurz"));

    [Fact]
    public void ShortEntry_NestedShortEntryOfUsedSubPoints_IsHidden() =>
        Assert.True(Hidden("- Kopf\n\t- Mitte\n\t\t- A\n\t\t  used-in:: [[Buch - Alpha]]\n", "Kopf"));
}
