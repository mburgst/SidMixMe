#include "chips.h"

#include <algorithm>
#include <cmath>
#include <condition_variable>
#include <mutex>
#include <stdexcept>

#include <residfp/residfp.h>

// Internal to libsidplayfp like sidemu.h, see CMakeLists.txt.
#include "builders/sidlite-builder/sidlite/SID.h"

namespace
{
    /// A silent voice loses its waveform and gate, and keeps test, ring and sync: that is
    /// all its neighbour hears of it.
    uint8_t heard(uint32_t voices, uint8_t reg, uint8_t value)
    {
        const bool silent = (reg == 0x04 && !(voices & 1u)) || (reg == 0x0b && !(voices & 2u)) || (reg == 0x12 && !(voices & 4u));
        return silent ? value & 0x0e : value;
    }

    double unit(double value) { return std::clamp(value, 0.0, 1.0); }

    SidMixSound usualFilter()
    {
        SidMixSound sound{};
        sound.range6581 = 0.5;
        return sound;
    }

    struct Turns
    {
        std::mutex mutex;
        std::condition_variable changed;
        std::unique_ptr<reSIDfp::residfp> setter;
        double range = -1;
        int caps = -1, running = 0;
        uint64_t next = 0, serving = 0;

        static Turns& all()
        {
            // Never destroyed: a rendering may outlive the end of the program's main function.
            static Turns* const one = new Turns;
            return *one;
        }
    };

    class ResidChip final : public Chip
    {
    public:
        ResidChip(const SidMixSound* sound, bool is8580, uint32_t voices, double cpuHz, int sampleRate) : voices_(voices), is8580_(is8580)
        {
            if (sound != nullptr)
                filter_ = *sound;
            const FilterOf6581 filter(&filter_);
            sid_.reset();
            if (!sid_.setChipModel(is8580 ? reSIDfp::CSG8580 : reSIDfp::MOS6581)
                || !sid_.setSamplingParameters(cpuHz, reSIDfp::RESAMPLE, sampleRate))
                throw std::runtime_error("The chip emulation refused its settings.");
            if (sound == nullptr)
                return;
            sid_.setFilter6581Curve(unit(sound->curve6581));
            sid_.setFilter8580Curve(unit(sound->curve8580));
            sid_.setCombinedWaveforms(sound->combinedWaveforms == 1 ? reSIDfp::WEAK : sound->combinedWaveforms == 2 ? reSIDfp::STRONG : reSIDfp::AVERAGE);
            sid_.setDacLeakage(unit(sound->dacLeakage));
            sid_.setOffset6581(unit(sound->offset6581));
            sid_.setDCBRes(unit(sound->dcBlocker));
            sid_.noiseLevel(std::clamp(sound->noiseLevel, 0, 8));
            sid_.enableStrongPS(sound->strongPulseSaw != 0);
            sid_.enableFilter(sound->filterOff == 0);
            // Only in the whole mix: every voice would bring its own copy.
            if (is8580 && sound->digiBoost != 0 && (voices & 7) == 7)
                sid_.input(-32768);
        }

        void write(uint8_t reg, uint8_t value) override
        {
            sid_.write(reg, heard(voices_, reg, value));
        }

        int clock(unsigned int cycles, short* output) override
        {
            if (is8580_ || held_)
                return sid_.clock(cycles, output);
            const FilterOf6581 filter(&filter_);
            return sid_.clock(cycles, output);
        }

        void filterIsHeld(bool held) override { held_ = held; }

    private:
        reSIDfp::residfp sid_;
        bool held_ = false;
        SidMixSound filter_ = usualFilter();
        uint32_t voices_;
        bool is8580_;
    };

    /// SIDLite makes one sample at a time, at a rate that differs a little from the one
    /// asked for: the caller learns it from the number of samples.
    class LiteChip final : public Chip
    {
    public:
        LiteChip(bool is8580, uint32_t voices, double cpuHz, int sampleRate) : voices_(voices)
        {
            sid_.setChipModel(is8580 ? SIDLite::SID::model_t::MOS8580 : SIDLite::SID::model_t::MOS6581);
            if (sampleRate > 48000 || !sid_.setSamplingParameters(static_cast<unsigned int>(std::lround(cpuHz)), static_cast<unsigned short>(sampleRate)))
                throw std::runtime_error("SIDLite refused the sample rate.");
        }

        void write(uint8_t reg, uint8_t value) override
        {
            if (reg < 0x20)
                sid_.write(reg, heard(voices_, reg, value));
        }

        int clock(unsigned int cycles, short* output) override { return sid_.clock(cycles, output); }

    private:
        SIDLite::SID sid_;
        uint32_t voices_;
    };
}

FilterOf6581::FilterOf6581(const SidMixSound* sound)
{
    const double range = sound == nullptr ? 0.5 : unit(sound->range6581);
    const int caps = sound == nullptr ? 0 : sound->caps6581;
    Turns& turns = Turns::all();
    std::unique_lock<std::mutex> lock(turns.mutex);
    // In the order they came, so that nobody waits for ever.
    const uint64_t turn = turns.next++;
    turns.changed.wait(lock, [&] { return turns.serving == turn && (turns.running == 0 || (turns.range == range && turns.caps == caps)); });
    if (turns.range != range || turns.caps != caps)
    {
        if (!turns.setter)
            turns.setter = std::make_unique<reSIDfp::residfp>();
        // The library starts out with what 19/39 gives, though it calls 0.5 the default.
        turns.setter->setFilter6581Range(range == 0.5 ? 19.0 / 39 : range);
        turns.setter->set6581caps(caps == 1 ? reSIDfp::CAPS2200 : caps == 2 ? reSIDfp::CAPS330 : reSIDfp::CAPS470);
        turns.range = range;
        turns.caps = caps;
    }
    turns.running++;
    turns.serving++;
    lock.unlock();
    turns.changed.notify_all();
}

FilterOf6581::~FilterOf6581()
{
    Turns& turns = Turns::all();
    {
        const std::lock_guard<std::mutex> lock(turns.mutex);
        turns.running--;
    }
    turns.changed.notify_all();
}

std::unique_ptr<Chip> Chip::create(const SidMixSound* sound, bool is8580, uint32_t voices, double cpuHz, int sampleRate)
{
    if (sound != nullptr && sound->engine == 1)
        return std::make_unique<LiteChip>(is8580, voices, cpuHz, sampleRate);
    return std::make_unique<ResidChip>(sound, is8580, voices, cpuHz, sampleRate);
}
