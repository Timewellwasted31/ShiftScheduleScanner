#!/bin/sh
# Builds libOpenCvSharpExtern.so for one Android ABI. Usage: build.sh <abi>
set -e
ABI=$1
SDK="$LOCALAPPDATA/Android/Sdk"
NDK="$SDK/ndk/28.2.13676358"
CMAKE="$SDK/cmake/3.22.1/bin/cmake.exe"
NINJA="$SDK/cmake/3.22.1/bin/ninja.exe"
HERE=$(cd "$(dirname "$0")" && pwd)
SRC="$HERE/../src/opencvsharp-4.14.0.20261127/src/OpenCvSharpExtern"
OCV="$HERE/../sdk/OpenCV-android-sdk/sdk/native/jni"
OUT="$HERE/build-$ABI"
"$CMAKE" -S "$HERE" -B "$OUT" -G Ninja -DCMAKE_MAKE_PROGRAM="$NINJA" \
  -DCMAKE_TOOLCHAIN_FILE="$NDK/build/cmake/android.toolchain.cmake" \
  -DANDROID_ABI=$ABI -DANDROID_PLATFORM=android-24 -DANDROID_STL=c++_static \
  -DCMAKE_BUILD_TYPE=Release -DOpenCV_DIR="$OCV" -DOPENCVSHARP_SRC="$SRC"
"$CMAKE" --build "$OUT" -j 8
ls -la "$OUT/libOpenCvSharpExtern.so"
