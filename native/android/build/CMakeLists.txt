cmake_minimum_required(VERSION 3.18)
project(OpenCvSharpExternAndroid CXX)
set(CMAKE_CXX_STANDARD 17)
# Link OpenCV statically: one self-contained libOpenCvSharpExtern.so per ABI, no libopencv_java dependency.
set(OpenCV_STATIC ON)
find_package(OpenCV REQUIRED COMPONENTS core imgproc imgcodecs)
set(S ${OPENCVSHARP_SRC})
# Only the modules the scanner uses (core, imgproc, imgcodecs) plus the std helpers.
add_library(OpenCvSharpExtern SHARED ${S}/core.cpp ${S}/imgproc.cpp ${S}/imgcodecs.cpp ${S}/std_string.cpp ${S}/std_vector.cpp)
target_compile_definitions(OpenCvSharpExtern PRIVATE NO_CONTRIB NO_HIGHGUI NO_STITCHING NO_VIDEO NO_ML NO_ICONV=1)
target_include_directories(OpenCvSharpExtern PRIVATE ${OpenCV_INCLUDE_DIRS} ${S})
target_link_libraries(OpenCvSharpExtern PRIVATE ${OpenCV_LIBS} log z)
# 16 KB page alignment (required on newer Android devices).
target_link_options(OpenCvSharpExtern PRIVATE "-Wl,-z,max-page-size=16384")
