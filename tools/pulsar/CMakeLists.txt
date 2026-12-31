cmake_minimum_required(VERSION 3.25)
project(pipe_pulsar LANGUAGES CXX)
add_library(pipe_pulsar SHARED bridge.cpp
    "${PULSAR_SRC}/src/compiler.cpp"
    "${PULSAR_SRC}/src/input.cpp")
target_include_directories(pipe_pulsar PRIVATE "${PULSAR_SRC}/include" "${PULSAR_SRC}/src")
target_compile_features(pipe_pulsar PRIVATE cxx_std_23)
if(MSVC)
    set_property(TARGET pipe_pulsar PROPERTY MSVC_RUNTIME_LIBRARY MultiThreaded)
endif()
install(TARGETS pipe_pulsar RUNTIME DESTINATION . LIBRARY DESTINATION .)
