using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

/// <summary>Drive the real player and preview decoder, consuming exact frame
/// counts independently of the host's sound card and scheduler.</summary>
internal static partial class DeviceChecks
{
    public static void Run(Action<string, bool> check, MixPlan plan)
    {
        using (var native = new AudioDevice())
        {
            native.Write(new float[2 * 513]);
            bool failed = !native.Start("nonexistent-backend:0");
            native.Disconnect();
            check("native output retains queued PCM on failed open and disconnect",
                failed && native.Queued == 513 && native.Stop() == 513 && native.Queued == 0);
        }

        // Model a backend that asks for five 10 ms periods during Start.
        // Observe the first poll, before the producer can sleep and refill later.
        const int startupLead = Player.SampleRate * 50 / 1000;
        var burst = new SimulatedDevice { Available = true, ConsumeOnStart = startupLead };
        using (var player = new Player(burst, milliseconds: () => 0) { Plan = plan })
        {
            player.ConfigureOutput("", 50);
            player.Play(0);
            bool ready = Wait(() => Volatile.Read(ref burst.FirstPoll) >= 0);
            check("startup consumption is replenished before waiting, within the original 50 ms target",
                ready && burst.FirstPoll >= startupLead && burst.FirstPoll < startupLead + 512 && burst.Underruns == 0 &&
                Wait(() => player.Clock.Frame == startupLead) && burst.Starts == 1);
        }

        BackgroundDiscovery(check, plan);
        AdaptiveLead(check, plan);
        PlaybackUnderLoad(check, plan);
        Headphones(check, plan);
        ScheduledComparison(check, plan);
        foreach (string mode in new[] { "mix", "loop", "preview" })
        {
            const double from = 0.25, to = 0.3125;
            const int consumed = 3137;
            var device = new SimulatedDevice();
            // Only Read advances this device. A descheduled test thread isn't a stalled output.
            long now = 0;
            using var player = new Player(device, milliseconds: () => Interlocked.Read(ref now)) { Plan = mode == "loop" ? MixPlan.Empty : plan };
            if (mode == "preview") player.Audition(MixChecks.Tune(beat: false), 0, C64Roms.None);
            else if (mode == "loop") player.PlayLoop(from, to, plan);
            else player.Play(from);
            bool waiting = Wait(() => player.WaitingForOutput && player.Devices is { Count: 1 });
            float[] initial = device.Snapshot();
            check($"{mode}: missing output waits with the first block intact",
                waiting && (mode == "preview" ? player.IsAuditioning : player.Position == from)
                && initial.Length > 2 * consumed && initial.Any(f => f != 0));
            if (!waiting || initial.Length < 2 * consumed) continue;

            device.Available = true;
            player.ConfigureOutput("", 100);
            check($"{mode}: initial retry loses no samples", Wait(() => player.Reopened == 1 && !player.WaitingForOutput)
                && device.Snapshot().SequenceEqual(initial));
            device.Read(consumed);
            int expected = (int)(from * Player.SampleRate) + consumed;
            if (mode == "loop") expected -= (int)(to * Player.SampleRate) - (int)(from * Player.SampleRate);
            bool AtPosition() => mode == "preview" ? player.IsAuditioning : Math.Round(player.Position * Player.SampleRate) == expected;
            bool refilled = Wait(() => device.Queued >= Player.SampleRate / 10 && AtPosition());
            float[] remaining = device.Snapshot();
            check($"{mode}: playhead advances by consumed frames only, including a loop wrap",
                refilled && remaining.AsSpan().StartsWith(initial.AsSpan(consumed * 2)));

            device.Available = false;
            // A refresh can coincide with a previous enumeration. The test
            // clock is frozen, so there is no periodic rescan to retry it.
            void ConnectHeadset()
            {
                device.Headset = true;
                check($"{mode}: headset detected", Wait(() =>
                {
                    if (player.Devices is { Count: 2 }) return true;
                    player.RefreshDevices();
                    return false;
                }));
            }
            // A silent stall in the mix, a new USB default in the other two cases.
            if (mode == "mix")
            {
                // Let the player observe the last read before starting the stall.
                bool observed = device.PolledAgain();
                Interlocked.Exchange(ref now, 1000);
                check("the stall watchdog keeps the device at exactly 1000 ms",
                    observed && device.PolledAgain() && device.Selected == "" && !player.WaitingForOutput);
                Interlocked.Exchange(ref now, 1001);
            }
            else ConnectHeadset();
            check($"{mode}: paused at the last consumed sample after device failure",
                Wait(() => player.WaitingForOutput) && AtPosition() && device.Snapshot().SequenceEqual(remaining));
            if (mode == "mix") ConnectHeadset();
            player.ConfigureOutput("usb", 100);
            // Do not let an automatic retry open the old default between
            // making the output available and selecting the headset.
            check($"{mode}: reconnect requests the selected headset", Wait(() => device.Attempted == "usb"));
            device.Available = true;
            player.ConfigureOutput("usb", 100);
            check($"{mode}: the selected headset receives the untouched tail",
                Wait(() => player.Reopened == 2 && player.DeviceChanges == 1 && player.Devices is { Count: 2 } && !player.WaitingForOutput)
                && device.Selected == "usb" && AtPosition() && device.Snapshot().SequenceEqual(remaining));

            if (mode == "loop")
            {
                int starts = device.Starts;
                player.PlayLoop(from, to, plan);
                check("refreshing an isolated preview keeps its frame and ignores the main plan",
                    Wait(() => device.Starts > starts && player.IsLooping) && AtPosition());
                starts = device.Starts;
                player.PlayLoop(0.5, 0.75, plan);
                check("an isolated preview outside the new loop starts at its new beginning",
                    Wait(() => device.Starts > starts && player.Position == 0.5));

                int baseline = device.Starts;
                var pass = player.Preview(null, from, to, plan, null);
                bool ready = Wait(() => device.Starts > baseline && player.IsLooping);
                baseline = device.Starts;
                var buffered = device.Snapshot();
                var updated = player.Preview(pass, from, to, plan, null);
                device.Read(consumed);
                check("a live preview update neither restarts the device nor discards buffered frames and reports the first audible wrap",
                    ready && updated == pass && Wait(() => updated.Wrapped && AtPosition() && device.Queued >= Player.SampleRate / 10)
                    && device.Starts == baseline && device.Snapshot().AsSpan().StartsWith(buffered.AsSpan(consumed * 2)));
                // Commit A to the producer before requesting B. Otherwise two
                // publications can collapse into one and skip beat mapping entirely.
                var a = player.Preview(updated, from, to, plan, null, new(11025, 22050));
                int lead = device.Queued;
                device.Read(512);
                bool primed = Wait(() => device.Queued == lead && AtFrame(expected + 512));
                var tail = device.Snapshot();
                long written = Interlocked.Read(ref a.Written);
                var b = player.Preview(a, 0.125, 0.25, plan.PreviewGain(0.8), null, new(5512, 20000));
                device.Read(consumed);
                bool filled = Wait(() => Interlocked.Read(ref b.Written) > written && device.Queued >= Player.SampleRate / 10);
                check("switching loop length and level in A/B preserves the audio device and queued samples",
                    primed && a == b && filled && device.Starts == baseline
                    && device.Snapshot().AsSpan().StartsWith(tail.AsSpan(consumed * 2)));

                // Position denotes the next frame to consume. A is still audible
                // until the very last frame of the old queue has been consumed.
                const int startA = 11025, lengthA = 13781 - startA;
                bool AtFrame(long frame) => Math.Round(player.Position * Player.SampleRate) == frame;
                long lastA = startA + (written - 1) % lengthA;
                long firstB = 5512 + (long)Math.Round((written % lengthA) * 20000.0 / 22050);
                // Schedule the return to A before B is audible. The producer
                // can have more than one change in the queue.
                long endB = Interlocked.Read(ref b.Written);
                player.Preview(b, from, to, plan, null, new(11025, 22050));
                device.Read(lead - consumed - 1);
                check("the return to A is buffered behind B", Wait(() => Interlocked.Read(ref b.Written) > endB));
                bool before = Wait(() => AtFrame(lastA));
                check($"A/B still shows A one frame before the change (expected {lastA}, got {player.Position * Player.SampleRate:F0})", before);
                device.Read(1);
                check($"A/B starts B at the mapped beat (frame {firstB})", Wait(() => AtFrame(firstB)));
                device.Read(1);
                check("B advances by exactly one frame without a restart", Wait(() => AtFrame(firstB + 1)) && device.Starts == baseline);
                player.PlayLoop(0.125, 0.25, plan);
                check("restarting B resumes its audible frame and discards the pending return to A",
                    Wait(() => device.Starts > baseline) && AtFrame(firstB + 1));
            }
            if (mode == "mix")
            {
                player.ConfigureOutput("usb", 500);
                check("increasing the buffer keeps existing PCM and the device",
                    Wait(() => device.Queued >= Player.SampleRate / 2)
                    && device.Snapshot().AsSpan().StartsWith(remaining) && player.Reopened == 2);
                player.ConfigureOutput("usb", 50);
                check("the player has observed the smaller buffer", device.PolledAgain());
                device.Read(Player.RingFrames);
                check("the new buffer target and underrun counter update live",
                    Wait(() => player.Underruns == 1 && device.Queued is >= 2205 and < 2717));
            }
            player.Stop();
            check($"{mode}: stop discards pending audio", Wait(() => !player.IsPlaying && !player.IsAuditioning && device.Queued == 0));
        }
    }

