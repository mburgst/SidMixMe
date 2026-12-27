#include "sidmix_bridge.h"
#include "chips.h"

#include <algorithm>
#include <chrono>
#include <cmath>
#include <memory>
#include <optional>
#include <stdexcept>
#include <string>
#include <vector>

#include <residfp/residfp.h>
#include <sidplayfp/SidConfig.h>
#include <sidplayfp/SidInfo.h>
#include <sidplayfp/SidTune.h>
#include <sidplayfp/SidTuneInfo.h>
#include <sidplayfp/builders/residfp.h>
#include <sidplayfp/sidbuilder.h>
#include <sidplayfp/sidplayfp.h>

// Internal to libsidplayfp: the base of every chip emulation. The headers come
// from the sources of the very version that is linked, see CMakeLists.txt.
#include "sidemu.h"

static_assert(sizeof(SidMixWrite) == 16);
static_assert(sizeof(SidMixRecordingInfo) == 64);
static_assert(sizeof(SidMixSound) == 80);

namespace
{
    // libsidplayfp draws a random power-on delay by default. A fixed one makes
    // every recording of a tune the same.
    constexpr uint_least16_t PowerOnDelay = 0;
    constexpr unsigned int StepCycles = 3000;

    using libsidplayfp::event_clock_t;
    using libsidplayfp::EVENT_CLOCK_PHI1;

    thread_local std::string lastError;

    /// Stands in for a SID chip: it notes the writes. Only when the tune reads the
    /// chip does it run the digital half of one up to that moment, so that the
    /// oscillator and envelope have their true values. Most tunes never do.
    class TapSid final : public libsidplayfp::sidemu
    {
    public:
        TapSid(sidbuilder* builder, uint8_t chip, std::vector<SidMixWrite>& log) :
            sidemu(builder), chip_(chip), log_(log) {}

        void clock() override
        {
            m_accessClk = now();
        }

        void model(SidConfig::sid_model_t model, bool) override
        {
            is8580 = model == SidConfig::MOS8580;
            sid_.setChipModel(is8580 ? reSIDfp::CSG8580 : reSIDfp::MOS6581);
        }

        // The engine names the clock it derived from the tune only here.
        void sampling(float systemClock, float, SidConfig::sampling_method_t) override { cpuHz = systemClock; }

        event_clock_t now() const { return eventScheduler->getTime(EVENT_CLOCK_PHI1); }

        bool is8580 = false;
        double cpuHz = 0;

    protected:
        uint8_t read(uint_least8_t addr) override
        {
            clock();
            catchUp();
            return sid_.read(addr);
        }

        void write(uint_least8_t addr, uint8_t data) override
        {
            clock();
            const SidMixWrite entry{ m_accessClk, chip_, addr, data, {} };
            log_.push_back(entry);
            pending_.push_back(entry);
            if (pending_.size() >= MaxPending)
                catchUp();
        }

        void reset(uint8_t volume) override
        {
            m_accessClk = 0;
            sidClock_ = 0;
            pending_.clear();
            sid_.reset();
            sid_.write(0x18, volume);
            log_.erase(
                std::remove_if(log_.begin(), log_.end(), [this](const SidMixWrite& w) { return w.chip == chip_; }),
                log_.end());
            log_.push_back(SidMixWrite{ 0, chip_, 0x18, volume, {} });
        }

    private:
        static constexpr size_t MaxPending = 1 << 20;

        void runTo(event_clock_t cycle)
        {
            if (cycle > sidClock_)
                sid_.clockDigital(static_cast<unsigned int>(cycle - sidClock_));
            sidClock_ = cycle;
        }

        void catchUp()
        {
            for (const SidMixWrite& w : pending_)
            {
                runTo(w.cycle);
                sid_.write(w.reg, w.value);
            }
            pending_.clear();
            runTo(m_accessClk);
        }

        uint8_t chip_;
        std::vector<SidMixWrite>& log_;
        std::vector<SidMixWrite> pending_;
        event_clock_t sidClock_ = 0;
        reSIDfp::residfp sid_;
    };

    class TapBuilder final : public sidbuilder
    {
    public:
        explicit TapBuilder(std::vector<SidMixWrite>& log) : sidbuilder("SidMixMe tap"), log_(log) {}
        ~TapBuilder() override
        {
            for (auto* sid : sidobjs)
                delete sid;
            sidobjs.clear();
        }

        // In the order libsidplayfp asked for them: first chip first.
        std::vector<TapSid*> chips;

