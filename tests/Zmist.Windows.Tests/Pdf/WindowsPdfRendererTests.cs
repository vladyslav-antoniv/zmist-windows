using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;
using Zmist.Core.Tests.Fixtures;
using Zmist.Core.Text;
using Zmist.Windows.Pdf;

namespace Zmist.Windows.Tests.Pdf;

/// <summary>The visual-page thresholds, tuned on the Mac with PDFKit, against the page as <c>Windows.Data.Pdf</c> draws it.</summary>
public class WindowsPdfRendererTests
{
    private static async Task<bool> IsVisualAsync(string text, FixtureFactory.Drawing drawing)
    {
        var path = FixtureFactory.Pdf([new(text, drawing)], FixtureFactory.Folder());
        var layout = PdfPages.Layouts(path)[0];
        var (width, height, scale) = VisualPageDetector.ProbeSize(layout.Width, layout.Height);
        var gray = await new WindowsPdfRenderer().RenderGrayAsync(path, 0, width, height);
        var shapes = VisualPageDetector.InkShapes(gray, width, height, scale, layout.TextRectangles);
        return VisualPageDetector.IsVisual(Graphemes.Count(PdfExtractor.Extract(path).Pages[0].Text), shapes, layout.Width, layout.Height);
    }

    [Fact]
    public async Task PlainTextIsNotVisual() => Assert.False(await IsVisualAsync(FixtureFactory.EnglishProse(1, 12), FixtureFactory.Drawing.None));

    [Fact]
    public async Task TextWithHeaderAndFooterLinesIsNotVisual() => Assert.False(await IsVisualAsync(FixtureFactory.EnglishProse(1, 10), FixtureFactory.Drawing.HeaderFooterLines));

    [Fact]
    public async Task TextWithFilledDiagramBlocksIsVisual() => Assert.True(await IsVisualAsync(FixtureFactory.EnglishProse(1, 3), FixtureFactory.Drawing.Diagram));

    [Fact]
    public async Task ThreeOutlinedBoxesWithArrowsAreVisual() => Assert.True(await IsVisualAsync(FixtureFactory.EnglishProse(1, 3), FixtureFactory.Drawing.OutlinedBoxesWithArrows));

    [Fact]
    public async Task APictureOnlyPageIsVisual() => Assert.True(await IsVisualAsync("", FixtureFactory.Drawing.Photo));

    [Fact]
    public async Task ThePageImageIsAJpegOfTheLongSideAsked()
    {
        var path = FixtureFactory.Pdf([new(FixtureFactory.EnglishProse(1), FixtureFactory.Drawing.Diagram)], FixtureFactory.Folder());
        var image = await new WindowsPdfRenderer().RenderJpegAsync(path, 0, Budgets.ImageLongSidePixels);
        Assert.Equal(Budgets.ImageLongSidePixels, Math.Max(image.PixelWidth, image.PixelHeight));
        Assert.Equal((image.PixelWidth, image.PixelHeight), JpegHeader.Size(image.Jpeg));
    }

    [Fact]
    public async Task APageThatDoesNotExistIsAnErrorTheFileShows()
    {
        var path = FixtureFactory.Pdf([new(FixtureFactory.EnglishProse(1))], FixtureFactory.Folder());
        var error = await Assert.ThrowsAsync<IngestionException>(() => new WindowsPdfRenderer().RenderGrayAsync(path, 5, 100, 100));
        Assert.Equal(IngestionFailure.Unreadable, error.Failure);
    }
}
