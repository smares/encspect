// Lists every audio format the Windows Media Format SDK's codec enumeration gives (wmvcore.dll, IWMCodecInfo3), and encodes WAVs in
// them through the SDK's writer, alone or with a real Windows Media Video stream beside the audio (docs/development.md, "WMA audio
// beside video"). The SDK is a black box. Runs only on Windows (windows-wma-formats.yml).
//
//   wma-formats list <formats.jsonl>                        one line per codec, mode and format
//   wma-formats signals <formats.jsonl> <part>              the WAVs the encodes need: kind, channels, rate, bits, seconds
//   wma-formats formats <formats.jsonl> <signals> <out>     every constant bitrate format and the marked ones of the other modes, and a few with video
//   wma-formats lossless <formats.jsonl> <signals> <out>    Lossless without video, beside constant bitrate video and beside quality-based video
//   wma-formats repeats <formats.jsonl> <signals> <out>     the same encode three times without video, and Professional signals that go from quiet to loud
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Encspect;

namespace WmaFormats;

public sealed record Format(string Codec, uint CodecIndex, bool IsVbr, int Passes, uint Index, string Name, string Tag, int Channels, int Rate, int Bits, int Bitrate, int BytesPerSecond, int BlockAlign, string CodecData, uint BufferWindow)
{
    // "(A/V)" and "Low Delay" stand in the names, as Microsoft's documentation says
    public bool IsMarked => Name.Contains("A/V", StringComparison.OrdinalIgnoreCase) || Name.Contains("low delay", StringComparison.OrdinalIgnoreCase);

    public string Key => $"{Tag[2..]}-{(IsVbr ? "vbr" : "cbr")}{Passes}-{Index:000}{(IsMarked ? "-av" : "")}";

    public double Seconds => Tag == "0x0163" ? 2 : Channels > 2 || Rate > 48000 ? 1.5 : 3;
}

public sealed record Encode(Format Format, string Kind, string Video);

