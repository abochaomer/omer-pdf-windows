<div align="center">

<img src="docs/icon.png" width="96" alt="">

# Omer PDF for Windows | عمر للمستندات لويندوز

A fast, light PDF reader and editor for the desktop, using the same rendering engine as Chrome.

<div dir="rtl">قارئ ومحرر ملفات للكمبيوتر، سريع وخفيف، بنفس محرك العرض البيستعملو كروم.</div>

[![Download](https://img.shields.io/badge/Download-Windows-3ddc84?style=for-the-badge)](https://github.com/abochaomer/omer-pdf-windows/releases/latest/download/OmerPDF-Setup.exe)
[![Details](https://img.shields.io/badge/App_page-omer--osman.web.app-1d2433?style=for-the-badge)](https://omer-osman.web.app/#app=omer-pdf-windows)

![Version](https://img.shields.io/badge/version-1.0.1-blue) ![License](https://img.shields.io/badge/license-MIT-green) ![Ads](https://img.shields.io/badge/ads-none-brightgreen) ![Size](https://img.shields.io/badge/size-52_MB-lightgrey)

</div>

## Screenshots

<img src="docs/screenshots/en-1.webp" width="640" alt="">
<img src="docs/screenshots/en-2.webp" width="640" alt="">

<div dir="rtl">

## صور من التطبيق

</div>

<img src="docs/screenshots/ar-1.webp" width="640" alt="">
<img src="docs/screenshots/ar-2.webp" width="640" alt="">

---

<div dir="rtl">

## عن التطبيق

قارئ ومحرر ملفات للكمبيوتر، سريع وخفيف، بنفس محرك العرض البيستعملو كروم. افتح ملفات كتيرة في تبويبات، وعلّق ووقّع، ونظّم الصفحات، وادمج واضغط واحمِ ملفاتك، والكل بدون إنترنت. التعليقات بتتحفظ جوه الملف فبتظهر في أي برنامج تاني.

### المميزات

- تبويبات لملفات كتيرة في نافذة واحدة
- وضع ليلي ذكي ووضع مريح للعين
- بحث بالعربي والإنجليزي، وفهرس الملف
- تظليل وقلم وأشكال ونصوص وملاحظات وتوقيع
- تعديل الصفحات: ترتيب وتدوير وحذف وتكرار
- دمج وتقسيم، وتحويل الصور لملف
- ضغط الملفات وحمايتها بكلمة سر
- طباعة كاملة، ونسخة بدون تثبيت

### الخصوصية

بيشتغل بدون إنترنت، وملفاتك ما بتطلع من جهازك.

### التثبيت

نزّل البرنامج وشغّلو. لو ظهرت شاشة ويندوز الزرقاء، اضغط "مزيد من المعلومات" وبعدها "تشغيل على أي حال"، لأن البرنامج ما عندو توقيع رقمي مدفوع، والكود كلو مفتوح قدامك.

**يحتاج:** ويندوز ١٠ أو ١١، ٦٤ بت

</div>

---

## About

A fast, light PDF reader and editor for the desktop, using the same rendering engine as Chrome. Open many files in tabs, annotate and sign, organize pages, merge, compress and protect your files, all offline. Annotations are saved into the file so they show in any other app.

### Features

- Tabs for many files in one window
- Smart dark mode and eye-care sepia
- Arabic and English search, and the file outline
- Highlighter, pen, shapes, text, notes and signatures
- Page editing: reorder, rotate, delete, duplicate
- Merge and split, images to PDF
- Compress and password-protect files
- Full printing, plus a portable version

### Privacy

Works offline; your files never leave your PC.

### Install

Download and run it. If the blue "Windows protected your PC" screen appears, click "More info" then "Run anyway". The app has no paid code-signing certificate, and all the code is open for review.

**Requires:** Windows 10 or 11, 64-bit

---

## For developers

Fast, lightweight Windows PDF reader, annotator and offline PDF toolkit with a full Arabic (RTL) and English UI.
C# / .NET 8 / WPF. Rendering: **PDFium** (same engine as Chrome). Editing: **PDFsharp 6.2.4** (last MIT release).

### Solution layout

| Project | Role |
|---|---|
| `src/OmerPDF.Core` | Settings, recent files, annotation model, JSON storage (`%APPDATA%\OmerPDF`), page-range parser, logging |
| `src/OmerPDF.Rendering` | PDFium P/Invoke engine: open (incl. passwords), render/tiles, text layer (Arabic logical order), search, outline, Smart Dark / Sepia filters |
| `src/OmerPDF.Editing` | PDFsharp engine: page order/rotate/delete/duplicate, merge/split, images→PDF, compression, AES-256 encryption, embedding annotations |
| `src/OmerPDF.App` | WPF UI: custom title bar + tabs, Home, virtualised viewer, sidebar, search, annotations, signatures, toolkit, printing, single instance |
| `tests/OmerPDF.Harness` | Console test harness that runs every engine feature on real PDFs and writes PNG/PDF evidence to `testout/` |
| `installer/OmerPDF.iss` | Inno Setup 6 script (.pdf association, Start menu + Desktop shortcuts) |

### Build & test (scripts in `_build`)

* `build.bat` – Debug build of everything (log: `build.log`)
* `1-build-test.bat` – build + harness suite named in `HARNESS_CMD.txt` (`all`, `phase1`, `edit`, `render <file.pdf>`)
* `run.bat` – start the Debug app (optional file in `RUN_ARGS.txt`)
* `print-test.bat` – renders the real print pages to PNG (no printer needed)
* `publish.bat` – Release, self-contained win-x64 + ReadyToRun into `dist\app`; builds the installer if Inno Setup 6 is installed

### Notes

* Annotations are embedded on save so they show in Chrome, Edge, Adobe and phones: markup, ink, shapes, text boxes and
  signatures are drawn into the page; sticky notes become standard PDF note annotations. After saving they are part
  of the page (flattened) — before saving everything is editable with full undo/redo.
* Latin text boxes are saved as real, searchable text; Arabic text boxes are shaped by Windows and embedded as a
  high-resolution transparent image (PDFsharp has no Arabic shaping).
* PDFsharp is pinned to 6.2.4 on purpose: 6.5+ changed to AGPL/commercial and refuses to run without a licence.

---

<div align="center">

Made by **Omer Osman** · [omer-osman.web.app](https://omer-osman.web.app) · MIT License

</div>
