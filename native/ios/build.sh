#!/bin/sh
# Builds native/ios/OpenCvSharpExtern.xcframework (iPhone, arm64) on a Mac with Xcode and CMake.
# Mirrors native/android: OpenCvSharp's wrapper sources linked against the official OpenCV build.
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
OPENCV_VERSION=4.14.0
OPENCVSHARP_TAG=4.14.0.20261127
WORK="$HERE/work"
mkdir -p "$WORK" && cd "$WORK"

if [ ! -d opencv2.framework ]; then
  curl -fL -o opencv-ios.zip "https://github.com/opencv/opencv/releases/download/$OPENCV_VERSION/opencv-$OPENCV_VERSION-ios-framework.zip"
  unzip -q opencv-ios.zip
fi
if [ ! -d "opencvsharp-$OPENCVSHARP_TAG" ]; then
  curl -fL -o opencvsharp.tar.gz "https://github.com/shimat/opencvsharp/archive/refs/tags/$OPENCVSHARP_TAG.tar.gz"
  tar xzf opencvsharp.tar.gz
fi
# The official package is either opencv2.framework or opencv2.xcframework; find the iPhone slice.
FW=$(find "$WORK" -type d -name opencv2.framework | grep -v -i simulator | head -1)
[ -n "$FW" ] || { echo "opencv2.framework not found in the OpenCV package"; exit 1; }

cmake -S "$HERE" -B "$WORK/build" -G Xcode \
  -DCMAKE_SYSTEM_NAME=iOS -DCMAKE_OSX_ARCHITECTURES=arm64 -DCMAKE_OSX_DEPLOYMENT_TARGET=15.0 \
  -DOPENCV_FRAMEWORK_DIR="$(dirname "$FW")" \
  -DOPENCVSHARP_SRC="$WORK/opencvsharp-$OPENCVSHARP_TAG/src/OpenCvSharpExtern"
cmake --build "$WORK/build" --config Release -- -sdk iphoneos

rm -rf "$HERE/OpenCvSharpExtern.xcframework"
xcodebuild -create-xcframework \
  -framework "$WORK/build/Release-iphoneos/OpenCvSharpExtern.framework" \
  -output "$HERE/OpenCvSharpExtern.xcframework"
ls -la "$HERE/OpenCvSharpExtern.xcframework"
