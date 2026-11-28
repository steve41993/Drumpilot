# Spike #188: a minimal VST3 host as a DLL with a C API, for P/Invoke from .NET.
# Configure with the VST 3 SDK (3.8+, MIT; not in this repository):
#   cmake -S . -B build -G "NMake Makefiles" -DCMAKE_BUILD_TYPE=Release -DVST3_SDK=<path to vst3sdk>
cmake_minimum_required(VERSION 3.25)
project(vsthost CXX)

set(SMTG_ENABLE_VST3_PLUGIN_EXAMPLES OFF CACHE BOOL "" FORCE)
set(SMTG_ENABLE_VST3_HOSTING_EXAMPLES OFF CACHE BOOL "" FORCE)
set(SMTG_ENABLE_VSTGUI_SUPPORT OFF CACHE BOOL "" FORCE)
set(SMTG_RUN_VST_VALIDATOR OFF CACHE BOOL "" FORCE)
set(SMTG_CREATE_PLUGIN_LINK OFF CACHE BOOL "" FORCE)
add_subdirectory(${VST3_SDK} vst3sdk EXCLUDE_FROM_ALL)

add_library(vsthost SHARED
    vsthost.cpp
    ${VST3_SDK}/public.sdk/source/vst/hosting/module_win32.cpp
    ${VST3_SDK}/public.sdk/source/vst/hosting/plugprovider.cpp
)
target_compile_features(vsthost PRIVATE cxx_std_17)
target_link_libraries(vsthost PRIVATE sdk_hosting gdiplus)