    private static void BackgroundDiscovery(Action<string, bool> check, MixPlan plan)
    {
        using var scanning = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int calls = 0;
        var device = new SimulatedDevice
        {
            Available = true,
            OnScan = () =>
            {
                if (Interlocked.Increment(ref calls) != 1) return;
                scanning.Set();
                release.Wait();
            }
        };
        using var player = new Player(device, milliseconds: () => 0) { Plan = plan };
        const int lead = Player.SampleRate * 100 / 1000;
        player.PlayLoop(0, 1);
        try
        {
            bool ready = scanning.Wait(TimeSpan.FromSeconds(5)) && Wait(() => device.Starts == 1);
            var first = player.Clock;
            // Keep the scanner stalled across several complete refills.
            for (int i = 1; ready && i <= 4; i++)
            {
                player.RefreshDevices();
                device.Read(lead);
                ready = Wait(() => player.Clock.Frame == i * lead && device.Queued >= lead);
            }
            var last = player.Clock;
            check("blocked discovery leaves clock and 100 ms refills independent",
                ready && Volatile.Read(ref calls) == 1 && first.Started > 0 && first.Started == last.Started &&
                last.FirstFrame == 0 && last.At >= first.At && last.Frame == 4 * lead &&
                player.BufferMilliseconds == 100 && !player.AutomaticBuffer && device.Queued < lead + 512 &&
                device.Underruns == 0 && device.Starts == 1 && player.Reopened == 0);
        }
        finally { release.Set(); }
        check("refreshes during a blocked scan coalesce into one follow-up",
            Wait(() => Volatile.Read(ref calls) == 2 && player.Devices?.Count == 1));
    }

