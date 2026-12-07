# 3. File core

> **Same as Zmist for Mac** — Mac 1.0 spec, `3-file-core.md`, word for word.
> «Mac» in this section means the user's computer.

> **On Windows** — the same jobs, done by other technology. What the product
> does does not change.
>
> | Mac text names | On Windows |
> |----------------|------------|
> | FileManager, CryptoKit (§3.3 step 1) | `System.IO`, `System.Security.Cryptography.SHA256` |
> | GRDB (step 2) | `Microsoft.Data.Sqlite` (§5.1) |
> | PDFKit (step 3, text) | PdfPig, a managed PDF reader, in `Zmist.Core` (the package is recorded in `docs/decisions` when stage 4 adds it) |
> | ZIPFoundation, XMLParser (step 3) | `System.IO.Compression`, `System.Xml` |
> | PDFKit, Core Graphics (step 5, rendering) | `Windows.Data.Pdf` renders the page in `Zmist.Windows`; the shape analysis of §3.4 is pure code in `Zmist.Core`, on the text line boxes PdfPig reports |
> | EmbeddingGemma 2 (Core ML), sqlite-vec (step 9) | The embedder the Mac app ships today: `HashingEmbedder`, character trigrams hashed into 768 floats (Mac `docs/decisions/2026-12-01-embeddings.md`). Vectors are stored in a plain table and searched exactly in managed code (`docs/decisions/2026-12-07-vectors-without-sqlite-vec.md`) |
> | Vision OCR (§3.8, scanned PDF) | `Windows.Media.Ocr` for the word index; Haiku still transcribes the page verbatim. OCR uses the Ukrainian or English language pack if Windows has one |
> | HEIC (§3.8) | Decoded by Windows (WIC) only when the free «HEIF Image Extensions» from Microsoft are installed; without them the file's row says so and what to install |

This is the foundation. If it is wrong, answers are either inaccurate or
expensive.

## 3.1 Rules

1. **An answer is written from the original only** — real page text, real page
   image. Everything derived exists to *find* the page.
2. **The cheap model reads a lot; the expensive one reads little and exact.**
3. **Caching only on Haiku.**
4. **Whatever can run on the Mac runs there, once.** Paid steps (descriptions,
   the map) run once per file and are stored.

## 3.2 What is made from a file

| # | Thing                  | What it is                                                         | Who uses it                              | Cost                     |
|---|------------------------|--------------------------------------------------------------------|------------------------------------------|--------------------------|
| 1 | Copy of the original   | The file as is, in Zmist's folder                                 | Source preview; reprocessing             | —                        |
| 2 | Page text              | The real text of each page, tagged `file:page`                     | Both models; search                      | — (local)                |
| 3 | Visual page images     | JPEG, 1280 px on the long side, only for visual pages              | Detailed model; source preview           | — (local)                |
| 4 | Descriptions           | 2–5 sentences from Haiku per visual page; verbatim text for scans  | Quick model; search                      | ~$0.0002 per page, once  |
| 5 | Map                    | A line per section and a line per page (~20 tokens)                | Page selection; detailed model           | under 1¢ per 100 pages, once |
| 6 | Search index           | ~400-token chunks: word index and vectors                          | Local search                             | — (local)                |

Items 1–3 are the original in a convenient form. Items 4–6 are pointers to it.

## 3.3 Pipeline

| Step | What happens                                                                                       | With                                   |
|------|----------------------------------------------------------------------------------------------------|----------------------------------------|
| 1    | Copy the file; compute SHA-256. A known hash → show the existing file, process nothing.            | FileManager, CryptoKit                 |
| 2    | Insert a `files` row with status `processing`. Processing resumes after a restart.                 | GRDB                                   |
| 3    | Extract page text. Text without pages is split into ~600-token parts inside sections.              | PDFKit, ZIPFoundation, XMLParser       |
| 4    | Add the text to the word index. From here the file is usable.                                      | SQLite FTS5, trigram tokenizer         |
| 5    | Detect visual pages (§3.4) and save their images.                                                  | PDFKit, Core Graphics                  |
| 6    | Describe each visual page, 8 requests in parallel.                                                 | Claude Haiku                           |
| 7    | Count tokens of text plus descriptions.                                                            | `count_tokens` (free)                  |
| 8    | Write the map. Text goes in parts of at most 90,000 tokens.                                        | Claude Haiku                           |
| 9    | Cut chunks, embed them, store vectors.                                                             | EmbeddingGemma 2 (Core ML), sqlite-vec |

- Steps 6 and 8 are the only cloud calls. The file itself is never uploaded
  for storage.
- If preparation will cost more than $0.10, Zmist shows the sum and asks.
- Deleting a file removes everything in §3.2.

## 3.4 Visual pages

A page is visual when either holds:

- it has almost no text (under ~200 characters) — a scan, a photo, a picture
  slide;
