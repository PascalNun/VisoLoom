using Xunit;

namespace VisoLoom.Core.Tests;

public sealed class RenderExportNameTests
{
    private static readonly DateTimeOffset ExportedAt = new(2026, 12, 27, 18, 51, 23, TimeSpan.FromHours(1));

    [Theory]
    [InlineData("South elevation", "South elevation")]
    [InlineData("Entrée A.2", "Entrée A.2")]
    [InlineData("Terrace/West:01", "Terrace-West-01")]
    [InlineData("CON.section", "View CON.section")]
    [InlineData("/:*?", "Rhino view")]
    [InlineData(null, "Rhino view")]
    public void SuggestedNameUsesSavedViewAndLocalExportTime(string? view, string expected)
    {
        Assert.Equal(expected + " - 2026-12-27 18-51-23", RenderExportName.Suggest(view, ExportedAt));
    }

    [Fact]
    public void LongViewNameDoesNotSplitASurrogatePair()
    {
        var prefix = new string('a', 63);
        Assert.Equal(prefix + " - 2026-12-27 18-51-23", RenderExportName.Suggest(prefix + "🏠 tail", ExportedAt));
    }

    [Theory]
    [InlineData("Pavilion.png", ".psd", "Pavilion.psd")]
    [InlineData("Pavilion.psd", ".ora", "Pavilion.ora")]
    [InlineData("Pavilion.PSD", ".psd", "Pavilion.PSD")]
    [InlineData("Section A.2 - 2026-12-27 18-51-23", ".png", "Section A.2 - 2026-12-27 18-51-23.png")]
    public void SelectedFormatSetsTheSuffixAndPreservesDottedTitles(string path, string format, string expected)
    {
        Assert.Equal(expected, RenderExportName.ForFormat(path, format));
    }
}