    private static void AdaptiveLead(Action<string, bool> check, MixPlan plan)
    {
        var history = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var main = new OutputBuffer("", 50, history);
        AudioEndpoint[] devices = [new("speakers", "Speakers", true), new("usb", "Headset", false)];
        main.Follow(devices, 0, true);
        main.Observe(1, true, 1);
        main.Observe(1, true, 12_001);
        check("separate output interruptions do not accumulate", main.Target == 50);
        main.Observe(1, true, 12_101);
        var other = new OutputBuffer("speakers", 50, new());
        check("main and headphones learn independently and restore a device after restart",
            main.Target == 100 && other.Target == 50 && new OutputBuffer("speakers", 50, history).Target == 100);
        main.Follow([new("usb", "Headset", true)], 13000, false);
        check("a changed system default starts with its own buffer", main.Target == 50);
        main.Follow(devices, 20_000, false);
        main.Observe(0, true, 80_000);
        main.Observe(0, false, 199_999);
        bool held = main.Target == 100;
        main.Observe(0, false, 200_000);
        check("a stable device gives back one step after two minutes without pressure",
            held && main.Target == 50 && history["speakers"] == 50);

        int Bursts(bool automatic)
        {
            var device = new SimulatedDevice { Available = true };
            using var player = new Player(device, milliseconds: () => 0) { Plan = plan };
            player.ConfigureOutput("speakers", 50, automatic ? history : null);
            player.Play(0);
            bool ready = Wait(() => device.Starts == 1 && device.Queued >= 2205);
            long consumed = 0;
            for (int i = 0; i < 3 && ready; i++)
            {
                consumed += Math.Min(3000, device.Queued);
                device.Read(3000);
                ready = device.PolledAgain() && Wait(() => player.Clock.Frame == consumed &&
                    device.Queued >= (automatic && i > 0 ? 4410 : 2205));
            }
            check($"burst buffering (auto={automatic}) preserves the clock without a device restart",
                ready && device.Starts == 1 && player.BufferMilliseconds == (automatic ? 100 : 50));
            return player.Underruns;
        }
        check("automatic buffering survives the third burst on the same simulated device",
            Bursts(false) == 3 && Bursts(true) == 2);
    }

