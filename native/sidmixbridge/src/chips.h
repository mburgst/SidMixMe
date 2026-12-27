#pragma once

#include <cstdint>
#include <memory>

#include "sidmix_bridge.h"

/// libresidfp keeps the range and the capacitors of the 6581's filter once for the whole
/// process. Whoever runs a 6581 holds this meanwhile: chips with equal values run side by
/// side, others take turns. Changing the values takes a while, so hold it for some time,
/// but not for long: others may be waiting to be heard. Never hold two.
class FilterOf6581
{
public:
    explicit FilterOf6581(const SidMixSound* sound);
    ~FilterOf6581();
    FilterOf6581(const FilterOf6581&) = delete;
    FilterOf6581& operator=(const FilterOf6581&) = delete;
};

/// An emulated SID chip that turns register writes into 16-bit samples.
class Chip
{
public:
    virtual ~Chip() = default;
    virtual void write(uint8_t reg, uint8_t value) = 0;

    /// Runs for some cycles and returns the number of samples. At most StepCycles at a time.
    virtual int clock(unsigned int cycles, short* output) = 0;

    static constexpr unsigned int StepCycles = 3000;

    /// While someone holds the filter for this chip, it does not ask for it at every step.
    virtual void filterIsHeld(bool) {}

    /// @param voices a bit for each voice that is heard
    static std::unique_ptr<Chip> create(const SidMixSound* sound, bool is8580, uint32_t voices, double cpuHz, int sampleRate);
};
