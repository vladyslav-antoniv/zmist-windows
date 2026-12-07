using System.Text;
using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;
using Zmist.Core.Tests.Fixtures;
using Zmist.Core.Text;
using static Zmist.Core.Tests.Fixtures.XlsxFixture;

namespace Zmist.Core.Tests.FileIngestion;

public class ExtractorTests
{
    private static readonly FakeImageCodec Images = new();

    [Fact]
    public void MarkdownHeadingsAreSectionsAndPartsNeverCrossThem()
    {
        var longText = string.Join(" ", Enumerable.Range(0, 40).Select(index => $"Речення номер {index} про живлення метеостанції від акумулятора."));
        var pages = MarkdownExtractor.PagesFrom($"# Вступ\nКоротко.\n\n# Живлення\n{longText}\n\n{longText}");
        Assert.Equal("Вступ", pages[0].Section);
        Assert.Equal("Коротко.", pages[0].Text);
        Assert.All(pages.Skip(1), page => Assert.Equal("Живлення", page.Section));
        Assert.True(pages.Count > 2);
        var limit = Budgets.TextPartTokens * Budgets.SplitCharactersPerToken;
        Assert.All(pages, page => Assert.True(Graphemes.Count(page.Text) <= limit));
        Assert.Equal(Enumerable.Range(1, pages.Count), pages.Select(page => page.Number));
    }

    [Fact]
    public void ALongParagraphWithoutSentenceEndsIsCutAndNeverLoopsForever()
    {
        var paragraph = new string('a', 1_799) + " " + new string('b', 2_000);
        var parts = TextSplitter.Split(paragraph, 1_800);
        Assert.Equal(paragraph.Replace(" ", "", StringComparison.Ordinal), string.Concat(parts));
        Assert.All(parts, part => Assert.True(part.Length <= 1_800));
    }

