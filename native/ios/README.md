# OpenCvSharp native library for iPhone

OpenCvSharp ships no iOS native library, so `OpenCvSharpExtern.xcframework` is built here the same way
as the Android one: OpenCvSharp's wrapper sources (tag `4.14.0.20261127`) for `core`, `imgproc` and
`imgcodecs`, linked against the official OpenCV `4.14.0` iOS framework, as a dynamic framework for
arm64 iPhones (iOS 15+).

It can only be built on a Mac with Xcode and CMake: run `native/ios/build.sh`. The app project picks
the result up automatically when it exists. The GitHub Actions workflow `.github/workflows/ios.yml`
does both steps on a cloud Mac and produces an unsigned `.ipa`.

**Status:** built by the workflow on GitHub's macOS 26 image (default Xcode 26) and embedded in the
app as `Frameworks/OpenCvSharpExtern.framework`. Not yet run on an iPhone.