    protected:
        libsidplayfp::sidemu* create() override
        {
            auto* sid = new TapSid(this, static_cast<uint8_t>(chips.size()), log_);
            chips.push_back(sid);
            return sid;
        }

        const char* getCredits() const override { return "SidMixMe"; }

    private:
        std::vector<SidMixWrite>& log_;
    };

    struct Recording
    {
        SidMixRecordingInfo info{};
        std::vector<SidMixWrite> writes;
    };

    [[noreturn]] void fail(const std::string& why) { throw std::runtime_error(why); }

    /// Configures the engine and loads the tune. The configuration comes first:
    /// libsidplayfp powers a tune that is already loaded up before it takes the
    /// new power-on delay.
    void start(sidplayfp& engine, SidTune& tune, sidbuilder& builder, int32_t song, int sampleRate,
        const uint8_t* kernal, const uint8_t* basic, const uint8_t* chargen)
    {
        if (!tune.getStatus())
            fail(tune.statusString());
        tune.selectSong(static_cast<unsigned int>(std::max(0, song)));

        engine.setRoms(kernal, basic, chargen);
        SidConfig config;
        config.frequency = static_cast<uint_least32_t>(sampleRate);
        config.samplingMethod = SidConfig::RESAMPLE_INTERPOLATE;
        config.powerOnDelay = PowerOnDelay;
        config.sidEmulation = &builder;
        if (!engine.config(config) || !engine.load(&tune))
            fail(engine.error());
    }

    template <typename T, typename F> T guarded(T failed, F&& body)
    {
        try
        {
            lastError.clear();
            return body();
        }
        catch (const std::exception& e) { lastError = e.what(); }
        catch (...) { lastError = "Unknown error in the SID library."; }
        return failed;
    }
}

int32_t sidmix_abi_version(void) { return SIDMIX_ABI_VERSION; }
const char* sidmix_last_error(void) { return lastError.c_str(); }

SidMixRecording sidmix_record(
    const uint8_t* sid, int32_t sidLength, int32_t song, double seconds,
    const uint8_t* kernal, const uint8_t* basic, const uint8_t* chargen,
    const volatile int32_t* cancel)
{
    return guarded<SidMixRecording>(nullptr, [&]() -> SidMixRecording
    {
        if (sid == nullptr || sidLength <= 0 || !(seconds > 0))
            fail("Nothing to record.");

        auto recording = std::make_unique<Recording>();
        SidTune tune(sid, static_cast<uint_least32_t>(sidLength));
        // Declared before the engine: the engine gives its chips back when it goes.
        TapBuilder builder(recording->writes);
        sidplayfp engine;
        start(engine, tune, builder, song, 44100, kernal, basic, chargen);
        if (builder.chips.empty())
            fail("The tune uses no SID chip.");

        SidMixRecordingInfo& info = recording->info;
        const SidTuneInfo* tuneInfo = tune.getInfo();
        info.cpuHz = builder.chips[0]->cpuHz;
        info.startCycle = builder.chips[0]->now();
        info.endCycle = info.startCycle + static_cast<int64_t>(std::llround(seconds * info.cpuHz));
        info.chips = static_cast<int32_t>(std::min<size_t>(3, engine.installedSIDs()));
        for (int i = 0; i < info.chips; i++)
            info.models[i] = builder.chips[static_cast<size_t>(i)]->is8580 ? 1 : 0;
        info.hasOpl = engine.installedOpl() ? 1 : 0;
        info.songs = static_cast<int32_t>(tuneInfo->songs());
        info.song = static_cast<int32_t>(tuneInfo->currentSong());

        while (builder.chips[0]->now() < info.endCycle)
        {
            if (cancel != nullptr && *cancel != 0)
                fail("Cancelled.");
            if (engine.play(StepCycles) < 0)
                fail(engine.error());
        }

        info.writeCount = static_cast<int64_t>(recording->writes.size());
        return recording.release();
    });
}

void sidmix_recording_info(SidMixRecording recording, SidMixRecordingInfo* info)
{
    *info = static_cast<Recording*>(recording)->info;
}

const SidMixWrite* sidmix_recording_writes(SidMixRecording recording)
{
    return static_cast<Recording*>(recording)->writes.data();
}

void sidmix_recording_free(SidMixRecording recording) { delete static_cast<Recording*>(recording); }