    [Fact]
    public async Task DocxHeadingsTablesAndParagraphs()
    {
        var path = FixtureFactory.Docx([("Вимоги", ["Поля 2 см.", "Шрифт 14."]), ("Оформлення", ["Таблиці з підписом."])], FixtureFactory.Folder(),
            [["Параметр", "Значення"], ["Поля", "2 см"]]);
        var pages = (await new DocxExtractor(Images).ExtractAsync(path)).Pages;
        Assert.Equal(["Вимоги", "Оформлення"], pages.Select(page => page.Section));
        Assert.Contains("Параметр | Значення", pages[1].Text, StringComparison.Ordinal);
        Assert.Contains("Поля 2 см.", pages[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void DocxTabsAndLineBreaksBetweenRunsAreKept()
    {
        const string document = "<w:document xmlns:w=\"w\"><w:body><w:p><w:r><w:t>A</w:t><w:tab/><w:t>B</w:t><w:br/><w:t xml:space=\"preserve\"> C</w:t></w:r></w:p></w:body></w:document>";
        var sections = DocxExtractor.Sections(Encoding.UTF8.GetBytes(document));
        Assert.Equal("A\tB\n C", Assert.Single(Assert.Single(sections).Paragraphs));
    }

    [Fact]
    public async Task PptxSlidesInOrderWithNotesAndPictures()
    {
        var slides = Enumerable.Range(1, 12).Select(number => ($"Слайд {number}\nПідзаголовок", number == 2 ? "Сказати про батарею" : "", number == 3)).ToList();
        var pages = (await new PptxExtractor(Images).ExtractAsync(FixtureFactory.Pptx(slides, FixtureFactory.Folder()))).Pages;
        Assert.Equal(12, pages.Count);
        Assert.StartsWith("Слайд 10", pages[9].Text, StringComparison.Ordinal);
        Assert.Contains("Speaker notes: Сказати про батарею", pages[1].Text, StringComparison.Ordinal);
        Assert.NotNull(pages[2].Image);
        Assert.Null(pages[0].Image);
    }

    [Fact]
    public void CsvIsPagedAndCappedWithTheHeaderOnEveryPage()
    {
        var rows = Enumerable.Range(1, 2_500).Select(index => $"{index},\"значення, з комою\",{index * 2}");
        var extraction = CsvExtractor.ExtractionFrom("id,назва,число\n" + string.Join("\n", rows));
        Assert.Equal(Budgets.TableMaxRows / Budgets.TableRowsPerPage, extraction.Pages.Count);
        Assert.All(extraction.Pages, page => Assert.StartsWith("id | назва | число", page.Text, StringComparison.Ordinal));
        Assert.Contains("1 | значення, з комою | 2", extraction.Pages[0].Text, StringComparison.Ordinal);
        Assert.Equal(2_501, extraction.TableRowCount);
    }

    [Fact]
    public void WindowsLineEndsInACsvDoNotLeaveEmptyRows()
    {
        var extraction = CsvExtractor.ExtractionFrom("a,b\r\n1,2\r\n3,4\r\n");
        Assert.Equal(3, extraction.TableRowCount);
    }

    [Fact]
    public void TextThatIsNotUtf8IsReadAsWindows1251()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Assert.Equal("Привіт", TextFile.Decode(Encoding.GetEncoding(1251).GetBytes("Привіт")));
    }

    [Theory]
    [InlineData("talk.mp4")]
    [InlineData("voice.m4a")]
    [InlineData("bundle.zip")]
    [InlineData("deck.key")]
    [InlineData("old.doc")]
    public void UnsupportedFormatsAreRefusedWithAdvice(string name)
    {
        var error = Assert.Throws<IngestionException>(() => FormatRegistry.FormatOf("/tmp/" + name));
        Assert.Equal(IngestionFailure.UnsupportedFormat, error.Failure);
        Assert.NotEmpty(error.Message);
    }

    [Fact]
    public void PdfTextIsReadPerPage()
    {
        var path = FixtureFactory.Pdf([new(FixtureFactory.EnglishProse(1)), new(FixtureFactory.EnglishProse(2))], FixtureFactory.Folder());
        var pages = PdfExtractor.Extract(path).Pages;
        Assert.Equal(2, pages.Count);
        Assert.Contains("Page 2", pages[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void OfficeRelationshipTargetsResolveParentFolders()
    {
        Assert.Equal("ppt/notesSlides/notesSlide2.xml", OfficeArchive.Resolve("../notesSlides/notesSlide2.xml", "ppt/slides"));
    }
}

public class VisualPageDetectorTests
{
    private static async Task<(bool Visual, int Shapes)> CheckAsync(string text, FixtureFactory.Drawing drawing)
    {
        var path = FixtureFactory.Pdf([new(text, drawing)], FixtureFactory.Folder());
        var layout = PdfPages.Layouts(path)[0];
        var (width, height, scale) = VisualPageDetector.ProbeSize(layout.Width, layout.Height);
        var gray = await new RasterPdfRenderer().RenderGrayAsync(path, 0, width, height);
        var shapes = VisualPageDetector.InkShapes(gray, width, height, scale, layout.TextRectangles);
        var characters = Graphemes.Count(PdfExtractor.Extract(path).Pages[0].Text);
        return (VisualPageDetector.IsVisual(characters, shapes, layout.Width, layout.Height), shapes.Count);
    }

    private static readonly string ShortProse = FixtureFactory.EnglishProse(1, 3);
    private static readonly string FullProse = FixtureFactory.EnglishProse(1, 10);

    [Fact]
    public async Task ThreeOutlinedBoxesWithArrowsAreVisual() => Assert.True((await CheckAsync(ShortProse, FixtureFactory.Drawing.OutlinedBoxesWithArrows)).Visual);

    [Fact]
    public async Task ARuledTableWithTextInItsCellsIsVisual() => Assert.True((await CheckAsync(ShortProse, FixtureFactory.Drawing.RuledTableWithText)).Visual);

    [Fact]
    public async Task AChartWithThinAxesIsVisual() => Assert.True((await CheckAsync(ShortProse, FixtureFactory.Drawing.LineChart)).Visual);

    [Fact]
    public async Task PlainTextIsNotVisual() => Assert.False((await CheckAsync(FixtureFactory.EnglishProse(1, 12), FixtureFactory.Drawing.None)).Visual);

    [Fact]
    public async Task TextWithOneHorizontalRuleIsNotVisual() => Assert.False((await CheckAsync(FixtureFactory.EnglishProse(1, 4), FixtureFactory.Drawing.HorizontalRule)).Visual);

    [Fact]
    public async Task TextBetweenTwoSectionDividersIsNotVisual()
    {
        var (visual, shapes) = await CheckAsync(FixtureFactory.EnglishProse(1, 4), FixtureFactory.Drawing.SectionDividers);
        Assert.Equal(2, shapes);
        Assert.False(visual);
    }

    [Fact]
    public async Task TextInsideAPageBorderIsNotVisual() => Assert.False((await CheckAsync(FullProse, FixtureFactory.Drawing.PageBorder)).Visual);

    [Fact]
    public async Task TextWithHeaderAndFooterLinesIsNotVisual()
    {
        var (visual, shapes) = await CheckAsync(FullProse, FixtureFactory.Drawing.HeaderFooterLines);
        Assert.Equal(2, shapes);
        Assert.False(visual);
    }

    [Fact]
    public async Task ASmallLogoInACornerIsNotVisual()
    {
        var (visual, shapes) = await CheckAsync(FullProse, FixtureFactory.Drawing.CornerLogo);
        Assert.Equal(2, shapes);
        Assert.False(visual);
    }

    [Fact]
    public async Task TextWithFilledDiagramBlocksIsVisual() => Assert.True((await CheckAsync(ShortProse, FixtureFactory.Drawing.Diagram)).Visual);

    [Fact]
    public async Task APictureOnlyPageIsVisual() => Assert.True((await CheckAsync("", FixtureFactory.Drawing.Photo)).Visual);

    [Fact]
    public async Task ARuledTableIsVisual() => Assert.True((await CheckAsync(ShortProse, FixtureFactory.Drawing.RuledTable)).Visual);

    [Fact]
    public async Task TextLeavesNoShapesOnceMasked() => Assert.Equal(0, (await CheckAsync(FixtureFactory.EnglishProse(1, 12), FixtureFactory.Drawing.None)).Shapes);
}

public class XlsxExtractorTests
{
    private static Extraction Extract(IReadOnlyList<Sheet> sheets, string prefix = "") => XlsxExtractor.Extract(XlsxFixture.Xlsx(sheets, FixtureFactory.Folder(), prefix));

    private static readonly Sheet Kinds = new("Бюджет",
    [
        [("A", new Cell.Shared("Деталь")), ("B", new Cell.Shared("Ціна")), ("C", new Cell.Shared("Є")), ("D", new Cell.Shared("Разом"))],
        [("A", new Cell.Inline("BME280")), ("B", new Cell.Number("4.5")), ("C", new Cell.Flag(true)), ("D", new Cell.Formula("B2*2", "9"))],
        [("A", new Cell.Shared("ESP32")), ("B", new Cell.Error("#N/A")), ("C", new Cell.Flag(false))],
    ]);

    [Fact]
    public void SharedInlineNumberBooleanFormulaAndErrorCellsAreRead()
    {
        Assert.Equal("Деталь | Ціна | Є | Разом\nBME280 | 4.5 | TRUE | 9\nESP32 | #N/A | FALSE", Extract([Kinds]).Pages[0].Text);
    }

    [Fact]
    public void ASkippedCellLeavesItsColumnEmpty()
    {
        var sheet = new Sheet("Аркуш1",
        [
            [("A", new Cell.Shared("Дата")), ("B", new Cell.Shared("Датчик")), ("C", new Cell.Shared("Значення"))],
            [("A", new Cell.Number("45627")), ("C", new Cell.Number("21"))],
        ]);
        Assert.EndsWith("\n45627 |  | 21", Extract([sheet]).Pages[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void EachSheetStartsItsOwnPagesUnderItsNameAndHeader()
    {
        var pages = Extract([XlsxFixture.Readings("Січень", 3), Kinds]).Pages;
        Assert.Equal(["Січень · rows 1–3", "Бюджет · rows 1–2"], pages.Select(page => page.Section));
        Assert.Equal([1, 2], pages.Select(page => page.Number));
        Assert.StartsWith("Деталь | Ціна", pages[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ASheetOf450RowsIsThreePagesWithTheHeaderOnEach()
    {
        var pages = Extract([XlsxFixture.Readings("Заміри", 450)]).Pages;
        Assert.Equal(["Заміри · rows 1–200", "Заміри · rows 201–400", "Заміри · rows 401–450"], pages.Select(page => page.Section));
        Assert.All(pages, page => Assert.StartsWith("№ | Напруга, В\n", page.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void OnlyTheFirst2000RowsOfTheFileAreReadAndTheTotalIsKept()
    {
        var extraction = Extract([XlsxFixture.Readings("Перший", 1_499), XlsxFixture.Readings("Другий", 1_499)]);
        Assert.Equal(3_000, extraction.TableRowCount);
        Assert.Equal(Budgets.TableMaxRows - 2, extraction.Pages.Sum(page => page.Text.Split('\n').Length - 1));
        Assert.Equal("Другий · rows 401–499", extraction.Pages[^1].Section);
    }

    [Fact]
    public void ElementsWithANamespacePrefixAreRead()
    {
        Assert.StartsWith("Деталь | Ціна | Є | Разом\nBME280 | 4.5", Extract([Kinds], "x").Pages[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void RichTextJoinsItsRunsAndSkipsPhoneticGuides()
    {
        const string xml = "<sst><si><r><t>Мета</t></r><r><t>станція</t></r><rPh><t>ignored</t></rPh></si><si><t>STM32</t></si></sst>";
        Assert.Equal(["Метастанція", "STM32"], XlsxExtractor.SharedStrings(Encoding.UTF8.GetBytes(xml)));
    }

    [Fact]
    public void ACellPointingPastTheSharedStringsIsAnErrorNotABlank()
    {
        const string xml = "<worksheet><sheetData><row><c r=\"A1\" t=\"s\"><v>7</v></c></row></sheetData></worksheet>";
        Assert.Throws<IngestionException>(() => XlsxExtractor.Rows(Encoding.UTF8.GetBytes(xml), ["one"]));
    }

    [Fact]
    public void ColumnLettersBecomeZeroBasedIndexes()
    {
        Assert.Equal(0, XlsxExtractor.ColumnIndex("A1"));
        Assert.Equal(25, XlsxExtractor.ColumnIndex("Z9"));
        Assert.Equal(27, XlsxExtractor.ColumnIndex("AB12"));
    }
}
