# vsthost.dll (#110): Drumpilot's VST3 instrument host, a C API over the VST 3 SDK's hosting classes (SDK 3.8+, MIT).
# Built by build.ps1, which fetches the SDK; the DLL is checked in at src/Drumpilot.Audio/Native/vsthost.dll.
cmake_minimum_required(VERSION 3.25)
project(vsthost CXX)

# The C runtime linked in: users need no Visual C++ redistributable.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded")

set(SMTG_ENABLE_VST3_PLUGIN_EXAMPLES OFF CACHE BOOL "" FORCE)
set(SMTG_ENABLE_VST3_HOSTING_EXAMPLES OFF CACHE BOOL "" FORCE)
set(SMTG_ENABLE_VSTGUI_SUPPORT OFF CACHE BOOL "" FORCE)
set(SMTG_RUN_VST_VALIDATOR OFF CACHE BOOL "" FORCE)
set(SMTG_CREATE_PLUGIN_LINK OFF CACHE BOOL "" FORCE)
set(SMTG_USE_STATIC_CRT ON CACHE BOOL "" FORCE)
add_subdirectory(${VST3_SDK} vst3sdk EXCLUDE_FROM_ALL)

add_library(vsthost SHARED
    vsthost.cpp
    ${VST3_SDK}/public.sdk/source/vst/hosting/module_win32.cpp
    ${VST3_SDK}/public.sdk/source/vst/hosting/plugprovider.cpp
    ${VST3_SDK}/public.sdk/source/common/memorystream.cpp
)
target_compile_features(vsthost PRIVATE cxx_std_17)
target_link_libraries(vsthost PRIVATE sdk_hosting)
