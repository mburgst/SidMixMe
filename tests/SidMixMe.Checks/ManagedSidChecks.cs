using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class ManagedSidChecks
{
    // Reference data from SidMixMe 0.5.6 (40da781), sidmixbridge ABI 4 on Windows x64.
    // SHA-256 covers the entire little-endian PCM buffer or the ordered register writes.
    private const int Rate = 44100;

    public static void Run(Action<string, bool> check)
    {
        byte[] file = Probe();
        SidRecording recording = SidRecording.Record(file, 0, 0.125, C64Roms.None);
        check("2SID recording keeps the selected song, chip models and Phi1 clock",
            recording.Songs == 2 && recording.Song == 2 && !recording.HasOpl
            && recording.Chips is [SidModel.Mos6581, SidModel.Mos8580]
            && recording.CpuHz == 985248.625 && recording.StartCycle == 167833 && recording.EndCycle == 290989);

        // Skip the old ABI's padding. Keep the two reset writes and the values read back by the CPU.
        byte[] trace = new byte[recording.Writes.Length * 11];
        int offset = 0;
        foreach (var write in recording.Writes)
        {
            BinaryPrimitives.WriteInt64LittleEndian(trace.AsSpan(offset), write.Cycle);
            trace[offset + 8] = write.Chip;
            trace[offset + 9] = write.Register;
            trace[offset + 10] = write.Value;
            offset += 11;
        }
        check("2SID recording matches all 51 writes including their timestamps",
            recording.Writes.Length == 51 && Hash(trace) == "B95E753B6EFD3C38ABAB8AE5A4CBC45918EE70E7A44329BA3FDFC591128AE168");

        var lite = new ChipSound { Engine = SoundEngine.SidLite };
        var tuned = new ChipSound
        {
            Capacitors6581 = FilterCapacitors.Pf330, CombinedWaveforms = CombinedWaveforms.Weak,
            Noise = 3, StrongPulseSaw = true, DigiBoost = true, Curve6581 = 0.33, Range6581 = 0.47,
            Curve8580 = 0.42, DacLeakage = 0.7, Offset6581 = 0.8, DcBlocker = 0.1
        };
        recording.Render(0, 7, Rate); // Restore the standard 6581 settings before the first load.
        short[] original = Preview(null);
        Compare("standard preview", original, 15237, "C0314E751ABF8FE11E5FAA36B030EE7118E494E190401B653799840BAEFD9701");
        Compare("SIDLite preview", Preview(lite), 15237, "E3FA54505FF47F0AB4B8BF49EBB3791636EC406EB736F64F7E89FE1089A87FD5", true);
        Compare("custom preview", Preview(tuned), 15237, "A2374834922D4DF4C316E9A2A7F32A8538D3FFFB4D50056F3FF02155B021A9F2");
        // In 0.5.6 the first standard preview warmed up with the previous render's filter.
        // Its first refill restored the default for subsequent loads.
        recording.With(tuned).Render(0, 7, Rate);
        short[] afterTuning = Preview(null);
        Compare("standard preview after tuning", afterTuning, 15237, "D3311461EB6B027754C1C13746098862C62FC472D15E700DDF5780FF5072F64D");
        check("previous filter affects exactly one standard preview",
            !afterTuning.AsSpan().SequenceEqual(original) && Preview(null).AsSpan().SequenceEqual(original));

        // A short read from an existing preview must not override a more recent
        // render's settings until the old 11,025-sample refill is exhausted.
        using (var pending = new SidPreview(file, 0, Rate, C64Roms.None, lite))
        {
            pending.Read(new short[1]);
            recording.With(tuned).Render(0, 7, Rate);
            pending.Read(new short[10000]);
            check("reading buffered preview samples preserves the last filter",
                Preview(null).AsSpan().SequenceEqual(afterTuning));
        }

        var canceled = new CancellationToken(canceled: true);
        check("recording honours cancellation", Canceled(() => SidRecording.Record(file, 0, 2, C64Roms.None, canceled)));
        check("voice rendering honours cancellation", Canceled(() => recording.Render(0, 1, Rate, canceled)));
        static bool Canceled(Action run)
        {
            try { run(); }
            catch (OperationCanceledException) { return true; }
            return false;
        }

        Stems("reSIDfp", recording, 5513,
            "A3D9DEE0F6DEEE401FE331F758A5841CA48F6702A568807E8702757A18D309AD",
            "E4407F80F8E465D012660C892D8F47F6D20FC47840C869902B4AAAA01D34B0A7",
            "8710B0E9E3884FAB95F70B2F49794576CB5312B775871623BFFB9FEF3B8D6CBF",
            "7AAE522D036900BB29BECE0E6F64335EF6CFEA5F5C36A27F7F0BF6CA8295F1A5");
        Stems("SIDLite", recording.With(lite), 5520,
            "049F1278EB5644088F4865C78453D0319606B7867DF3F4961EA45849961A6779",
            "F37FB10A49333D08D91B0D402F8DA05151B7CBE88C7B27EFB8BD7E1F7B803561",
            "80D97A4F5628F0A03870FB07353D12AC597EC98165D6AABFC621A0D60C8EFE2F",
            "B47C534B271045A16354E29823A5809FEAFEA99D22AD6D279C838A7E018C448A");
        Stems("custom reSIDfp", recording.With(tuned), 5513,
            "C79BF364135D71F62577DBAD1F5B1158ADEB61DD939C93DAF75F9FF8A031AAF6",
            "CA2020CC92C9F8A3D4094B12433E731FB7B31D060766D51873C5505380629493",
            "7336B2FAF4EA640C7DE72954D6991D2ED7E71C2CE14A3A33EB1DC744BB840171",
            "5EC076A706257D343542A96A5DB9D21CA8B253833361B6ED51568357162B6ADF");

        void Stems(string name, SidRecording source, int length, string full1, string solo1, string full2, string solo2)
        {
            bool digital = source.Sound?.Engine == SoundEngine.SidLite;
            Compare($"{name} 6581 all voices", source.Render(0, 7, Rate), length, full1, digital);
            Compare($"{name} 6581 voice 1", source.Render(0, 1, Rate), length, solo1, digital);
            Compare($"{name} 8580 all voices", source.Render(1, 7, Rate), length, full2, digital);
            Compare($"{name} 8580 voice 1", source.Render(1, 1, Rate), length, solo2, digital);
        }

        short[] Preview(ChipSound? sound)
        {
            using var preview = new SidPreview(file, 0, Rate, C64Roms.None, sound);
            short[] samples = new short[15237];
            // The reference used one read. Split across the original 11025-sample refill boundary.
            preview.Read(samples.AsSpan(0, 17));
            preview.Read(samples.AsSpan(17, 11025));
            preview.Read(samples.AsSpan(11042));
            return samples;
        }

        void Compare(string name, short[] samples, int length, string expected, bool digital = false)
        {
            bool exact = digital || (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64);
            check($"{name} matches the native length and produces audio", samples.Length == length && samples.Any(x => x != 0));
            if (exact)
                check($"{name} matches the 0.5.6 PCM", Hash(MemoryMarshal.AsBytes(samples.AsSpan())) == expected);
        }
    }

    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    // Synthetic PSID v3. A PAL 6581 and 8580 exercise sync, the filter, OSC3 and ENV3.
    private static byte[] Probe()
    {
        byte[] sid = new byte[126 + 128 + 19];
        "PSID"u8.CopyTo(sid);
        sid[5] = 3;
        sid[7] = 124;
        sid[10] = sid[12] = sid[125] = 0x10; // init/load $1000, play $1080
        sid[13] = 0x80;
        sid[15] = sid[17] = 2;
        sid[119] = 0x94;
        sid[122] = 0x42; // second SID at $D420
        int pc = 126;
        foreach (int chip in new[] { 0, 0x20 })
        {
            void Set(int register, byte value)
            {
                sid[pc++] = 0xa9;
                sid[pc++] = value;
                sid[pc++] = 0x8d;
                sid[pc++] = (byte)(chip + register);
                sid[pc++] = 0xd4;
            }
            Set(0x18, 0x1f); Set(0x15, 6); Set(0x16, 0x38); Set(0x17, 0x91);
            Set(1, 0x22); Set(5, 4); Set(6, 0xf6); Set(4, 0x23);
            Set(0x0f, 0x13); Set(0x13, 8); Set(0x14, 0xb3); Set(0x12, 0x21);
        }
        sid[pc] = 0x60;
        ReadOnlySpan<byte> play =
        [
            0xad, 0x1b, 0xd4, 0x8d, 0x00, 0xd4, 0x8d, 0x20, 0xd4, // OSC3 -> frequency low
            0xad, 0x3c, 0xd4, 0x8d, 0x01, 0xd4, 0x8d, 0x21, 0xd4, // ENV3 -> frequency high
            0x60
        ];
        play.CopyTo(sid.AsSpan(126 + 128));
        return sid;
    }
}
