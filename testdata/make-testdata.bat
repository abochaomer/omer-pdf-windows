@echo off
rem Generates the test PDFs with Chrome's own print-to-PDF (real Arabic shaping, real outline).
cd /d "%~dp0"
set CHROME=C:\Program Files\Google\Chrome\Application\chrome.exe
"%CHROME%" --headless=new --user-data-dir="%TEMP%\omerpdf-chrome0" --disable-gpu --no-pdf-header-footer --generate-pdf-document-outline --print-to-pdf="%~dp0arabic.pdf" "file:///%~dp0src/arabic.html" > make-testdata.log 2>&1
"%CHROME%" --headless=new --user-data-dir="%TEMP%\omerpdf-chrome1" --disable-gpu --no-pdf-header-footer --generate-pdf-document-outline --print-to-pdf="%~dp0english.pdf" "file:///%~dp0src/english.html" >> make-testdata.log 2>&1
"%CHROME%" --headless=new --user-data-dir="%TEMP%\omerpdf-chrome2" --disable-gpu --no-pdf-header-footer --generate-pdf-document-outline --print-to-pdf="%~dp0long.pdf" "file:///%~dp0src/long.html" >> make-testdata.log 2>&1
dir *.pdf >> make-testdata.log
echo DONE >> make-testdata.log
