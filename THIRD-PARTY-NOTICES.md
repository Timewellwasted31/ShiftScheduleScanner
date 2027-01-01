# Third-party components

The repository and the Android app include or link these components. Each stays under its own licence.

| Component | Where | Licence |
| --- | --- | --- |
| Tesseract OCR English model (`tessdata_best`) | `tessdata/eng.traineddata`, bundled in the app | Apache 2.0 |
| Tesseract OCR and Leptonica | Windows: `Tesseract` NuGet package; Android: `TesseractOcrMaui` | Apache 2.0 / BSD 2-clause |
| OpenCV 4.14 | built into `native/android/arm64-v8a/libOpenCvSharpExtern.so` | Apache 2.0 |
| OpenCvSharp | NuGet package and the wrapper sources compiled into the same `.so` | Apache 2.0 |
| ZXing.Net | NuGet package; makes and reads the QR share code, on the device | Apache 2.0 |
| .NET and .NET MAUI | runtime and UI framework in the app | MIT |
| tesseract.js-core 6.1.2 (Tesseract and Leptonica compiled to WebAssembly) | `src/ShiftScanner.Web/wwwroot/ocr/`, the web app's text reader | Apache 2.0 |
| OpenCvSharp4.runtime.wasm (OpenCV 4.14 for WebAssembly) | NuGet package, linked into the web app | Apache 2.0 |

How the Android native library was built is in `native/android/README.md`.