int64_t sidmix_render(
    const SidMixWrite* writes, int64_t writeCount,
    double cpuHz, int64_t startCycle, int64_t endCycle,
    int32_t chip, int32_t model, uint32_t voices, int32_t sampleRate, const SidMixSound* sound,
    int16_t* output, int64_t capacity,
    const volatile int32_t* cancel, volatile int64_t* progress)
{
    return guarded<int64_t>(-1, [&]() -> int64_t
    {
        const auto sid = Chip::create(sound, model == 1, voices, cpuHz, sampleRate);
        std::vector<short> block(static_cast<size_t>(std::ceil(StepCycles / cpuHz * sampleRate)) + 16);
        int64_t now = 0;
        int64_t produced = 0;
        bool cancelled = false;

        // Only a 6581 of libresidfp has something to share.
        const bool shares = model != 1 && (sound == nullptr || sound->engine == 0);
        using Clock = std::chrono::steady_clock;
        constexpr auto Turn = std::chrono::milliseconds(60);
        std::optional<FilterOf6581> filter;
        Clock::time_point since = Clock::now();
        if (shares)
        {
            filter.emplace(sound);
            sid->filterIsHeld(true);
        }

        // Runs the chip up to a cycle. What sounds before startCycle is dropped.
        const auto advance = [&](int64_t target)
        {
            while (now < target && !cancelled)
            {
                cancelled = cancel != nullptr && *cancel != 0;
                if (filter && Clock::now() - since > Turn)
                {
                    filter.reset();
                    filter.emplace(sound);
                    since = Clock::now();
                }
                int64_t step = std::min<int64_t>(target - now, StepCycles);
                if (now < startCycle)
                    step = std::min(step, startCycle - now);
                const int count = sid->clock(static_cast<unsigned int>(step), block.data());
                if (now >= startCycle)
                {
                    const int64_t take = std::min<int64_t>(count, capacity - produced);
                    std::copy_n(block.data(), take, output + produced);
                    produced += take;
                }
                now += step;
                if (progress != nullptr)
                    *progress = produced;
            }
        };

        for (int64_t i = 0; i < writeCount && writes[i].cycle < endCycle; i++)
        {
            const SidMixWrite& w = writes[i];
            if (w.chip != chip)
                continue;
            advance(w.cycle);
            if (cancelled)
                break;
            sid->write(w.reg, w.value);
        }
        advance(endCycle);
        if (cancelled)
        {
            lastError = "Cancelled.";
            return -2;
        }
        return produced;
    });
}

int64_t sidmix_reference(
    const uint8_t* sidData, int32_t sidLength, int32_t song, int32_t sampleRate,
    const uint8_t* kernal, const uint8_t* basic, const uint8_t* chargen,
    int16_t* output, int64_t capacity)
{
    return guarded<int64_t>(-1, [&]() -> int64_t
    {
        SidTune tune(sidData, static_cast<uint_least32_t>(sidLength));
        ReSIDfpBuilder builder("reference");
        sidplayfp engine;
        start(engine, tune, builder, song, sampleRate, kernal, basic, chargen);

        int64_t produced = 0;
        while (produced < capacity)
        {
            const FilterOf6581 filter(nullptr);
            const int count = engine.play(StepCycles);
            if (count < 0)
                fail(engine.error());
            short* buffers[8] = {};
            engine.buffers(buffers);
            const int64_t take = std::min<int64_t>(count, capacity - produced);
            std::copy_n(buffers[0], take, output + produced);
            produced += take;
        }
        return produced;
    });
}

namespace
{
    struct Preview
    {
        virtual ~Preview() = default;

        /// Adds some samples, none on failure. The filter is held meanwhile.
        virtual void next(std::vector<short>& samples) = 0;

        /// A quarter of a second at once, so that waiting for the filter comes seldom.
        void refill()
        {
            mixed.clear();
            used = 0;
            const FilterOf6581 held(hasSound ? &sound : nullptr);
            for (size_t before = 0; mixed.size() < AtOnce; before = mixed.size())
            {
                next(mixed);
                if (mixed.size() == before)
                    break;
            }
        }

        static constexpr size_t AtOnce = 11025;
        bool hasSound = false;
        SidMixSound sound{};

        std::vector<uint8_t> data;
        std::unique_ptr<SidTune> tune;
        std::vector<short> mixed;
        size_t used = 0;
    };

    /// libsidplayfp by itself, with everything a tune may use.
    struct PlainPreview final : Preview
    {
        ReSIDfpBuilder builder{"preview"};
        sidplayfp engine;   // last, so that it goes first

        void next(std::vector<short>& samples) override
        {
            const int frames = std::max(0, engine.play(StepCycles));
            const size_t from = samples.size();
            samples.resize(from + static_cast<size_t>(frames));
            if (frames > 0)
                engine.mix(samples.data() + from, static_cast<unsigned int>(frames));
        }
    };

