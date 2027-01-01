#include "sidmix_bridge.h"

#include <atomic>
#include <cstdio>
#include <cstring>
#include <memory>
#include <thread>

#include "miniaudio.h"

namespace
{
    constexpr ma_uint32 Channels = 2;

    // miniaudio compares all bytes of an opaque ma_device_id. Qualify it
    // with its backend and omit trailing zeroes. A friendly name need not
    // be unique, and the index changes when a headset is unplugged.
    SidMixEndpoint describe(ma_backend backend, const ma_device_info& info)
    {
        SidMixEndpoint result{};
        static_assert(2 * sizeof(ma_device_id) + 32 <= sizeof(result.id));
        std::snprintf(result.id, 32, "%s:", ma_get_backend_name(backend));
        auto* out = result.id + std::strlen(result.id);
        auto* bytes = reinterpret_cast<const unsigned char*>(&info.id);
        size_t length = sizeof(info.id);
        while (length && !bytes[length - 1]) --length;
        constexpr char hex[] = "0123456789abcdef";
        for (size_t i = 0; i < length; ++i)
        {
            *out++ = hex[bytes[i] >> 4];
            *out++ = hex[bytes[i] & 15];
        }
        std::snprintf(result.name, sizeof(result.name), "%s", info.name);
        result.isDefault = info.isDefault;
        return result;
    }

    bool silent(ma_backend backend, const ma_device_id& id)
    {
        return (backend == ma_backend_pulseaudio && !std::strcmp(id.pulse, "auto_null")) ||
               (backend == ma_backend_alsa && !std::strcmp(id.alsa, "null"));
    }

    struct Audio
    {
        ma_context context{};
        ma_device device{};
        ma_pcm_rb ring{};
        bool contextReady = false, deviceReady = false, ringReady = false;
        // One callback writer. Count callbacks and missing stereo frames in a
        // single snapshot so polling never attributes a gap to the next event.
        std::atomic<uint64_t> starvation{0};
        std::atomic<bool> playing{false}, inCallback{false};

        ~Audio()
        {
            disconnect();
            if (ringReady) ma_pcm_rb_uninit(&ring);
        }

        void disconnect()
        {
            playing = false;
            if (deviceReady) ma_device_uninit(&device);
            if (contextReady) ma_context_uninit(&context);
            contextReady = deviceReady = false;
        }

        static void onData(ma_device* device, void* output, const void*, ma_uint32 frames)
        {
            auto* self = static_cast<Audio*>(device->pUserData);
            auto* target = static_cast<float*>(output);
            // First the one, then the other: stop() looks at them the other way round
            // and so never empties the ring while it is read.
            self->inCallback = true;
            if (self->playing)
                self->read(target, frames);
            else
                std::memset(target, 0, frames * Channels * sizeof(float));
            self->inCallback = false;
        }

        void read(float* target, ma_uint32 frames)
        {
            // Twice at most: the free part of a ring may wrap around its end.
            while (frames > 0)
            {
                ma_uint32 count = frames;
                void* source = nullptr;
                if (ma_pcm_rb_acquire_read(&ring, &count, &source) != MA_SUCCESS || count == 0)
                    break;
                std::memcpy(target, source, count * Channels * sizeof(float));
                ma_pcm_rb_commit_read(&ring, count);
                target += count * Channels;
                frames -= count;
            }
            if (frames > 0)
            {
                // Silence for what is missing.
                std::memset(target, 0, frames * Channels * sizeof(float));
                const uint64_t old = starvation.load(std::memory_order_relaxed);
                const uint64_t count = (old >> 32) + 1;
                starvation.store((count << 32) | static_cast<uint32_t>(old + frames), std::memory_order_relaxed);
            }
        }

        bool connect(ma_backend backend, ma_uint32 sampleRate, const char* id)
        {
            if (ma_context_init(&backend, 1, nullptr, &context) != MA_SUCCESS)
                return false;
            contextReady = true;
            ma_device_config config = ma_device_config_init(ma_device_type_playback);
            config.playback.format = ma_format_f32;
            config.playback.channels = Channels;
            config.sampleRate = sampleRate;
            config.dataCallback = &Audio::onData;
            config.pUserData = this;
            if (*id || backend == ma_backend_pulseaudio)
            {
                ma_device_info* list = nullptr;
                ma_uint32 count = 0;
                if (ma_context_get_devices(&context, &list, &count, nullptr, nullptr) != MA_SUCCESS)
                    return false;
                for (ma_uint32 i = 0; i < count; ++i)
                {
                    if (!*id && list[i].isDefault && silent(backend, list[i].id))
                        return false;
                    if (*id && !silent(backend, list[i].id) && !std::strcmp(describe(backend, list[i]).id, id))
                        config.playback.pDeviceID = &list[i].id;
                }
                if (*id && !config.playback.pDeviceID)
                    return false;
            }
            if (ma_device_init(&context, &config, &device) != MA_SUCCESS)
                return false;
            deviceReady = true;
            // Some backends prime a device before start returns. Until it
            // succeeds, give them silence and leave every queued frame intact.
            return ma_device_start(&device) == MA_SUCCESS;
        }
    };
}

