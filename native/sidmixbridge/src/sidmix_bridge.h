#pragma once

#include <stdint.h>

#if defined(_WIN32)
    #define SIDMIX_API extern "C" __declspec(dllexport)
#else
    #define SIDMIX_API extern "C" __attribute__((visibility("default")))
#endif

// ABI 5 contains only audio device operations.
#define SIDMIX_ABI_VERSION 5
SIDMIX_API int32_t sidmix_abi_version(void);

/// UTF-8. IDs identify endpoints across enumeration order changes.
typedef struct SidMixEndpoint
{
    char id[544];
    char name[256];
    int32_t isDefault;
} SidMixEndpoint;

/// Returns the total number of playback endpoints and fills up to capacity.
SIDMIX_API int32_t sidmix_audio_devices(SidMixEndpoint* devices, int32_t capacity);

/// Float stereo ring buffer. One thread owns the handle. Only the device
/// callback reads it. Detaching a device never discards unplayed frames.
typedef void* SidMixAudio;
SIDMIX_API SidMixAudio sidmix_audio_open(int32_t bufferFrames);
/// Empty ID for the system default. Returns zero on success.
SIDMIX_API int32_t sidmix_audio_start(SidMixAudio audio, int32_t sampleRate, const char* id);
SIDMIX_API void sidmix_audio_disconnect(SidMixAudio audio);
/// Stops playback, returning the number of frames discarded.
SIDMIX_API int32_t sidmix_audio_stop(SidMixAudio audio);
/// Queues frames and returns how many fitted.
SIDMIX_API int32_t sidmix_audio_write(SidMixAudio audio, const float* stereo, int32_t frames);
SIDMIX_API int32_t sidmix_audio_queued(SidMixAudio audio);
/// How often the device found too little in the buffer.
SIDMIX_API int32_t sidmix_audio_underruns(SidMixAudio audio);
/// High 32 bits: underrun count. Low 32 bits: missing frames modulo 2^32.
SIDMIX_API uint64_t sidmix_audio_starvation(SidMixAudio audio);
SIDMIX_API void sidmix_audio_close(SidMixAudio audio);
