# OpenCvSharp native library for Android

OpenCvSharp ships no Android native library, so `arm64-v8a/libOpenCvSharpExtern.so` is built here from
the official sources:

- OpenCvSharp source, tag `4.14.0.20261127` (matches the `OpenCvSharp4` NuGet package)
- OpenCV `4.14.0` official Android SDK (`opencv-4.14.0-android-sdk.zip`), linked statically
- Android NDK `28.2.13676358`, CMake `3.22.1` (Android SDK packages), API level 24, `c++_static`

Only the modules the scanner uses are compiled (`core`, `imgproc`, `imgcodecs` and the std helpers,
with `NO_CONTRIB`, `NO_HIGHGUI`, `NO_VIDEO`, `NO_ML`, `NO_STITCHING`). The result depends only on
Android system libraries (`liblog`, `libz`, `libc`, `libdl`, `libm`) and is 16 KB page aligned.

To rebuild: put the two downloads next to `build/` as `../sdk/OpenCV-android-sdk` and
`../src/opencvsharp-4.14.0.20261127` (see `build.sh`), run `build.sh arm64-v8a`, then strip with
the NDK's `llvm-strip --strip-unneeded`.

x86_64 is not shipped: the Tesseract Android package only contains ARM code, and x86_64 emulators run
the arm64 APK through Android's ARM translation.