- there is "ink outside the text": render the page (800 px on the long
  side), mask the lines where PDFKit reports text, and split what is left
  into connected shapes. Drop decoration: rules (no thicker than 3 pt), a
  page border (an empty frame around most of the page) and small marks in
  the outer 10% of the page (a logo, a page-number badge). If the box around
  the remaining shapes covers more than ~3% of the page, it is a diagram,
  chart, photo or ruled table.

The shape rule catches thin line drawings (0.75 pt boxes, axes, grids) that
a share of dark pixels misses: three outlined boxes with arrows are under 1%
ink. The comparison is in `docs/decisions/2026-12-01-visual-pages.md`.

Why: sending every page as an image wastes ~1,500 tokens a page; sending text
only hides diagrams and tables. The check takes milliseconds and sends nothing.

## 3.5 File modes

Each file is in one of two modes.

- **Reads in full** — the whole text (with descriptions) sits in the Haiku
  cache. Budget for all such files together: **70,000 tokens**.
- **Searched** — only the file's map sits in the cache; pages are found per
  question by local search.

Rules:

- Zmist turns «reads in full» on by itself while the budget allows, in the
  order files were added. The user can switch files; a switch that does not
  fit is refused with the amount to free.
- Why 70,000: a Haiku request above 100,000 input tokens (cache reads count)
  is priced 5×. 30,000 are left for the conversation, found pages, a
  screenshot and margin.
- Why per file and not per space: a small key document keeps being read in
  full next to a 600-page textbook.
- In both modes the answer is written from original pages.
- A page can be switched off (title page, contents, bibliography): it leaves
  reading, search and the budget.

## 3.6 Map

Two levels, written by Haiku in one pass:

```
<file line>     Explanatory note for the course project "Weather station on STM32", 38 pages
<section line>  p. 10–15 · Hardware: choosing STM32 over Arduino, schematic, power, battery life
<page line>     p. 13 · block diagram BME280–STM32–ESP32, buses and voltages
```

- Page lines go to Haiku (cached) for page selection.
- Section lines of the files involved go to the detailed model, so it knows
  what else exists and can ask for a page.
- Nobody answers from the map.

## 3.7 Search

- A chunk is ~400 tokens, never crosses a page, and starts with a header:
  `[file · section · p. N]`.
- Two indexes over the same chunks: FTS5 with the trigram tokenizer (finds a
  word in any Ukrainian case form; SQLite has no Ukrainian stemmer) and
  sqlite-vec with EmbeddingGemma 2 vectors.
- Results are merged by reciprocal rank fusion.
- A hit is a pointer: the model receives the **whole page** the chunk is on.
- Indexes are built for every file, so a mode switch is instant and search can
  always double-check page selection.
- The query for a hotkey is the last `Budgets.retrievalLines` (4) lines by
  either side within `Budgets.questionLookBack` (60 s) of the newest, lines
  still being said included, so a short reaction still finds its pages. A
  typed question is its own query.

## 3.8 Formats

| Format            | What a "page" is            | Extracted                                   | Images                        |
|-------------------|-----------------------------|---------------------------------------------|-------------------------------|
| PDF with text     | PDF page                    | page text                                   | visual pages only             |
| Scanned PDF       | PDF page                    | Haiku transcribes verbatim; Vision OCR for the word index | every page      |
| PPTX              | slide                       | slide text, speaker notes                   | pictures embedded in the slide |
| DOCX              | ~600-token part in a section | text, headings, tables                     | embedded pictures             |
| TXT, MD, code     | ~600-token part             | as is                                       | none                          |
| CSV, XLSX         | sheet or 200 rows           | table as text, first 2,000 rows             | none                          |
| JPG, PNG, HEIC    | one photo                   | Haiku transcribes and describes             | the photo, 1280 px            |
| Pasted text       | ~600-token part             | as is                                       | none                          |

- PPTX and DOCX are not rendered: a slide's layout is not reproduced. When the
  exact look matters, the user is told to export to PDF.
- CSV and XLSX: each table (the CSV file, each sheet of a workbook) starts its
  own pages, and its header row is repeated on every page. The first 2,000
  rows of the file are read, header rows included; past that the file's row
  on screen 20 says "only the first 2,000 of N rows".
- XLSX cells: shared and inline strings, numbers, booleans, errors, and the
  last value of a formula. Styles are not read, so a date appears as an Excel
  serial number (days counted from 1899-12-30) and a percentage as a
  fraction.
- Not supported: video, audio, archives, Keynote and Pages files,
  password-protected PDFs. The refusal says why and what to do.

## 3.9 A file added during a call

- Dropped or pasted into the chat, it joins the conversation at once. No
  dialog.
- Text is ready in seconds and the next answer sees it; descriptions, map and
  vectors follow in the background.
- It goes into the second cache layer (§4.5), so the space's layer is not
  rewritten.
- If it does not fit what is left of the 70,000 budget, it is «searched».
  Materials already prepared are not touched mid-call.
- After the call a button moves it into the space.
- Files and text can also be picked on screen 5 «New conversation», before
  the conversation exists. They join it when recording starts, in the
  background, and from then on follow the rules above. Before the start the
  card says so; its weight is known only after it joins. A file that cannot
  join is a banner in the chat; recording continues.