    private static void ScheduledComparison(Action<string, bool> check, MixPlan plan)
    {
        var clip = new Clip { Bpm = 120, Length = 90, Out = 90 };
        clip.Tempo.Add(0, 1);
        clip.Tempo.Add(12, 2);
        var cue = ComparePoint.For(clip, 80);
        var map = new TimeMap(1, clip.Tempo);
        check("all five comparison intervals follow the integrated tempo ramp", new[] { 2, 4, 8, 16, 32 }.All(bars =>
            cue.FramesUntil(0, new(0, 80 * Player.SampleRate), bars) ==
                (long)Math.Round(map.ToHeard(2 * bars) * Player.SampleRate)));
        check("automatic comparisons count downbeats over several complete loop wraps",
            new ComparePoint(500, 100).FramesUntil(500, new(500, 1300), 16) == 6400);
        clip.GridAnchors = [new(2, 60)];
        var adjusted = ComparePoint.For(clip, 10);
        check("manual anchors take priority over the original tempo during an automatic comparison",
            adjusted.FramesUntil(0, new(0, 10 * Player.SampleRate), 2) ==
                (long)Math.Round(map.ToHeard(6) * Player.SampleRate));

        var device = new SimulatedDevice { Available = true };
        using var player = new Player(device, milliseconds: () => 0);
        player.ConfigureOutput("", 500);
        // Two compressed bar clocks force several non-512-frame switches
        // into one queue. No timer or UI callback advances these plans.
        const int startA = 11025, startB = 5512, lengthA = 3737, lengthB = 3353;
        var a = new Player.PreviewSlice(new(startA, startA + lengthA), plan, null, new(startA, lengthA / 8d), new object());
        var b = new Player.PreviewSlice(new(startB, startB + lengthB), plan.PreviewGain(0.7), null, new(startB, lengthB / 8d), new object());
        var pass = player.Preview(null, new(a, b, 2));
        bool At(Player.PreviewSlice slice, long frame) => Wait(() => player.Clock.Frame == frame && ReferenceEquals(pass.Audible, slice.Tag));
        check("a 500 ms ring with future A/B switches initially presents A", At(a, startA) && device.Queued >= Player.SampleRate / 2);
        device.Read(lengthA - 1);
        check("the final unplayed sample of A stays on A", At(a, startA + lengthA - 1));
        device.Read(1);
        check("B begins on the exact non-block-aligned bar sample", At(b, startB));
        device.Read(lengthB);
        check("the automatic return to A uses B's own tempo and preserves the device", At(a, startA) &&
            device.Starts == 1 && device.Underruns == 0);
    }

    private static void Headphones(Action<string, bool> check, MixPlan plan)
    {
        var speakers = new SimulatedDevice { Available = true, Headset = true };
        var usb = new SimulatedDevice { Available = true, Headset = true };
        // The simulated devices consume frames only on Read. Time spent by
        // the host decoding a SID or scheduling this test isn't a stalled
        // device. The separate reconnect tests exercise the real watchdog.
        long clock = 0;
        long Now() => Interlocked.Read(ref clock);
        using var main = new Player(speakers, milliseconds: Now) { Plan = plan };
        using var cue = new Player(usb, main, Now) { MonitorGain = 0.25f };
        string? failure = null;
        cue.Stopped += error => Volatile.Write(ref failure, error);
        main.ConfigureOutput("speakers", 100);
        cue.ConfigureOutput("usb", 100);
        const double at = 0.25;
        main.Play(at);
        cue.PlayLoop(at, at + 0.5, plan);
        bool opened = Wait(() => main.IsPlaying && cue.IsLooping && speakers.Selected == "speakers" && usb.Selected == "usb"
            && cue.Devices is { Count: 2 });
        float[] expected = speakers.Snapshot(), heard = usb.Snapshot();
        check("separate headphones play the transition at independent gain while the mix stays live", opened &&
            expected.Length > 4096 && heard.Length == expected.Length && expected.Skip(512).Any(v => v != 0) &&
            heard.Skip(512).SequenceEqual(expected.Skip(512).Select(x => x * 0.25f)));
        cue.Audition(MixChecks.Tune(beat: false), 0, C64Roms.None);
        speakers.Read(417);
        Interlocked.Exchange(ref clock, 417 * 1000 / Player.SampleRate);
        check("browsing a SID does not restart or redirect the program output",
            Wait(() => cue.IsAuditioning && usb.Starts == 2 && main.Position > at)
            && speakers.Starts == 1 && speakers.Snapshot().AsSpan().StartsWith(expected.AsSpan(Math.Min(expected.Length, 834))));
        usb.Headset = false;
        Interlocked.Exchange(ref clock, 510);
        cue.RefreshDevices();
        check("unplugging headphones stops and discards private audio with no speaker fallback",
            Wait(() => Volatile.Read(ref failure) is not null && !cue.IsAuditioning && usb.Selected is null)
            && usb.Queued == 0 && main.IsPlaying && speakers.Starts == 1);
        usb.Headset = true;
        Volatile.Write(ref failure, null);
        cue.ConfigureOutput("speakers", 100);
        cue.PlayLoop(at, at + 0.5, plan);
        check("a duplicate output cannot play a private preview",
            Wait(() => Volatile.Read(ref failure)?.Contains("different devices") == true) && usb.Starts == 2 && usb.Queued == 0);
        Volatile.Write(ref failure, null);
        cue.ConfigureOutput("usb", 100);
        usb.Available = false;
        cue.PlayLoop(at, at + 0.5, plan);
        check("a failed headphone open cannot silently resume or advance either clock",
            Wait(() => Volatile.Read(ref failure)?.Contains("Cannot open") == true) && !cue.WaitingForOutput &&
            !cue.IsLooping && usb.Queued == 0 && main.IsPlaying && speakers.Starts == 1);
        check("a default output cannot also be selected as headphones", Player.MonitorProblem("", "usb", usb.Enumerate()) is not null);

        usb.Available = true;
        usb.OnScan = () => throw new InvalidOperationException("Probe failed");
        cue.RefreshDevices();
        bool faulted = Wait(() => cue.Devices is { Count: 0 });
        usb.OnScan = null;
        Volatile.Write(ref failure, null);
        cue.PlayLoop(at, at + 0.5, plan);
        bool restarted = Wait(() => usb.Starts == 3 && cue.IsLooping);
        usb.OnScan = () => throw new InvalidOperationException("Probe failed");
        cue.RefreshDevices();
        check("a repeated failed scan after a valid cue start stops private audio only",
            faulted && restarted && Wait(() => Volatile.Read(ref failure) is not null && usb.Selected is null)
            && usb.Queued == 0 && main.IsPlaying && speakers.Starts == 1);
    }

