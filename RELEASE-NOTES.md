# ScreenLingo v0.1.0-alpha1

First alpha of ScreenLingo, a live screen translator for Windows 11 x64 and Android 8 or later.

- **Windows 11 x64.** Download and open `ScreenLingo.exe`.
- **Android 8 or later.** Download `ScreenLingo.apk` to your phone and open it to install.

The [setup guide](https://github.com/RollingGold/ScreenLingo/blob/v0.1.0-alpha1/README.md) covers installation, OCR models, the multilingual test page and Android translation troubleshooting.

- Local Tesseract OCR reads multiple enabled source languages in Auto-detect mode.
- Translated captions appear over the original text.
- Windows supports choosing a display or selecting a specific area.
- Android supports a MyMemory fallback when Google web translation asks for verification.

The first run downloads OCR models. Translation needs an internet connection. The Android APK is development-signed for sideloading. The portable Windows app is unsigned.

Windows capture and overlay checks passed. Android signature, language identification and mocked translation-provider checks passed. Live provider calls, Windows OCR model setup and on-phone capture still need an end-to-end test on the target devices.


| Download | SHA-256 |
| --- | --- |
| `ScreenLingo.exe` | `d74e8ead33a3ad183c6ed37bcffb160b6a9cc20a561dac8b7e639e8aa211df8b` |
| `ScreenLingo.apk` | `79b26c3faaa28460f4be9b57b0aec071661e1636de32e0b8ab34fc19136eb1a3` |
