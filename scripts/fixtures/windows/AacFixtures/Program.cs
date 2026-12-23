// Writes the fixtures of Windows' AAC encoder (the Media Foundation transform and the Sink Writer) from the signals of make_signals.py:
//   aac-fixtures <signals folder> <output folder>
// The output folder gets the files and manifest.json with the encoder's version and each file's settings.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using AacFixtures;

return Generator.Run(args);

namespace AacFixtures
{
    public enum Route { SinkMp4, SinkAdts, TransformAdts }

    // Profile: MF_MT_AAC_AUDIO_PROFILE_LEVEL_INDICATION. Kbps: the offered output type's MF_MT_AUDIO_AVG_BYTES_PER_SECOND times 8 / 1000; with the variable bitrate switch it
    // selects among the offered types and is not a rate the file keeps.
    public sealed record Case(string Name, uint Profile, int Channels, int Kbps, bool Vbr, Route Route);

    public static unsafe class Generator
    {
        private const int Rate = 44100;

        private static readonly Case[] Cases =
        [
            new("windows-he-m4a-cbr-st44", 0x2C, 2, 64, false, Route.SinkMp4),
            new("windows-hev2-m4a-cbr-st44", 0x30, 2, 24, false, Route.SinkMp4),
            new("windows-he-m4a-cbr-six44", 0x2E, 6, 128, false, Route.SinkMp4),
            new("windows-he-m4a-cbr-eight44", 0x52, 8, 64, false, Route.SinkMp4),
            new("windows-lc-adts-vbr-st44", 0x29, 2, 128, true, Route.TransformAdts),
            new("windows-lc-m4a-vbr-st44", 0x29, 2, 128, true, Route.SinkMp4),
            new("windows-he-m4a-vbr-st44", 0x2C, 2, 64, true, Route.SinkMp4),
            new("windows-hev2-m4a-vbr-st44", 0x30, 2, 40, true, Route.SinkMp4),
            new("windows-he-adts-sinkwriter-st44", 0x2C, 2, 48, false, Route.SinkAdts),
            new("windows-hev2-adts-sinkwriter-st44", 0x30, 2, 24, false, Route.SinkAdts),
        ];

