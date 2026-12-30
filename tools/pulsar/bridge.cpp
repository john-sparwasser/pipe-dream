// Pulsar's stock C binding has no group sizes, instrument address or effect compiler.
#include <pulsar/music.hpp>
#include <algorithm>
#include <cstring>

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

EXPORT int pd_song(const char *text, int address, const char *names, const int *sizes,
                   int count, unsigned char *out, size_t capacity, int *instruments) noexcept {
    try {
        pulsar::GroupSizes groups;
        for (int i = 0; i < count; ++i) {
            if (sizes[i] < 0 || sizes[i] > 256) return -1;
            groups[names] = sizes[i];
            names += std::strlen(names) + 1;
        }
        auto song = pulsar::compile(text, groups);
        auto bytes = song.link(address);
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
