# ScreenLingo v0.1.0-alpha1

ScreenLingo reads text from your screen, detects its language and displays a translation over the original. This first alpha includes a portable Windows app and an Android APK. Both use Tesseract and share an OCR model catalog.

[Download the Windows EXE and Android APK](https://github.com/RollingGold/ScreenLingo/releases/tag/v0.1.0-alpha1)

## A note from me

I tried making ScreenLingo so I could play games that aren't available in a language I understand. I wanted an app that could automatically translate dialogue and menus right where they appear on screen, so I could keep playing.

| Platform | Open | Requirements |
| --- | --- | --- |
| Windows | `ScreenLingo.exe` | Windows 11 x64 |
| Android | `ScreenLingo.apk` | Android 8 or later, with an up-to-date Android System WebView or the device's equivalent WebView provider |

You need internet access to download OCR models and translate text. Start with the OCR languages you expect to see. Adding more models widens coverage and can slow down recognition.

## Windows 11 x64

1. Download **ScreenLingo.exe** from Releases and open it.
2. Open **OCR models**, select the languages you expect to see, then click **Apply models**. The app downloads Tesseract and the selected models. If Windows reports a missing native runtime, install the [Microsoft Visual C++ x64 Redistributable](https://aka.ms/vc14/vc_redist.x64.exe) and reopen ScreenLingo.
3. Set **Text on screen** to **Auto-detect** and choose your language under **Translate to**. You can select a single OCR language if you know the source.
4. Pick a display. Use **Select area** and drag around the subtitles or other text you want to translate. This limits what the app reads.
5. Click **Start translation**, then switch to the app, webpage or game you want to read. Use **Pause translation** or **Ctrl+Alt+F8** to pause. The shortcut depends on availability. Close ScreenLingo to exit.

The Windows executable is unsigned. If Windows shows a reputation warning, verify the download against `SHA256SUMS.txt` before deciding whether to run it. For games, use windowed or borderless mode.

## Android 8 or later

1. Download **ScreenLingo.apk** from Releases, or copy it from your computer to the phone. Tap the APK in Files and follow the install prompt. If Android asks for permission to install unknown apps, grant it to the file manager you are using. You can turn it off after installation.
2. Open ScreenLingo and choose **OCR models**. Select the source languages you expect, tap **Apply models** and wait for setup to finish.
3. Pick a target under **Translate to**. In **Service options**, use **Test translation** to check the provider. If Google asks for verification or returns HTTP 302, see the steps below.
4. Tap **Start translation**. Allow **Display over other apps**, return to ScreenLingo and approve the screen-sharing prompt. Allow notifications if you want a **Stop** button in the notification shade.
5. Open the screen you want to translate. To stop capture, tap **Stop** in the ScreenLingo notification or return to ScreenLingo and tap **Stop translation**.

This APK is development-signed for sideloading. If an older test build was signed with a different key, Android can reject an in-place update. Uninstalling the older build before installing removes its downloaded models and settings. Try a normal update first.

### Google verification or HTTP 302 on Android

1. Stop translation.
2. Open **Service options**, select **Use MyMemory (no API key)** and leave **Source language** on **Auto-detect**.
3. Tap **Test translation**. When the test succeeds, tap **Apply** and start translation again.
4. If short labels are missed, choose the known **Source language** in the same dialog. MyMemory has a free usage limit and can reject some language pairs. You can switch to Google Cloud Translation Basic with your own key.

## Translation services and privacy

- Both apps use Google's key-free web service by default. It can rate-limit requests or ask for verification. For the official service, enable [Cloud Translation Basic](https://docs.cloud.google.com/translate/docs/setup) in your Google Cloud project. Open **Service options** and turn off **Use MyMemory** on Android if selected. Enter your Cloud API key, run **Test translation** and choose **Apply**. Google Cloud can incur charges. The apps keep keys entered in the UI in memory for the current session.
- Tesseract reads screenshots on your device. During translation, the selected online service receives recognized text. Pause capture before opening a screen with private information. On Windows, **Auto-detect (cloud)** is a separate optional mode that sends the captured area to Google Cloud Vision. It requires a Vision API key and can incur charges.
- Auto-detect reads the models you enable. Source OCR support and translation target support vary by model and provider. Short labels, tiny or stylized text, and mixed scripts on one line are harder to read. Captions can lag when the scene changes quickly. Protected screens and apps that block overlays can limit capture.

## Try the alpha

1. Open `OCR-Test.html` on the same device. The page has sample paragraphs for all 11 starter models and two optional models.
2. Set the target to **English** and enable the OCR models for the samples you want to test. Confirm that captions appear over two or more different languages without changing the source setting. On Android, scroll the page to see more samples.
3. Try a second target, then stop and restart translation. On Android, also rotate the phone and check caption placement. On Windows, try a selected region and confirm that you can click through the captions.
4. For a bug report, include your OS version, target language, enabled OCR models, selected translation service, exact status message and steps to reproduce. Use the sample page for screenshots when possible.

## Build from source

Clone or download the source, then run these commands from the project folder in PowerShell 7 on Windows. The Android build reads the shared catalogs from `Windows/Source`, so keep the directory layout intact.

```powershell
& .\Windows\Source\Build.ps1 -OutputDirectory .\build\Windows
```

The Windows script uses the x64 .NET Framework compiler included on Windows 11. For Android, install **JDK 17**, **Android SDK Platform 36** and **Build Tools 36.0.0**. Set `$sdk` and `$jdk` to their installation directories.

```powershell
$output = Join-Path (Get-Location).Path 'build\Android'
New-Item -ItemType Directory -Path $output -Force | Out-Null
& .\Android\Build-Android.ps1 -Sdk $sdk -Jdk $jdk `
    -Output (Join-Path $output 'ScreenLingo.apk') `
    -Keystore (Join-Path $output 'screenlingo-development.p12')
```

The Android script creates a development key when the keystore path is new. Keep the signing keystore private. Android requires a matching signing key for an in-place update.

Check **Product version** in the Windows EXE's **Properties → Details** or the version under Android's **App info**. Both report **v0.1.0-alpha1**. Windows also shows the numeric **File version** as **0.1.0.0**.

The release page lists the SHA-256 digests of both downloads.

To check the files from PowerShell, run the following from the folder containing both downloads and compare the hashes with the values on the release page.

```powershell
Get-FileHash -Algorithm SHA256 .\ScreenLingo.exe, .\ScreenLingo.apk
```

### Dependencies

- [Tesseract and tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast)
- [Tesseract Windows runtime package](https://www.nuget.org/packages/Tesseract/5.2.0)
- [Tesseract.js](https://github.com/naptha/tesseract.js)
- [Franc language identification](https://github.com/wooorm/franc) ships in the Android app. Its license is included in `Android/Source/assets/language-id.js`.
- [MyMemory usage limits](https://mymemory.translated.net/doc/usagelimits.php)