    /// The way a mix is rendered, chip by chip, for hearing the settings.
    struct ChipPreview final : Preview
    {
        std::vector<SidMixWrite> writes;
        TapBuilder builder{writes};
        sidplayfp engine;
        std::vector<std::unique_ptr<Chip>> chips;
        std::vector<int64_t> clocks;
        std::vector<std::vector<int>> waiting;

        void open(const SidMixSound& settings, int32_t model, int32_t sampleRate)
        {
            hasSound = true;
            sound = settings;
            const size_t count = std::min<size_t>(3, engine.installedSIDs());
            for (size_t i = 0; i < count; i++)
                chips.push_back(Chip::create(&sound, model < 0 ? builder.chips[i]->is8580 : model == 1, 7, builder.chips[i]->cpuHz, sampleRate));
            for (const auto& chip : chips)
                chip->filterIsHeld(true);
            clocks.resize(count);
            waiting.resize(count);
        }

        void next(std::vector<short>& samples) override
        {
            if (engine.play(StepCycles) < 0)
                return;
            const int64_t now = builder.chips[0]->now();
            short block[1024];
            for (size_t i = 0; i < chips.size(); i++)
            {
                const auto advance = [&](int64_t target)
                {
                    while (clocks[i] < target)
                    {
                        const int64_t step = std::min<int64_t>(target - clocks[i], StepCycles);
                        const int count = chips[i]->clock(static_cast<unsigned int>(step), block);
                        waiting[i].insert(waiting[i].end(), block, block + count);
                        clocks[i] += step;
                    }
                };
                for (const SidMixWrite& w : writes)
                {
                    if (w.chip != i)
                        continue;
                    advance(w.cycle);
                    chips[i]->write(w.reg, w.value);
                }
                advance(now);
            }
            writes.clear();
            size_t ready = waiting[0].size();
            for (const auto& chip : waiting)
                ready = std::min(ready, chip.size());
            const size_t from = samples.size();
            samples.resize(from + ready);
            for (size_t at = 0; at < ready; at++)
            {
                int sum = 0;
                for (const auto& chip : waiting)
                    sum += chip[at];
                samples[from + at] = static_cast<short>(std::clamp(sum / std::sqrt(static_cast<double>(waiting.size())), -32768.0, 32767.0));
            }
            for (auto& chip : waiting)
                chip.erase(chip.begin(), chip.begin() + static_cast<std::ptrdiff_t>(ready));
        }
    };
}

SidMixPreview sidmix_preview_open(
    const uint8_t* sid, int32_t sidLength, int32_t song, int32_t sampleRate,
    const uint8_t* kernal, const uint8_t* basic, const uint8_t* chargen, const SidMixSound* sound, int32_t model)
{
    return guarded<SidMixPreview>(nullptr, [&]() -> SidMixPreview
    {
        const auto load = [&](Preview& preview, sidplayfp& engine, sidbuilder& builder)
        {
            preview.data.assign(sid, sid + sidLength);
            preview.tune = std::make_unique<SidTune>(preview.data.data(), static_cast<uint_least32_t>(sidLength));
            start(engine, *preview.tune, builder, song, sampleRate, kernal, basic, chargen);
        };
        if (sound == nullptr)
        {
            auto preview = std::make_unique<PlainPreview>();
            load(*preview, preview->engine, preview->builder);
            preview->engine.initMixer(false);
            return static_cast<Preview*>(preview.release());
        }
        auto preview = std::make_unique<ChipPreview>();
        load(*preview, preview->engine, preview->builder);
        if (preview->builder.chips.empty())
            fail("The tune uses no SID chip.");
        preview->open(*sound, model, sampleRate);
        return static_cast<Preview*>(preview.release());
    });
}

int32_t sidmix_preview_read(SidMixPreview handle, int16_t* output, int32_t count)
{
    return guarded<int32_t>(-1, [&]() -> int32_t
    {
        auto& preview = *static_cast<Preview*>(handle);
        int32_t done = 0;
        while (done < count)
        {
            if (preview.used == preview.mixed.size())
            {
                preview.refill();
                if (preview.mixed.empty())
                    break;
            }
            const size_t take = std::min(preview.mixed.size() - preview.used, static_cast<size_t>(count - done));
            std::copy_n(preview.mixed.data() + preview.used, take, output + done);
            preview.used += take;
            done += static_cast<int32_t>(take);
        }
        return done;
    });
}

void sidmix_preview_close(SidMixPreview handle) { delete static_cast<Preview*>(handle); }