    private static bool Wait(Func<bool> done) => SpinWait.SpinUntil(done, TimeSpan.FromSeconds(5));

    private sealed class SimulatedDevice : IAudioDevice
    {
        private readonly Queue<float> _samples = new();
        public volatile bool Available, Headset;
        public volatile string? Selected, Attempted;
        public volatile int Starts;
        public int ConsumeOnStart, FirstPoll = -1;
        public int Queued { get { lock (_samples) return _samples.Count / 2; } }
        private int _underruns, _polls;
        private uint _missing;
        public OutputLoss Loss { get { lock (_samples) return new(Underruns, _missing); } }
        public int Underruns
        {
            get
            {
                if (ConsumeOnStart > 0) Interlocked.CompareExchange(ref FirstPoll, Queued, -1);
                Interlocked.Increment(ref _polls);
                return Volatile.Read(ref _underruns);
            }
        }
        // Underruns is polled after each fill. The first poll may still
        // belong to an iteration already in flight when the test acted.
        public bool PolledAgain()
        {
            int before = Volatile.Read(ref _polls);
            return Wait(() => Volatile.Read(ref _polls) >= before + 2);
        }
        public volatile Action? OnScan;
        public AudioEndpoint[] Enumerate()
        {
            OnScan?.Invoke();
            return Headset
                ? [new("speakers", "Speakers", false), new("usb", "USB headset", true)]
                : [new("speakers", "Speakers", true)];
        }

        public bool Start(string id)
        {
            Attempted = id;
            if (!Available) return false;
            Selected = id;
            if (ConsumeOnStart > 0) Read(ConsumeOnStart);
            Starts++;
            return true;
        }
        public void Disconnect() => Selected = null;
        public void Write(ReadOnlySpan<float> stereo)
        {
            lock (_samples)
                foreach (float sample in stereo) _samples.Enqueue(sample);
        }
        public float[] Snapshot() { lock (_samples) return _samples.ToArray(); }
        public void Read(int frames)
        {
            lock (_samples)
            {
                if (frames > Queued)
                {
                    _missing += (uint)(frames - Queued);
                    Interlocked.Increment(ref _underruns);
                }
                for (int i = 0; i < frames * 2 && _samples.Count > 0; ++i) _samples.Dequeue();
            }
        }
        public int Stop()
        {
            lock (_samples)
            {
                int discarded = Queued;
                _samples.Clear();
                return discarded;
            }
        }
        public void Dispose() => Disconnect();
    }
}
