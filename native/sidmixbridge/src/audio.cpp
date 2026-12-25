#include "sidmix_bridge.h"

#include <atomic>
#include <cstring>
#include <memory>
#include <thread>

#include "miniaudio.h"

namespace
{
    constexpr ma_uint32 Channels = 2;

    struct Audio
    {
        ma_context context{};
        ma_device device{};
        ma_pcm_rb ring{};
        bool contextReady = false, deviceReady = false, ringReady = false;
        std::atomic<int32_t> underruns{0};
        std::atomic<bool> playing{false}, inCallback{false};

        ~Audio()
        {
            if (deviceReady) ma_device_uninit(&device);
            if (contextReady) ma_context_uninit(&context);
            if (ringReady) ma_pcm_rb_uninit(&ring);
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
                underruns.fetch_add(1, std::memory_order_relaxed);
            }
        }

        bool open(ma_uint32 sampleRate)
        {
            // Backend by backend, down to the null device: a backend can come up and
            // still have no device to open.
            for (int candidate = 0; candidate <= static_cast<int>(ma_backend_null); candidate++)
            {
                const auto backend = static_cast<ma_backend>(candidate);
                if (backend == ma_backend_custom || ma_context_init(&backend, 1, nullptr, &context) != MA_SUCCESS)
                    continue;
                contextReady = true;
                ma_device_config config = ma_device_config_init(ma_device_type_playback);
                config.playback.format = ma_format_f32;
                config.playback.channels = Channels;
                config.sampleRate = sampleRate;
                config.dataCallback = &Audio::onData;
                config.pUserData = this;
                if (ma_device_init(&context, &config, &device) == MA_SUCCESS)
                    return deviceReady = true;
                ma_context_uninit(&context);
                contextReady = false;
            }
            return false;
        }
    };
}

SidMixAudio sidmix_audio_open(int32_t sampleRate, int32_t bufferFrames)
{
    auto audio = std::make_unique<Audio>();
    audio->ringReady = ma_pcm_rb_init(ma_format_f32, Channels, static_cast<ma_uint32>(bufferFrames), nullptr, nullptr, &audio->ring) == MA_SUCCESS;
    if (!audio->ringReady || !audio->open(static_cast<ma_uint32>(sampleRate)))
        return nullptr;
    return audio.release();
}

// The device is started once and then runs until it is closed: started again after a
// stop, PulseAudio's hung.
int32_t sidmix_audio_start(SidMixAudio handle)
{
    auto* audio = static_cast<Audio*>(handle);
    audio->playing = true;
    return ma_device_is_started(&audio->device) ? 0 : ma_device_start(&audio->device);
}

void sidmix_audio_stop(SidMixAudio handle)
{
    auto* audio = static_cast<Audio*>(handle);
    audio->playing = false;
    while (audio->inCallback)
        std::this_thread::yield();
    ma_pcm_rb_reset(&audio->ring);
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
int32_t sidmix_audio_underruns(SidMixAudio handle) { return static_cast<Audio*>(handle)->underruns.load(std::memory_order_relaxed); }
const char* sidmix_audio_backend(SidMixAudio handle) { return ma_get_backend_name(static_cast<Audio*>(handle)->context.backend); }
void sidmix_audio_close(SidMixAudio handle) { delete static_cast<Audio*>(handle); }
