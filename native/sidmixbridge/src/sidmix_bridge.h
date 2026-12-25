#pragma once

#include <stdint.h>

#if defined(_WIN32)
    #define SIDMIX_API extern "C" __declspec(dllexport)
#else
    #define SIDMIX_API extern "C" __attribute__((visibility("default")))
#endif

// Bumped whenever a struct or an export changes. The managed side checks it once.
#define SIDMIX_ABI_VERSION 2

/// One write to a SID register. cycle counts C64 clocks from the reset of the chips.
typedef struct SidMixWrite
{
    int64_t cycle;
    uint8_t chip;
    uint8_t reg;
    uint8_t value;
    uint8_t reserved[5];
} SidMixWrite;

typedef struct SidMixRecordingInfo
{
    double cpuHz;
    int64_t startCycle;     // the tune starts here; before it lies the power-on delay
    int64_t endCycle;
    int64_t writeCount;
    int32_t chips;
    int32_t models[3];      // 0 MOS6581, 1 MOS8580
    int32_t hasOpl;         // the tune also uses an FM chip, which is not recorded
    int32_t songs;
    int32_t song;
    int32_t reserved;
} SidMixRecordingInfo;

typedef void* SidMixRecording;

SIDMIX_API int32_t sidmix_abi_version(void);

/// The reason the last call on this thread failed.
SIDMIX_API const char* sidmix_last_error(void);

/// Runs a tune without sound and records what it writes to its SID chips.
/// ROMs may be null. song 0 means the tune's own start song. cancel, when given,
/// is polled and stops the recording when it becomes non-zero. Null on failure.
SIDMIX_API SidMixRecording sidmix_record(
    const uint8_t* sid, int32_t sidLength, int32_t song, double seconds,
    const uint8_t* kernal, const uint8_t* basic, const uint8_t* chargen,
    const volatile int32_t* cancel);

SIDMIX_API void sidmix_recording_info(SidMixRecording recording, SidMixRecordingInfo* info);
SIDMIX_API const SidMixWrite* sidmix_recording_writes(SidMixRecording recording);
SIDMIX_API void sidmix_recording_free(SidMixRecording recording);

/// Plays the writes of one chip and returns the 16-bit mono samples between
/// startCycle and endCycle. voices has a bit for each voice that is heard; the
/// others keep running silently, so that sync and ring modulation still work.
/// progress, when given, always holds the number of samples done so far.
/// Returns the number of samples, or a negative value on failure (-2: cancelled).
SIDMIX_API int64_t sidmix_render(
    const SidMixWrite* writes, int64_t writeCount,
    double cpuHz, int64_t startCycle, int64_t endCycle,
    int32_t chip, int32_t model, uint32_t voices, int32_t sampleRate,
    int16_t* output, int64_t capacity,
    const volatile int32_t* cancel, volatile int64_t* progress);

/// The same tune through libsidplayfp's own playback, to check the recording
/// against. The first chip's mono mix.
SIDMIX_API int64_t sidmix_reference(
    const uint8_t* sid, int32_t sidLength, int32_t song, int32_t sampleRate,
    const uint8_t* kernal, const uint8_t* basic, const uint8_t* chargen,
    int16_t* output, int64_t capacity);

/// Plays a tune directly, for listening to it before it is added. Mono.
typedef void* SidMixPreview;
SIDMIX_API SidMixPreview sidmix_preview_open(
    const uint8_t* sid, int32_t sidLength, int32_t song, int32_t sampleRate,
    const uint8_t* kernal, const uint8_t* basic, const uint8_t* chargen);
/// Fills the buffer and returns the number of samples, fewer only on failure.
SIDMIX_API int32_t sidmix_preview_read(SidMixPreview preview, int16_t* output, int32_t count);
SIDMIX_API void sidmix_preview_close(SidMixPreview preview);

/// The output device: float stereo, fed through a ring buffer, so that a pause of
/// the caller's garbage collector is not heard. One thread writes; open, start,
/// stop and close must not overlap.
typedef void* SidMixAudio;
SIDMIX_API SidMixAudio sidmix_audio_open(int32_t sampleRate, int32_t bufferFrames);
SIDMIX_API int32_t sidmix_audio_start(SidMixAudio audio);
/// Stops the device and drops what is still queued.
SIDMIX_API void sidmix_audio_stop(SidMixAudio audio);
/// Queues frames and returns how many fitted.
SIDMIX_API int32_t sidmix_audio_write(SidMixAudio audio, const float* stereo, int32_t frames);
SIDMIX_API int32_t sidmix_audio_queued(SidMixAudio audio);
/// How often the device found too little in the buffer.
SIDMIX_API int32_t sidmix_audio_underruns(SidMixAudio audio);
SIDMIX_API const char* sidmix_audio_backend(SidMixAudio audio);
SIDMIX_API void sidmix_audio_close(SidMixAudio audio);
