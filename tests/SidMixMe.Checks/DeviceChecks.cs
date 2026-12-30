using SidMixMe.Audio;
using SidMixMe.Sid;

/// <summary>Drive the real player and preview decoder, consuming exact frame
/// counts independently of the host's sound card and scheduler.</summary>
internal static class DeviceChecks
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

        Headphones(check, plan);
        foreach (string mode in new[] { "mix", "loop", "preview" })
        {
            const double from = 0.25, to = 0.3125;
            const int consumed = 3137;
            var device = new SimulatedDevice();
            using var player = new Player(device) { Plan = mode == "loop" ? MixPlan.Empty : plan };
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
            // A silent stall in the mix, a new USB default in the other two cases.
            if (mode != "mix")
            {
                device.Headset = true;
                player.RefreshDevices();
            }
            check($"{mode}: paused at the last consumed sample after device failure",
                Wait(() => player.WaitingForOutput) && AtPosition() && device.Snapshot().SequenceEqual(remaining));
            device.Available = true;
            device.Headset = true;
            player.RefreshDevices();
            player.ConfigureOutput("usb", 100);
            check($"{mode}: the selected headset receives the untouched tail",
                Wait(() => player.Reopened == 2 && player.Devices is { Count: 2 } && !player.WaitingForOutput)
                && device.Selected == "usb" && AtPosition() && device.Snapshot().SequenceEqual(remaining));

            if (mode == "loop")
            {
                int starts = device.Starts;
                player.PlayLoop(from, to, plan);
                check("refreshing an isolated preview keeps its frame and ignores the main plan",
                    Wait(() => device.Starts > starts && player.IsLooping) && AtPosition());
                player.PlayLoop(0.5, 0.75, plan);
                check("an isolated preview outside the new loop starts at its new beginning", Wait(() => player.Position == 0.5));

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
                var clock = new ComparePoint(11025, 22050);
                var a = player.Preview(updated, from, to, plan, null, clock);
                var tail = device.Snapshot();
                long written = Interlocked.Read(ref a.Written);
                var b = player.Preview(a, 0.125, 0.25, plan.PreviewGain(0.8), null, new(5512, 20000));
                device.Read(consumed);
                check("switching loop length and level in A/B preserves the audio device and queued samples",
                    a == b && Wait(() => Interlocked.Read(ref b.Written) > written && player.Position is >= 0.125 and < 0.25)
                    && device.Starts == baseline && device.Snapshot().AsSpan().StartsWith(tail.AsSpan(consumed * 2)));
            }
            if (mode == "mix")
            {
                player.ConfigureOutput("usb", 500);
                check("increasing the buffer keeps existing PCM and the device",
                    Wait(() => device.Queued >= Player.SampleRate / 2)
                    && device.Snapshot().AsSpan().StartsWith(remaining) && player.Reopened == 2);
                player.ConfigureOutput("usb", 50);
                device.Read(Player.RingFrames);
                check("the new buffer target and underrun counter update live",
                    Wait(() => player.Underruns == 1 && device.Queued is >= 2205 and < 2717));
            }
            player.Stop();
            check($"{mode}: stop discards pending audio", Wait(() => !player.IsPlaying && !player.IsAuditioning && device.Queued == 0));
        }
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
    }

    private static bool Wait(Func<bool> done) => SpinWait.SpinUntil(done, TimeSpan.FromSeconds(5));

    private sealed class SimulatedDevice : IAudioDevice
    {
        private readonly Queue<float> _samples = new();
        public volatile bool Available, Headset;
        public volatile string? Selected;
        public volatile int Starts;
        public int Queued { get { lock (_samples) return _samples.Count / 2; } }
        public int Underruns { get; private set; }
        public AudioEndpoint[] Enumerate() => Headset
            ? [new("speakers", "Speakers", false), new("usb", "USB headset", true)]
            : [new("speakers", "Speakers", true)];

        public bool Start(string id)
        {
            if (!Available) return false;
            Selected = id;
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
                if (frames > Queued) Underruns++;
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
