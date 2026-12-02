# Vaxel Real-Time Game Translator (Windows)

Implementasi perangkat lunak berdasarkan `Manual_Book_Game_Translator_Windows.docx` dengan arsitektur **Pre-Downloaded Translation Pack + Direct Engine Hook & Dual-Mode Overlay (< 1 ms)**.

## Struktur Proyek

```
Sofware translate/
├── .github/workflows/build-windows.yml   # CI/CD build otomatis GameTranslator.exe (win-x64)
├── GameTranslatorApp/
│   ├── GameTranslator.sln
│   ├── src/
│   │   ├── GameTranslator.Core/          # SQLite SHA-256 lookup (<1ms), Named Pipe Server, Anti-Cheat Policy
│   │   └── GameTranslator.App/           # Aplikasi Windows (.NET 8 WPF) + Overlay Transparan Click-Through
│   ├── tests/
│   │   └── GameTranslator.Tests/         # Unit tests (xUnit)
│   ├── adapters/
│   │   ├── ue4ss/ue4ss_subtitle_pipe.lua # Hook Unreal Engine 4/5 -> Named Pipe
│   │   ├── bepinex/                      # Hook Unity (BepInEx + Harmony) -> Named Pipe
│   │   └── ocr_fallback/                 # Panduan Safe OCR Mode untuk game ber-Anti-Cheat
│   └── packs/
│       ├── lis_remastered/               # Sample pack Life is Strange Remastered (profile.json + translations.db)
│       └── valorant_ocr/                 # Sample profil Anti-Cheat (ocr_safe lock)
└── pack-builder/
    ├── build_pack.py                     # CLI pembuat translations.db + .zip pack (support Gemini API)
    └── samples/lis_remastered.csv
```

## Cara Build `.exe` untuk Windows

1. Push folder ini ke repository GitHub (`main` branch), lalu GitHub Actions (`build-windows.yml`) akan otomatis menghasilkan artifact **`GameTranslator-win-x64.zip`** berisi `GameTranslator.exe` (self-contained, tanpa perlu install .NET di PC pengguna).
2. Atau di Windows yang sudah terpasang .NET 8 SDK:
   ```powershell
   cd GameTranslatorApp
   dotnet publish src/GameTranslator.App/GameTranslator.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
   ```

## Cara Membuat Game Pack Baru

```bash
python3 pack-builder/build_pack.py \
  --input pack-builder/samples/lis_remastered.csv \
  --game-id lis_remastered \
  --title "Life is Strange Remastered" \
  --process LIS.exe \
  --engine unreal4 \
  --out-dir GameTranslatorApp/packs/lis_remastered \
  --zip \
  --auto-translate
```