[ComImport, Guid("96406BCF-2B2B-11d3-B36B-00C04F6108FF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IWMVideoMediaProps
{
    void GetMajorType(out Guid type);
    void GetMediaType(IntPtr type, ref uint size);
    void SetMediaType(IntPtr type);
    void GetMaxKeyFrameSpacing(out long time);
    void SetMaxKeyFrameSpacing(long time);
    void GetQuality(out uint quality);
    void SetQuality(uint quality);
}

public static class Program
{
    private const uint TypeDword = 0, TypeBool = 3, Version9 = 0x00090000;
    private const int Width = 320, Height = 240, FrameRate = 10, VideoBitrate = 300_000;
    private static readonly string[] Kinds = ["tones", "noise", "speech", "clicks"];
    private static readonly string[] LosslessKinds =
    [
        "tones", "speech", "extremes",
        .. from type in new[] { "intnoise", "int2noise", "arnoise", "lftone", "lfstack", "dc", "ramp", "switch" }
           from variant in new[] { "mid-indep", "full-same", "full-anti", "quiet-corr" }
           select $"{type}-{variant}",
    ];

    private static readonly Guid VideoInfo = new("05589f80-c356-11ce-bf01-00aa0055595a"), Rgb24 = new("e436eb7d-524f-11ce-9f53-0020af0ba770");
    private static Guid _audio = new("73647561-0000-0010-8000-00AA00389B71"), _video = new("73646976-0000-0010-8000-00AA00389B71");

    [DllImport("wmvcore.dll", PreserveSig = false)]
    private static extern void WMCreateProfileManager(out IWMProfileManager manager);

    [DllImport("wmvcore.dll", PreserveSig = false)]
    private static extern void WMCreateWriter(IntPtr reserved, out IWMWriter writer);

    [MTAThread]
    public static int Main(string[] args)
    {
        switch (args)
        {
            case ["list", var path]:
                return List(path);
            case ["signals", var path, var part]:
                foreach (string line in Plan(part, Load(path)).Select(e => FormattableString.Invariant($"{e.Kind} {e.Format.Channels} {e.Format.Rate} {e.Format.Bits} {e.Format.Seconds}")).Distinct())
                {
                    Console.WriteLine(line);
                }

                return 0;
            case ["formats" or "lossless" or "repeats", var path, var signals, var output]:
                return Run(Plan(args[0], Load(path)), signals, output);
            default:
                Console.Error.WriteLine("usage: wma-formats list|signals|formats|lossless|repeats ...");
                return 2;
        }
    }

    private static List<Format> Load(string path) => File.ReadLines(path).Select(l => JsonSerializer.Deserialize<Format>(l)).ToList();

    // Part "repeats": whether an encode without video repeats itself ("again" and "third" are written like "none"), for Professional at 32 kbit/s, whose codec data ends in C6 20,
    // and two controls; and the Professional formats of 128 kbit/s and more with signals that change from quiet to loud, to find frames the analyzer cannot read.
    private static IEnumerable<Encode> Repeats(List<Format> all) =>
        (from f in all
         where f.Passes == 1 && !f.IsVbr && f.Channels == 2 && (f.CodecData.EndsWith("C620", StringComparison.Ordinal) || (f.Rate == 44100 && f.Bitrate is > 60000 and < 68000 && f.Tag is "0x0161" or "0x0162"))
         from kind in Kinds
         from video in new[] { "none", "again", "third", "cbr", "quality" }
         select new Encode(f, kind, video))
            .Concat(from f in all
                    where f.Tag == "0x0162" && f.Passes == 1 && !f.IsMarked && (f.IsVbr || f.Bitrate >= 126000)
                    from kind in new[] { "tones", "extremes", "switch-full-same", "switch-full-anti", "switch-mid-indep", "switch-quiet-corr" }
                    select new Encode(f, kind, "hunt"));

    private static IEnumerable<Encode> Plan(string part, List<Format> all) => part == "repeats" ? Repeats(all) : part == "lossless"
        ? from f in all
          where f.Tag == "0x0163" && f.IsVbr && ((f.Channels, f.Rate, f.Bits) is (2, 44100, 16) or (2, 44100, 24) or (6, 48000, 24) || f.IsMarked)
          group f by (f.Name, f.IsMarked) into same
          let f = same.First()
          from kind in LosslessKinds
          from video in new[] { "none", "cbr", "quality" }
          select new Encode(f, kind, video)
        : (from f in all where f.Tag != "0x0163" && f.Passes == 1 && (!f.IsVbr || f.IsMarked) from kind in Kinds select new Encode(f, kind, "none"))
            .Concat(from f in ForVideo(all) from kind in new[] { "speech", "noise" } from video in new[] { "cbr", "quality" } select new Encode(f, kind, video));

    // Standard and Professional: the marked constant bitrate stereo formats next to 32, 64, 128 and 192 kbit/s, and the unmarked ones next to the same rates.
    private static IEnumerable<Format> ForVideo(List<Format> all) =>
        (from f in all
         where f.Passes == 1 && !f.IsVbr && f.Channels == 2 && f.Tag is "0x0161" or "0x0162" && f.Rate is 32000 or 44100
         group f by (f.Tag, f.IsMarked) into g
         from target in new[] { 32000, 64000, 128000, 192000 }
         select g.MinBy(f => (Math.Abs(f.Bitrate - target), f.Rate == 44100 ? 0 : 1, f.Index))).Distinct();

    private static string Hr(Exception e) => $"0x{e.HResult:X8} {e.Message}";

    private static int List(string path)
    {
        using var output = new StreamWriter(path);
        WMCreateProfileManager(out var manager);
        var info = (IWMCodecInfo3)manager;
        info.GetCodecInfoCount(ref _audio, out uint codecs);
        for (uint c = 0; c < codecs; c++)
        {
            string codec = CodecName(info, _audio, c);
            foreach ((bool vbr, int passes) in new[] { (false, 1), (false, 2), (true, 1), (true, 2) })
            {
                string set = Select(info, _audio, c, vbr, passes);
                uint count = 0;
                try
                {
                    info.GetCodecFormatCount(ref _audio, c, out count);
                }
                catch (Exception e)
                {
                    set += " count: " + Hr(e);
                }

                Console.WriteLine($"{codec}, {(vbr ? "VBR" : "CBR")}, {passes} pass(es): {count} formats ({set.Trim()})");
                for (uint i = 0; i < count; i++)
                {
                    try
                    {
                        var name = new StringBuilder(512);
                        uint length = 512;
                        info.GetCodecFormatDesc(ref _audio, c, i, out var config, name, ref length);
                        byte[] wave = Wave((IWMMediaProps)config);
                        config.GetBufferWindow(out uint window);
                        config.GetBitrate(out uint bitrate);
                        int extra = wave.Length >= 18 ? BitConverter.ToUInt16(wave, 16) : 0;
                        var format = new Format(codec, c, vbr, passes, i, name.ToString(), $"0x{BitConverter.ToUInt16(wave, 0):X4}", BitConverter.ToUInt16(wave, 2), BitConverter.ToInt32(wave, 4), BitConverter.ToUInt16(wave, 14), (int)bitrate, BitConverter.ToInt32(wave, 8), BitConverter.ToUInt16(wave, 12), Convert.ToHexString(wave.AsSpan(18, extra)), window);
                        output.WriteLine(JsonSerializer.Serialize(format));
                        Console.WriteLine($"  {i}: {format.Name} | {format.Tag} {format.Channels} ch {format.Rate} Hz {format.Bits} bits {bitrate} bit/s, block align {format.BlockAlign}, codec data {format.CodecData}, window {window} ms");
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine($"  {i}: {Hr(e)}");
                    }
                }
            }
        }

        info.GetCodecInfoCount(ref _video, out uint videos);
        for (uint c = 0; c < videos; c++)
        {
            Console.WriteLine("video codec: " + CodecName(info, _video, c));
        }

        return 0;
    }

    private static string CodecName(IWMCodecInfo3 info, Guid kind, uint codec)
    {
        var name = new StringBuilder(512);
        uint length = 512;
        info.GetCodecName(ref kind, codec, name, ref length);
        return name.ToString();
    }

    private static string Select(IWMCodecInfo3 info, Guid kind, uint codec, bool vbr, int passes) => Set(info, kind, codec, "_VBRENABLED", TypeBool, vbr ? 1 : 0) + " " + Set(info, kind, codec, "_PASSESUSED", TypeDword, passes);

    private static string Set(IWMCodecInfo3 info, Guid kind, uint codec, string name, uint type, int value)
    {
        try
        {
            info.SetCodecEnumerationSetting(ref kind, codec, name, type, BitConverter.GetBytes(value), 4);
            return $"{name}={value}";
        }
        catch (Exception e)
        {
            return $"{name}={value} failed {Hr(e)}";
        }
    }

    private static byte[] Wave(IWMMediaProps props)
    {
        uint size = 0;
        props.GetMediaType(IntPtr.Zero, ref size);
        IntPtr buffer = Marshal.AllocCoTaskMem((int)size);
        try
        {
            props.GetMediaType(buffer, ref size);
            var type = Marshal.PtrToStructure<WmMediaType>(buffer);
            byte[] wave = new byte[type.FormatSize];
            Marshal.Copy(type.Format, wave, 0, wave.Length);
            return wave;
        }
        finally
        {
            Marshal.FreeCoTaskMem(buffer);
        }
    }

    // <out>/<video>/<file>, the same file name for the twins; <out>/encodes.jsonl holds a record of each.
    private static int Run(IEnumerable<Encode> plan, string signals, string output)
    {
        Directory.CreateDirectory(output);
        using var records = new StreamWriter(Path.Combine(output, "encodes.jsonl"));
        int written = 0, failed = 0;
        foreach (var e in plan)
        {
            var f = e.Format;
            string file = $"{e.Video}/{f.Key}-{e.Kind}.wma", error = null, phase = "";
            Directory.CreateDirectory(Path.Combine(output, e.Video));
            try
            {
                Write(f, Path.Combine(signals, $"{e.Kind}-{f.Channels}ch-{f.Rate}-{f.Bits}.wav"), Path.Combine(output, file), e.Video, ref phase);
                written++;
            }
            catch (Exception problem)
            {
                error = phase + ": " + Hr(problem);
                failed++;
                Console.WriteLine($"{file} ({f.Name}): {error}");
            }

            records.WriteLine(JsonSerializer.Serialize(new { File = file, e.Kind, e.Video, Format = f, Error = error }));
        }

        Console.WriteLine($"{written} files written, {failed} failed");
        return 0;
    }

    private static void Write(Format f, string wavPath, string path, string video, ref string phase)
    {
        phase = "the format";
        WMCreateProfileManager(out var manager);
        var info = (IWMCodecInfo3)manager;
        Select(info, _audio, f.CodecIndex, f.IsVbr, f.Passes);
        info.GetCodecFormat(ref _audio, f.CodecIndex, f.Index, out var config);
        config.SetStreamNumber(1);
        config.SetStreamName("Audio");
        config.SetConnectionName("Audio");
        if (f.IsVbr)
        {
            var vault = (IWMPropertyVault)config;
            vault.SetProperty("_VBRENABLED", TypeBool, BitConverter.GetBytes(1), 4);
            if (f.Tag == "0x0163")
            {
                vault.SetProperty("_VBRQUALITY", TypeDword, BitConverter.GetBytes(100), 4);
            }
        }

        phase = "the profile";
        manager.CreateEmptyProfile(Version9, out var profile);
        profile.AddStream(config);
        if (video is "cbr" or "quality")
        {
            phase = "the video stream";
            profile.AddStream(VideoStream(info, video == "quality"));
        }

        phase = "the writer";
        WMCreateWriter(IntPtr.Zero, out var writer);
        writer.SetProfile(profile);
        writer.SetOutputFilename(path);
        byte[] wav = File.ReadAllBytes(wavPath);
        Wmf.ReadWav(wav, out int at, out int length, out int channels, out int rate, out int bits);
        uint audioInput = 0, videoInput = 0;
        writer.GetInputCount(out uint inputs);
        for (uint i = 0; i < inputs; i++)
        {
            writer.GetInputProps(i, out var props);
            props.GetMajorType(out var major);
            if (major == _audio)
            {
                audioInput = i;
                phase = "the audio input";
                IntPtr type = Wmf.PcmType(channels, rate, bits, channels > 2 || bits > 16, out IntPtr format);
                props.SetMediaType(type);
                Marshal.FreeCoTaskMem(type);
                Marshal.FreeCoTaskMem(format);
            }
            else
            {
                videoInput = i;
                phase = "the video input";
                SetVideoInput(props);
            }

            writer.SetInputProps(i, props);
        }

        phase = "writing";
        writer.BeginWriting();
        int frameSize = channels * (bits / 8), chunk = rate / FrameRate * frameSize;
        long frames = 0;
        int picture = 0;
        for (int offset = 0; offset < length; offset += chunk)
        {
            if (video is "cbr" or "quality")
            {
                Sample(writer, videoInput, picture * 10_000_000L / FrameRate, Picture(picture), 0, Width * Height * 3);
                picture++;
            }

            int size = Math.Min(chunk, length - offset);
            Sample(writer, audioInput, frames * 10_000_000L / rate, wav, at + offset, size);
            frames += size / frameSize;
        }

        phase = "the end";
        writer.EndWriting();
        Marshal.ReleaseComObject(writer);
    }

    private static void Sample(IWMWriter writer, uint input, long time, byte[] data, int at, int size)
    {
        writer.AllocateSample((uint)size, out var sample);
        sample.GetBuffer(out IntPtr buffer);
        Marshal.Copy(data, at, buffer, size);
        sample.SetLength((uint)size);
        writer.WriteSample(input, (ulong)time, 0, sample);
        Marshal.ReleaseComObject(sample);
    }

    // A gradient that moves, with some detail for the encoder to spend bits on.
    private static byte[] Picture(int n)
    {
        byte[] data = new byte[Width * Height * 3];
        for (int y = 0, i = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                data[i++] = (byte)(x + n * 7);
                data[i++] = (byte)(y * 2 + n * 3);
                data[i++] = (byte)((x ^ y) + n * 5);
            }
        }

        return data;
    }

    private static IWMStreamConfig VideoStream(IWMCodecInfo3 info, bool isQualityBased)
    {
        info.GetCodecInfoCount(ref _video, out uint count);
        uint codec = Enumerable.Range(0, (int)count).Select(i => (uint)i).First(i => CodecName(info, _video, i) is var n && n.Contains("Video 9") && !n.Contains("Screen") && !n.Contains("Advanced") && !n.Contains("Image"));
        Select(info, _video, codec, isQualityBased, 1);
        info.GetCodecFormat(ref _video, codec, 0, out var config);
        config.SetStreamNumber(2);
        config.SetStreamName("Video");
        config.SetConnectionName("Video");
        config.SetBitrate(VideoBitrate);
        config.SetBufferWindow(3000);
        var props = (IWMVideoMediaProps)config;
        uint size = 0;
        props.GetMediaType(IntPtr.Zero, ref size);
        IntPtr buffer = Marshal.AllocCoTaskMem((int)size);
        props.GetMediaType(buffer, ref size);
        Fill(Marshal.PtrToStructure<WmMediaType>(buffer).Format, VideoBitrate, false);
        props.SetMediaType(buffer);
        Marshal.FreeCoTaskMem(buffer);
        props.SetMaxKeyFrameSpacing(80_000_000);
        props.SetQuality(50);
        if (isQualityBased)
        {
            var vault = (IWMPropertyVault)config;
            vault.SetProperty("_VBRENABLED", TypeBool, BitConverter.GetBytes(1), 4);
            vault.SetProperty("_VBRQUALITY", TypeDword, BitConverter.GetBytes(75), 4);
        }

        return config;
    }

    // VIDEOINFOHEADER: the source and target rectangles, the bitrate, the frame's duration and a BITMAPINFOHEADER.
    private static void Fill(IntPtr header, int bitrate, bool isInput)
    {
        foreach (int rectangle in new[] { 0, 16 })
        {
            Marshal.WriteInt32(header, rectangle, 0);
            Marshal.WriteInt32(header, rectangle + 4, 0);
            Marshal.WriteInt32(header, rectangle + 8, Width);
            Marshal.WriteInt32(header, rectangle + 12, Height);
        }

        Marshal.WriteInt32(header, 32, bitrate);
        Marshal.WriteInt32(header, 36, 0);
        Marshal.WriteInt64(header, 40, 10_000_000 / FrameRate);
        Marshal.WriteInt32(header, 52, Width);
        Marshal.WriteInt32(header, 56, Height);
        if (isInput)
        {
            Marshal.WriteInt32(header, 48, 40);
            Marshal.WriteInt16(header, 60, 1);
            Marshal.WriteInt16(header, 62, 24);
            Marshal.WriteInt32(header, 64, 0);
            Marshal.WriteInt32(header, 68, Width * Height * 3);
            for (int i = 72; i < 88; i += 4)
            {
                Marshal.WriteInt32(header, i, 0);
            }
        }
    }

    private static void SetVideoInput(IWMInputMediaProps props)
    {
        IntPtr header = Marshal.AllocCoTaskMem(88), pointer = Marshal.AllocCoTaskMem(Marshal.SizeOf<WmMediaType>());
        Fill(header, Width * Height * 24 * FrameRate, true);
        Marshal.StructureToPtr(new WmMediaType { MajorType = _video, SubType = Rgb24, FixedSizeSamples = 1, SampleSize = Width * Height * 3, FormatType = VideoInfo, FormatSize = 88, Format = header }, pointer, false);
        props.SetMediaType(pointer);
        Marshal.FreeCoTaskMem(pointer);
        Marshal.FreeCoTaskMem(header);
    }
}
