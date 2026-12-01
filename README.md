# Omer PDF

Fast, lightweight Windows PDF reader, annotator and offline PDF toolkit with a full Arabic (RTL) and English UI.
C# / .NET 8 / WPF. Rendering: **PDFium** (same engine as Chrome). Editing: **PDFsharp 6.2.4** (last MIT release).

## Solution layout

| Project | Role |
|---|---|
| `src/OmerPDF.Core` | Settings, recent files, annotation model, JSON storage (`%APPDATA%\OmerPDF`), page-range parser, logging |
| `src/OmerPDF.Rendering` | PDFium P/Invoke engine: open (incl. passwords), render/tiles, text layer (Arabic logical order), search, outline, Smart Dark / Sepia filters |
| `src/OmerPDF.Editing` | PDFsharp engine: page order/rotate/delete/duplicate, merge/split, images→PDF, compression, AES-256 encryption, embedding annotations |
| `src/OmerPDF.App` | WPF UI: custom title bar + tabs, Home, virtualised viewer, sidebar, search, annotations, signatures, toolkit, printing, single instance |
| `tests/OmerPDF.Harness` | Console test harness that runs every engine feature on real PDFs and writes PNG/PDF evidence to `testout/` |
| `installer/OmerPDF.iss` | Inno Setup 6 script (.pdf association, Start menu + Desktop shortcuts) |

## Build & test (scripts in `_build`)

* `build.bat` – Debug build of everything (log: `build.log`)
* `1-build-test.bat` – build + harness suite named in `HARNESS_CMD.txt` (`all`, `phase1`, `edit`, `render <file.pdf>`)
* `run.bat` – start the Debug app (optional file in `RUN_ARGS.txt`)
* `print-test.bat` – renders the real print pages to PNG (no printer needed)
* `publish.bat` – Release, self-contained win-x64 + ReadyToRun into `dist\app`; builds the installer if Inno Setup 6 is installed

## Notes

* Annotations are embedded on save so they show in Chrome, Edge, Adobe and phones: markup, ink, shapes, text boxes and
  signatures are drawn into the page; sticky notes become standard PDF note annotations. After saving they are part
  of the page (flattened) — before saving everything is editable with full undo/redo.
* Latin text boxes are saved as real, searchable text; Arabic text boxes are shaped by Windows and embedded as a
  high-resolution transparent image (PDFsharp has no Arabic shaping).
* PDFsharp is pinned to 6.2.4 on purpose: 6.5+ changed to AGPL/commercial and refuses to run without a licence.
