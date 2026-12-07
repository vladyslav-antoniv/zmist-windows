# Handback — stage 4, Core: files and search

Branch `stage-4-core-files-search`. Contract:
`docs/contracts/stage-4-core-files-search.md`.

## What changed

- Reading formats into pages: PDF (PdfPig), DOCX, PPTX with notes and
  pictures, XLSX and CSV (200 rows a page, 2,000 rows at most, the true total
  kept), Markdown by headings, plain text (UTF-8, else Windows-1251), images,
  pasted text. Unsupported formats are refused with advice.
- Visual pages: the Mac's shape analysis on a gray render, with the text
  masked line by line; page images saved for visual pages.
- The nine-step pipeline with `files.completed_step`: a restart resumes and
  pays nothing twice; Haiku descriptions and the map; confirmation above
  $0.10; deleting a file keeps a copy another owner still uses.
- Weight, the «reads in full» / «searched» planner (70,000 tokens, in the
  order added, the user's switch wins), moving a conversation file to its
  space, switching pages off, fixing a description.
- Search: FTS5 trigram with Ukrainian stemming, exact vectors in managed
  code, rank fusion.
- Materials for answers: the quick context (descriptions, never images), the
  detailed pages (selection, safety net, neighbor page, ceiling, "Wider",
  page images).

## Status, three levels

| Item | Verified by tests | Built on Windows in CI | Run on a real computer |
|------|-------------------|------------------------|------------------------|
| 349 Core tests | yes — macOS and Windows CI | yes | — |
| Tests go red on broken code | checked for 12 changes (splitter loop, planner budget, switched-off pages in both indexes, resume, shared copy deleted, «Picture:» label, neighbor page, shared string out of range, conversation file costs, declined preparation, stemming); also the text-box height: without it plain text was taken for visual | — | — |
| Visual-page detection | yes, on PDFs built by PdfPig and drawn by a test rasterizer | — | **never** on real PDFs drawn by `Windows.Data.Pdf` (stage 5) |
| Office, PDF and table readers | yes, on files built in the tests | yes | **never** on real user files |

CI: <https://github.com/vladyslav-antoniv/zmist-windows/actions/runs/47835030483>, green on macOS and Windows at the first run.

## What Vladyslav must check himself

1. A finding for the Mac: `TextSplitter.split(longParagraph:limit:)` loops
   forever on a paragraph like 1,799 letters, a space, then 2,000 letters,
   with no punctuation. Details in
   `docs/decisions/2026-12-07-core-port-choices.md` «Stage 4».
2. The same decisions file, «Stage 4»: text boxes made as tall as the line
   (PdfPig reports tighter boxes than PDFKit), and rendering behind
   `IPdfPageRenderer` / `IImageCodec`.

## Assumptions

- The thresholds of visual-page detection were tuned on the Mac with PDFKit.
  Here the text boxes come from PdfPig and the render from `Windows.Data.Pdf`;
  real course PDFs may land differently near the thresholds. The first real
  upload on Windows is the check.
- `Zmist.Windows` gets the real renderer and JPEG codec in stage 5; until
  then the app cannot detect visual pages.
- The Mac's `PendingMaterials` (files picked before a call) is a view model
  of the app; it is ported with the other view models in stage 6.