        public static int Run(string[] args)
        {
            string signals = args[0], output = args[1];
            Directory.CreateDirectory(output);
            Native.CoInitializeEx(IntPtr.Zero, 0);
            Native.Check(Native.MFStartup(Known.MfVersion, Known.MfStartupFull), "MFStartup");
            var files = new JsonArray();
            foreach (Case c in Cases)
            {
                string file = c.Name + (c.Route == Route.SinkMp4 ? ".m4a" : ".aac");
                string path = Path.Combine(output, file);
                string signal = Path.Combine(signals, $"s-{Rate}-{c.Channels}.wav");
                Encode(c, signal, path);
                byte[] bytes = File.ReadAllBytes(path);
                files.Add(new JsonObject
                {
                    ["name"] = c.Name,
                    ["file"] = file,
                    ["route"] = c.Route.ToString(),
                    ["profileLevelIndication"] = $"0x{c.Profile:X2}",
                    ["channels"] = c.Channels,
                    ["sampleRate"] = Rate,
                    ["kbps"] = c.Kbps,
                    ["variableBitrateSwitch"] = c.Vbr,
                    ["signal"] = Path.GetFileName(signal),
                    ["signalSha256"] = Hash(File.ReadAllBytes(signal)),
                    ["bytes"] = bytes.Length,
                    ["sha256"] = Hash(bytes),
                });
                Console.WriteLine($"{file}: {bytes.Length} bytes");
            }

            var manifest = new JsonObject { ["environment"] = Environment_(), ["files"] = files };
            File.WriteAllText(Path.Combine(output, "manifest.json"), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            return 0;
        }

        private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

        private static JsonObject Environment_()
        {
            var o = new JsonObject
            {
                ["image"] = Environment.GetEnvironmentVariable("ImageOS"),
                ["imageVersion"] = Environment.GetEnvironmentVariable("ImageVersion"),
            };
            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                o["build"] = $"{key?.GetValue("CurrentBuild")}.{key?.GetValue("UBR")}";
            var version = FileVersionInfo.GetVersionInfo(Path.Combine(Environment.SystemDirectory, "mfAACEnc.dll"));
            o["mfAACEnc"] = $"{version.FileMajorPart}.{version.FileMinorPart}.{version.FileBuildPart}.{version.FilePrivatePart}";
            return o;
        }

        private static void Encode(Case c, string signal, string path)
        {
            using var transform = Transform.Create(c.Vbr);
            using var type = Offered(transform, c);
            using var pcm = Pcm(c.Channels);
            if (c.Route == Route.TransformAdts)
            {
                type.SetUInt32(Known.AacPayloadType, 1);
                Native.Check(transform.SetInputType(0, pcm), "SetInputType");
                Native.Check(transform.SetOutputType(0, type), "SetOutputType");
                Direct(transform, signal, c.Channels, path);
                return;
            }

            // The Sink Writer takes the switch with the encoder's parameters, as a UINT32.
            using var parameters = Attrs.Create();
            if (c.Vbr) parameters.SetUInt32(Known.AacVbrSwitch, 1);
            using var attributes = Attrs.Create();
            Native.Check(attributes.SetGuid(Known.TranscodeContainerType, c.Route == Route.SinkAdts ? Known.ContainerAdts : Known.ContainerMpeg4), "container");
            using var writer = SinkWriter.Create(path, attributes);
            Native.Check(writer.AddStream(type, out uint index), "AddStream");
            Native.Check(writer.SetInputMediaType(index, pcm, c.Vbr ? parameters : null), "SetInputMediaType");
            Native.Check(writer.BeginWriting(), "BeginWriting");
            foreach (var (data, time, duration) in Blocks(signal, c.Channels))
            {
                using var sample = Sample.FromBytes(data, data.Length, time, duration);
                Native.Check(writer.WriteSample(index, sample), "WriteSample");
            }

            Native.Check(writer.Finalize_(), "Finalize");
        }

        // The output type the encoder lists (payload type 0) for the case's profile, channels, rate and bytes per second.
        private static MediaType Offered(Transform transform, Case c)
        {
            for (uint i = 0; ; i++)
            {
                transform.GetOutputAvailableType(0, i, out MediaType? type);
                if (type == null) throw new InvalidDataException("no offered output type for " + c.Name);
                type.GetUInt32(Known.AacProfileLevel, out uint profile);
                type.GetUInt32(Known.AudioRate, out uint rate);
                type.GetUInt32(Known.AudioChannels, out uint channels);
                type.GetUInt32(Known.AudioAvgBytes, out uint bytes);
                type.GetUInt32(Known.AacPayloadType, out uint payload);
                if (profile == c.Profile && rate == Rate && channels == c.Channels && bytes == c.Kbps * 125 && payload == 0) return type;
                type.Dispose();
            }
        }

        private static MediaType Pcm(int channels)
        {
            var type = MediaType.Create();
            type.SetGuid(Known.MajorType, Known.MediaAudio);
            type.SetGuid(Known.Subtype, Known.Pcm);
            type.SetUInt32(Known.AudioChannels, (uint)channels);
            type.SetUInt32(Known.AudioRate, Rate);
            type.SetUInt32(Known.AudioBits, 16);
            type.SetUInt32(Known.AudioBlockAlign, (uint)(2 * channels));
            type.SetUInt32(Known.AudioAvgBytes, (uint)(2 * channels * Rate));
            type.SetUInt32(Known.AllSamplesIndependent, 1);
            if (channels == 6) type.SetUInt32(Known.AudioChannelMask, 0x3F);
            if (channels == 8) type.SetUInt32(Known.AudioChannelMask, 0x63F);
            return type;
        }

        // The signal's data chunk in blocks of 4096 sample frames with their times in 100 ns.
        private static IEnumerable<(byte[] Data, long Time, long Duration)> Blocks(string signal, int channels)
        {
            byte[] all = File.ReadAllBytes(signal);
            int at = 12;
            while (BitConverter.ToUInt32(all, at) != 0x61746164) at += 8 + BitConverter.ToInt32(all, at + 4);
            int length = BitConverter.ToInt32(all, at + 4), block = 4096 * 2 * channels;
            at += 8;
            for (int done = 0; done < length; done += block)
            {
                int n = Math.Min(block, length - done);
                long start = done / (2 * channels) * 10_000_000L / Rate, end = (done + n) / (2 * channels) * 10_000_000L / Rate;
                yield return (all.AsSpan(at + done, n).ToArray(), start, end - start);
            }
        }

        // The transform by itself, whose ADTS output (payload type 1) needs no container.
        private static void Direct(Transform transform, string signal, int channels, string path)
        {
            Native.Check(transform.GetOutputStreamInfo(0, out OutputStreamInfo info), "GetOutputStreamInfo");
            bool provides = (info.Flags & Known.OutProvidesSamples) != 0;
            uint size = Math.Max(info.Size, 65536u);
            transform.ProcessMessage(Known.MsgBeginStreaming, IntPtr.Zero);
            transform.ProcessMessage(Known.MsgStartOfStream, IntPtr.Zero);
            using var bytes = new MemoryStream();
            foreach (var (data, time, duration) in Blocks(signal, channels))
            {
                using var sample = Sample.FromBytes(data, data.Length, time, duration);
                Native.Check(transform.ProcessInput(0, sample), "ProcessInput");
                Drain(transform, provides, size, bytes);
            }

            transform.ProcessMessage(Known.MsgEndOfStream, IntPtr.Zero);
            transform.ProcessMessage(Known.MsgDrain, IntPtr.Zero);
            Drain(transform, provides, size, bytes);
            File.WriteAllBytes(path, bytes.ToArray());
        }

        private static void Drain(Transform transform, bool provides, uint size, MemoryStream bytes)
        {
            while (true)
            {
                Sample? mine = null;
                var buffer = new OutputDataBuffer();
                if (!provides)
                {
                    mine = Sample.Create();
                    using var memory = MBuffer.Create(size);
                    mine.AddBuffer(memory);
                    buffer.Sample = mine.P;
                }

                int hr = transform.ProcessOutput(ref buffer, out _);
                if (buffer.Events != IntPtr.Zero) new Unk(buffer.Events).Dispose();
                using Sample? got = provides ? (buffer.Sample != IntPtr.Zero ? new Sample(buffer.Sample) : null) : mine;
                if (hr == Known.MF_E_TRANSFORM_NEED_MORE_INPUT) return;
                Native.Check(hr, "ProcessOutput");
                if (got != null) bytes.Write(got.ReadBytes());
            }
        }
    }
}
