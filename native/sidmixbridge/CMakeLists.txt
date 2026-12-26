cmake_minimum_required(VERSION 3.24)
project(sidmixbridge LANGUAGES C CXX)

if (NOT CMAKE_BUILD_TYPE AND NOT CMAKE_CONFIGURATION_TYPES)
    set(CMAKE_BUILD_TYPE Release CACHE STRING "Build type" FORCE)
endif()

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

find_package(PkgConfig REQUIRED)
pkg_check_modules(SIDPLAYFP REQUIRED IMPORTED_TARGET libsidplayfp>=3.2)
pkg_check_modules(LIBRESIDFP REQUIRED IMPORTED_TARGET libresidfp>=1.3.1)

include(FetchContent)
# Sources only: miniaudio is compiled into the bridge.
FetchContent_Declare(miniaudio
    GIT_REPOSITORY https://github.com/mackron/miniaudio.git
    GIT_TAG 0.11.26
    GIT_SHALLOW TRUE
    SOURCE_SUBDIR sources-only)
FetchContent_MakeAvailable(miniaudio)

# The recorder derives from libsidplayfp's sidemu, which is not among the installed
# headers. Its layout must be the one of the linked library, so the sources are
# fetched at exactly the installed version unless a checkout is given.
set(SIDPLAYFP_SOURCE_DIR "" CACHE PATH "Sources of the installed libsidplayfp")
if (NOT SIDPLAYFP_SOURCE_DIR)
    FetchContent_Declare(sidplayfp_sources
        GIT_REPOSITORY https://github.com/libsidplayfp/libsidplayfp.git
        GIT_TAG "v${SIDPLAYFP_VERSION}"
        GIT_SHALLOW TRUE
        GIT_SUBMODULES ""
        SOURCE_SUBDIR headers-only)
    FetchContent_MakeAvailable(sidplayfp_sources)
    set(SIDPLAYFP_SOURCES "${sidplayfp_sources_SOURCE_DIR}")
else()
    set(SIDPLAYFP_SOURCES "${SIDPLAYFP_SOURCE_DIR}")
endif()
file(READ "${SIDPLAYFP_SOURCES}/configure.ac" configure_ac)
set(source_version "")
foreach (part major minor level)
    string(REGEX MATCH "m4_define\\(\\[lib_${part}\\], \\[([0-9]+)\\]\\)" ignored "${configure_ac}")
    list(APPEND source_version "${CMAKE_MATCH_1}")
endforeach()
list(JOIN source_version "." source_version)
if (NOT source_version VERSION_EQUAL SIDPLAYFP_VERSION)
    message(FATAL_ERROR "The libsidplayfp sources are ${source_version}, the installed library is ${SIDPLAYFP_VERSION}.")
endif()

# SIDLite, the small chip emulation inside libsidplayfp, which hands out only whole tunes
# of it. The one header its configure would write is made here.
set(SIDLITE "${SIDPLAYFP_SOURCES}/src/builders/sidlite-builder/sidlite")
set(HAVE_BUILTIN_EXPECT 1)
configure_file("${SIDLITE}/sl_defs.h.in" "${CMAKE_CURRENT_BINARY_DIR}/sidlite/sl_defs.h" @ONLY)

add_library(sidmixbridge SHARED
    src/bridge.cpp
    src/audio.cpp
    src/chips.cpp
    src/miniaudio_impl.c
    ${SIDPLAYFP_SOURCES}/src/sidemu.cpp
    ${SIDLITE}/SID.cpp
    ${SIDLITE}/ADSR.cpp
    ${SIDLITE}/Filter.cpp
    ${SIDLITE}/WavGen.cpp)
set_source_files_properties(${SIDLITE}/SID.cpp ${SIDLITE}/ADSR.cpp ${SIDLITE}/Filter.cpp ${SIDLITE}/WavGen.cpp
    PROPERTIES COMPILE_OPTIONS "-w")
target_include_directories(sidmixbridge PRIVATE "${CMAKE_CURRENT_BINARY_DIR}/sidlite")
target_include_directories(sidmixbridge PRIVATE src)
target_include_directories(sidmixbridge SYSTEM PRIVATE ${miniaudio_SOURCE_DIR})
# After the installed headers, which the public classes must come from.
target_include_directories(sidmixbridge SYSTEM PRIVATE ${SIDPLAYFP_SOURCES}/src)
# What configure would put into config.h for a C++17 compiler.
target_compile_definitions(sidmixbridge PRIVATE HAVE_CXX17
    MA_NO_DECODING MA_NO_ENCODING MA_NO_GENERATION MA_NO_RESOURCE_MANAGER MA_NO_NODE_GRAPH MA_NO_ENGINE)
target_compile_options(sidmixbridge PRIVATE -Wall -Wextra)
target_link_libraries(sidmixbridge PRIVATE PkgConfig::SIDPLAYFP PkgConfig::LIBRESIDFP)
set_target_properties(sidmixbridge PROPERTIES
    C_VISIBILITY_PRESET hidden
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN ON)
if (WIN32)
    set_target_properties(sidmixbridge PROPERTIES PREFIX "")
elseif (APPLE)
    set_target_properties(sidmixbridge PROPERTIES BUILD_RPATH "@loader_path" INSTALL_RPATH "@loader_path")
else()
    set_target_properties(sidmixbridge PROPERTIES INSTALL_RPATH "\$ORIGIN" BUILD_WITH_INSTALL_RPATH ON)
endif()

if (WIN32)
    target_link_libraries(sidmixbridge PRIVATE ole32 uuid avrt winmm)
elseif (APPLE)
    target_link_libraries(sidmixbridge PRIVATE "-framework CoreAudio" "-framework AudioToolbox" "-framework AudioUnit" "-framework CoreFoundation")
else()
    find_package(Threads REQUIRED)
    target_link_libraries(sidmixbridge PRIVATE Threads::Threads ${CMAKE_DL_LIBS} m)
endif()
