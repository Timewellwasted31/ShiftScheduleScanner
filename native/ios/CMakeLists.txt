cmake_minimum_required(VERSION 3.20)
project(OpenCvSharpExternIos CXX)
set(CMAKE_CXX_STANDARD 17)
# OPENCV_FRAMEWORK_DIR holds opencv2.framework from the official OpenCV iOS package (a static framework).
set(S ${OPENCVSHARP_SRC})
# Only the modules the scanner uses (core, imgproc, imgcodecs) plus the std helpers: the same set as Android.
add_library(OpenCvSharpExtern SHARED ${S}/core.cpp ${S}/imgproc.cpp ${S}/imgcodecs.cpp ${S}/std_string.cpp ${S}/std_vector.cpp)
target_compile_definitions(OpenCvSharpExtern PRIVATE NO_CONTRIB NO_HIGHGUI NO_STITCHING NO_VIDEO NO_ML NO_ICONV=1)
target_include_directories(OpenCvSharpExtern PRIVATE ${S})
target_compile_options(OpenCvSharpExtern PRIVATE -F${OPENCV_FRAMEWORK_DIR})
target_link_options(OpenCvSharpExtern PRIVATE -F${OPENCV_FRAMEWORK_DIR})
target_link_libraries(OpenCvSharpExtern PRIVATE
  "-framework opencv2" "-framework Accelerate" "-framework CoreGraphics" "-framework CoreFoundation"
  "-framework Foundation" "-framework ImageIO" "-framework UIKit" "-framework CoreImage" "-framework QuartzCore" z c++)
# A dynamic framework: .NET for iOS finds a P/Invoke library named OpenCvSharpExtern as
# Frameworks/OpenCvSharpExtern.framework/OpenCvSharpExtern inside the app.
set_target_properties(OpenCvSharpExtern PROPERTIES
  FRAMEWORK TRUE
  FRAMEWORK_VERSION A
  MACOSX_FRAMEWORK_IDENTIFIER com.shiftschedulescanner.opencvsharpextern
  MACOSX_FRAMEWORK_BUNDLE_VERSION 1
  MACOSX_FRAMEWORK_SHORT_VERSION_STRING 4.14.0
  XCODE_ATTRIBUTE_CODE_SIGNING_ALLOWED NO
  XCODE_ATTRIBUTE_ONLY_ACTIVE_ARCH NO
  XCODE_ATTRIBUTE_SKIP_INSTALL NO)
