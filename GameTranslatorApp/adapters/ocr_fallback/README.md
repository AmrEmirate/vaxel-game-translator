# Safe OCR Fallback Mode (`has_anticheat: true`)

Mode ini **wajib** digunakan pada game online kompetitif / ber-Anti-Cheat (seperti Valorant, Genshin Impact, Apex Legends).

## Prinsip Keamanan
1. **Zero Memory Access**: Tidak ada DLL injection, tidak ada `ReadProcessMemory`, dan tidak ada hook ke proses game.
2. **Screen Capture + `Windows.Media.Ocr`**: Membaca area subtitle di layar menggunakan Windows Graphics Capture / GDI BitBlt, lalu menerjemahkan secara lokal (CTranslate2 / NLLB / MarianMT offline atau kamus lokal).
3. **Hard-Lock di Aplikasi**: Ketika `profile.json` memiliki `"has_anticheat": true`, `GameTranslator.exe` otomatis menonaktifkan listener hook untuk game tersebut dan mengunci mode ke `OcrSafe`.
