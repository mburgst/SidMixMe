cmake_minimum_required(VERSION 3.24)
project(sidmixbridge LANGUAGES C CXX)

if (NOT CMAKE_BUILD_TYPE AND NOT CMAKE_CONFIGURATION_TYPES)
    set(CMAKE_BUILD_TYPE Release CACHE STRING "Build type" FORCE)
endif()

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

include(FetchContent)
# Sources only: miniaudio is compiled into the bridge.
FetchContent_Declare(miniaudio
    GIT_REPOSITORY https://github.com/mackron/miniaudio.git
    GIT_TAG 0.11.26
    GIT_SHALLOW TRUE
    SOURCE_SUBDIR sources-only)
FetchContent_MakeAvailable(miniaudio)

add_library(sidmixbridge SHARED src/audio.cpp src/miniaudio_impl.c)
target_include_directories(sidmixbridge SYSTEM PRIVATE ${miniaudio_SOURCE_DIR})
target_compile_definitions(sidmixbridge PRIVATE
    MA_NO_DECODING MA_NO_ENCODING MA_NO_GENERATION MA_NO_RESOURCE_MANAGER MA_NO_NODE_GRAPH MA_NO_ENGINE)
target_compile_options(sidmixbridge PRIVATE -Wall -Wextra)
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
