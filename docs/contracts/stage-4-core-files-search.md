# Stage 4 contract — Core: files and search

Ports the Mac modules `FileIngestion` and `SearchIndex`, and the file part of
`MaterialAnswers`: reading formats, pages, the map, weight, the modes «reads
in full» / «searched», the index and page selection
(Windows 1.0 spec §3 «File core»).

```
 file or pasted text
   │ 1 register (sha-256, copy)        ─ MaterialFolders
   │ 2 format                          ─ FormatRegistry
   │ 3 pages                           ─ Pdf / Docx / Pptx / Xlsx / Csv / Markdown / PlainText / Image extractors
   │ 4 store pages
   │ 5 visual pages                    ─ IPdfPageRenderer (gray probe) ─ VisualPageDetector ─ IImageCodec (JPEG)
   │ 6 describe visual pages  (Haiku)  ─ IPageDescriber
   │ 7 map                    (Haiku)  ─ IMapWriter, asks IPreparationApproval above $0.10
   │ 8 weigh pages                     ─ ITokenCounter
   │ 9 index: chunks, FTS5, vectors    ─ Chunker, IEmbedder
   ▼
 files.completed_step ── a restart resumes after the last finished step
   │
 MaterialRepository ─ FileModePlanner (reads in full ≤ 70,000 tokens, in the order added; the user's switch wins)
   │
 MaterialAnswers ─┬─ ContextAsync: reads-in-full pages and maps for the quick answer (descriptions, never images)
                  └─ DetailedPagesAsync: selection (Haiku) + safety net (PageSearch) ─ PageAssembler ─ original pages and images
```

## Types (in the code)

| Mac | C# |
|-----|----|
| `MaterialSource`, `ExtractedPage`, `IngestionError`, `IngestionStep`, `AddOutcome`, `Extraction` | `FileIngestion/IngestionTypes.cs` |
| `PageExtractor` and each format's extractor | `FileIngestion/*Extractor*`, `TextSplitter`, `TablePages`, `OfficeArchive` |
| `FormatRegistry` | `FileIngestion/FormatRegistry` |
| `VisualPageDetector` | `FileIngestion/VisualPageDetector`; the page rectangles come from PdfPig (`PdfPages.Layouts`) |
| PDFKit rendering, ImageIO | `IPdfPageRenderer`, `IImageCodec` (Core), implemented in `Zmist.Windows` in stage 5 |
| `MaterialFolders`, `IngestionPipeline` | `FileIngestion/*`; steps in `PipelineSteps` |
| `FileModePlanner`, `MaterialRepository`, `HaikuPreparation`, `PreparationEstimate` | `FileIngestion/*` |
| `SearchIndex`, `RankFusion`, `WordQuery`, `Chunker`, `HashingEmbedder` | `SearchIndex/SearchIndex.cs` (`PageSearch` is the Mac's `SearchIndex`) |
| `MaterialAnswers`, `PageAssembler` | `Answers/MaterialAnswers`, `Answers/MaterialContext` |

## Tests

| Group | Bug each catches |
|-------|------------------|
| Extractors | Markdown parts crossing a heading or over the size; the splitter looping forever on a window whose only space is its first character; DOCX tabs and line breaks lost; slides out of order, notes or pictures lost; CSV header missing on a page, rows over 2,000 read, Windows line ends as rows; cp1251 text garbled; unsupported formats accepted; PDF pages merged; `../` relationship targets |
| XLSX | each cell kind; a skipped cell shifting columns; sheets sharing pages; the 200-row pages; the 2,000-row cap and the true total; prefixed XML; rich text; a shared string out of range read as blank |
| Visual pages | diagrams, ruled tables, charts, pictures missed; plain text, one rule, two dividers, a page border, header and footer lines, a corner logo taken for a visual page; letters left as "ink" after masking |
| Pipeline | a step skipped; the same file processed twice; a resume paying twice or duplicating chunks; deleting a file leaving its copy or images, or removing a copy another owner uses; pasted text written to disk; a declined preparation still mapping or losing search; an unsupported file stored; a failed file never announced to listeners |
| Search | another Ukrainian case not found; switched-off pages or other files found; fusion not ranking pages found twice first; stemming; the nearest vector |
| Scenarios | each upload scenario of 1.0 spec §3.5 gets its weight class and mode; a mid-call file that does not fit is searched without changing the space; the table row count; a switch refused with the amount to free; the user's switch wins; a switched-off page leaves the budget; a fixed description reweighed and searchable; moving a conversation file to its space |
| Answers | the quick model sees descriptions but never an image; no selection when everything fits; selection + safety net + neighbor page + ceiling; a page cut mid-sentence brings the next; "Wider" takes 20 pages; a visual page carries its image; a missing image costs only the picture; stop during selection; one tool round; citations as source chips; the detailed request carries original pages and no cache |
| Costs | the preparation of a conversation's own file is in its costs |

The test PDFs are built with PdfPig and rasterized by a test renderer
(`RasterPdfRenderer`) that paints the page's paths and letter boxes; the real
renderer (`Windows.Data.Pdf`) comes with stage 5 and is checked on Windows CI.

## Done when

All Core tests green on macOS and Windows CI; each new kind of test checked
by breaking the code.