int32_t sidmix_abi_version(void) { return SIDMIX_ABI_VERSION; }

int32_t sidmix_audio_devices(SidMixEndpoint* devices, int32_t capacity)
{
    // Prefer a single backend to listing each physical device several times.
    for (int candidate = 0; candidate < static_cast<int>(ma_backend_null); ++candidate)
    {
        const auto backend = static_cast<ma_backend>(candidate);
        ma_context context{};
        if (backend == ma_backend_custom || ma_context_init(&backend, 1, nullptr, &context) != MA_SUCCESS)
            continue;
        ma_device_info* list = nullptr;
        ma_uint32 count = 0;
        int32_t found = 0;
        if (ma_context_get_devices(&context, &list, &count, nullptr, nullptr) == MA_SUCCESS)
            for (ma_uint32 i = 0; i < count; ++i)
            {
                if (silent(backend, list[i].id)) continue;
                if (found < capacity) devices[found] = describe(backend, list[i]);
                ++found;
            }
        ma_context_uninit(&context);
        if (found) return found;
    }
    return 0;
}

SidMixAudio sidmix_audio_open(int32_t bufferFrames)
{
    auto audio = std::make_unique<Audio>();
    audio->ringReady = ma_pcm_rb_init(ma_format_f32, Channels, static_cast<ma_uint32>(bufferFrames), nullptr, nullptr, &audio->ring) == MA_SUCCESS;
    if (!audio->ringReady)
        return nullptr;
    return audio.release();
}

// The device is started once and then runs until it is closed: started again after a
// stop, PulseAudio's hung.
int32_t sidmix_audio_start(SidMixAudio handle, int32_t sampleRate, const char* id)
{
    auto* audio = static_cast<Audio*>(handle);
    if (!audio->deviceReady)
    {
        // Never feed the clock-only null backend. The owner will retry
        // without advancing the playhead if no real device can start.
        for (int candidate = 0; candidate < static_cast<int>(ma_backend_null); ++candidate)
        {
            const auto backend = static_cast<ma_backend>(candidate);
            if (backend == ma_backend_custom) continue;
            if (*id && std::strncmp(id, ma_get_backend_name(backend), std::strlen(ma_get_backend_name(backend))))
                continue;
            if (audio->connect(backend, static_cast<ma_uint32>(sampleRate), id)) break;
            audio->disconnect();
        }
    }
    if (!audio->deviceReady || !ma_device_is_started(&audio->device))
    {
        audio->disconnect();
        return -1;
    }
    audio->playing = true;
    return 0;
}

void sidmix_audio_disconnect(SidMixAudio handle)
{
    static_cast<Audio*>(handle)->disconnect();
}

int32_t sidmix_audio_stop(SidMixAudio handle)
{
    auto* audio = static_cast<Audio*>(handle);
    audio->playing = false;
    while (audio->inCallback)
        std::this_thread::yield();
    int32_t discarded = sidmix_audio_queued(handle);
    ma_pcm_rb_reset(&audio->ring);
    return discarded;
}

int32_t sidmix_audio_write(SidMixAudio handle, const float* stereo, int32_t frames)
{
    auto* audio = static_cast<Audio*>(handle);
    int32_t done = 0;
    while (done < frames)
    {
        auto count = static_cast<ma_uint32>(frames - done);
        void* target = nullptr;
        if (ma_pcm_rb_acquire_write(&audio->ring, &count, &target) != MA_SUCCESS || count == 0)
            break;
        std::memcpy(target, stereo + done * static_cast<int32_t>(Channels), count * Channels * sizeof(float));
        ma_pcm_rb_commit_write(&audio->ring, count);
        done += static_cast<int32_t>(count);
    }
    return done;
}

int32_t sidmix_audio_queued(SidMixAudio handle) { return static_cast<int32_t>(ma_pcm_rb_available_read(&static_cast<Audio*>(handle)->ring)); }
uint64_t sidmix_audio_starvation(SidMixAudio handle) { return static_cast<Audio*>(handle)->starvation.load(std::memory_order_relaxed); }
int32_t sidmix_audio_underruns(SidMixAudio handle) { return static_cast<int32_t>(sidmix_audio_starvation(handle) >> 32); }
void sidmix_audio_close(SidMixAudio handle) { delete static_cast<Audio*>(handle); }
