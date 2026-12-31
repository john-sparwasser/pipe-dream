// Pulsar's stock C binding has no group sizes, instrument address or effect compiler.
#include "internal.hpp"
#include <algorithm>

#ifdef _WIN32
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

// Caller owns the output. Return -1 to let Pipe Dream diagnose unsupported syntax.
static int copy_bytes(const pulsar::Bytes &bytes, unsigned char *out, size_t capacity) {
    if (bytes.size() > capacity) return -1;
    std::copy(bytes.begin(), bytes.end(), out);
    return static_cast<int>(bytes.size());
}

// Use the same macro expansion for the editor syntax tree and the linked song.
EXPORT int pd_expand(const char *text, unsigned char *out, size_t capacity) noexcept {
    try {
        auto expanded = pulsar::preprocess(text);
        if (expanded.size() <= capacity) std::copy(expanded.begin(), expanded.end(), out);
        return static_cast<int>(expanded.size());
    } catch (...) {
        return -1;
    }
}

EXPORT int pd_song_v1(const char *text, int address, const char *names, const int *sizes,
                   int count, unsigned char *out, size_t capacity, int *instruments, int *echo_disabled) noexcept {
    try {
        pulsar::GroupSizes groups;
        pulsar::GroupFiles files;
        auto next = [&]() {
            std::string value(names);
            names += value.size() + 1;
            return value;
        };
        for (int i = 0; i < count; ++i) {
            if (sizes[i] < 0 || sizes[i] > 256) return -1;
            auto group = next();
            groups[group] = sizes[i];
            if (*names++) {
                auto &entries = files[group];
                entries.clear();
                for (int j = 0; j < sizes[i]; ++j) entries.push_back(next());
            }
        }
        auto song = pulsar::compile(text, groups, files);
        auto bytes = song.link(address);
        *echo_disabled = song.echo_disabled;
        *instruments = address + song.instruments;
        return copy_bytes(bytes, out, capacity);
    } catch (...) {
        return -1;
    }
}

EXPORT int pd_effect(const char *text, int no_end, unsigned char *out, size_t capacity) noexcept {
    try {
        return copy_bytes(pulsar::compile_effect(text, no_end != 0), out, capacity);
    } catch (...) {
        return -1;
    }
}
