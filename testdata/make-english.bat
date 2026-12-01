@echo off
cd /d "%~dp0"
set EDGE=C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe
"%EDGE%" --headless=new --user-data-dir="%TEMP%\omerpdf-edge" --disable-gpu --no-pdf-header-footer --generate-pdf-document-outline --print-to-pdf="%~dp0english.pdf" "file:///%~dp0src/english.html" > make-english.log 2>&1
echo DONE >> make-english.log
