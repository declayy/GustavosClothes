cmake_minimum_required(VERSION 3.15)
project(gc_auth LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_library(gc_auth SHARED gc_auth.cpp)

# Static CRT so the DLL has no VC++ redistributable dependency on the user's machine.
if (MSVC)
    set_property(TARGET gc_auth PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded")
    target_compile_options(gc_auth PRIVATE /W3 /O2)
endif()

target_link_libraries(gc_auth PRIVATE bcrypt winhttp ole32 oleaut32 wbemuuid crypt32)

# Output: gc_auth.dll
set_target_properties(gc_auth PROPERTIES OUTPUT_NAME "gc_auth")
