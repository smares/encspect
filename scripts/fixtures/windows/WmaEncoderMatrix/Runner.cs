// One job: encode a WAV through Media Foundation's Sink Writer to an ASF file with the WMA encoder, setting the job's properties on the encoder through its IPropertyStore, and read every
// property back. The record names each stage's HRESULT; a refusal ends the job and is never tried again another way.
//
// Route "config": the properties go to the Sink Writer's own encoder through MF_SINK_WRITER_ENCODER_CONFIG (the encoding parameters of SetInputMediaType), before its output type is set.
// Route "service": the base properties go that way and the job's own after SetInputMediaType, through IMFSinkWriter::GetServiceForStream (GUID_NULL, IPropertyStore).
// The output type is picked from the ones a second, standalone encoder enumerates with the same properties set (the types depend on VBRENABLED and the like), as the Sink Writer cannot list them.
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WmaDecodeProbe;

namespace WmaEncoderMatrix;

public static class Runner
{
    private const int NoMoreTypes = unchecked((int)0xC00D36B9);

    public static string Hr(int hr) => "0x" + ((uint)hr).ToString("X8");

    private sealed class Pcm
    {
        public byte[] Format = Array.Empty<byte>();
        public byte[] Data = Array.Empty<byte>();
    }

    public static JsonObject Run(Job job, string signals, string outDir)
    {
        var rec = new JsonObject
        {
            ["file"] = job.File,
            ["codec"] = job.CodecName,
            ["format"] = job.Format.Name,
            ["channels"] = job.Format.Channels,
            ["sampleRate"] = job.Format.Rate,
            ["bits"] = job.Format.Bits,
            ["signal"] = job.Signal,
            ["job"] = job.Id,
            ["route"] = job.Route,
            ["probe"] = job.Probe,
            ["props"] = new JsonArray(job.Props.Select(p => (JsonNode)new JsonObject { ["name"] = p.Name, ["value"] = Node(p.Value), ["base"] = p.Base }).ToArray()),
        };
        var stages = new JsonArray();
        rec["stages"] = stages;
        string? failed = null;

        bool Stage(string name, int hr, bool essential = true)
        {
            stages.Add(new JsonObject { ["stage"] = name, ["hr"] = Hr(hr) });
            if (hr < 0 && essential && failed == null)
            {
                failed = name;
            }

            return hr >= 0;
        }

        var com = new List<object>();
        try
        {
            Execute(job, signals, outDir, rec, stages, Stage, com, () => failed);
        }
        catch (Exception ex)
        {
            rec["exception"] = ex.GetType().Name + ": " + ex.Message;
            failed ??= "exception";
        }
        finally
        {
            foreach (var o in com)
            {
                try
                {
                    Marshal.ReleaseComObject(o);
                }
                catch (ArgumentException)
                {
                }
            }
        }

        string wma = Path.Combine(outDir, "wma", job.File);
        if (Plan.Video != "none" && File.Exists(Path.ChangeExtension(wma, ".wmv")))
        {
            File.Move(Path.ChangeExtension(wma, ".wmv"), wma, true);
        }

        rec["bytes"] = File.Exists(wma) ? new FileInfo(wma).Length : 0;
        rec["status"] = failed == null ? "ok" : "failed at " + failed;
        return rec;
    }

    private static void Execute(Job job, string signals, string outDir, JsonObject rec, JsonArray stages, Func<string, int, bool, bool> stage, List<object> com, Func<string?> failed)
    {
        bool Stage(string name, int hr, bool essential = true) => stage(name, hr, essential);

        string wavPath = Path.Combine(signals, $"{job.Signal}-{job.Format.Name}.wav");
        if (!File.Exists(wavPath))
        {
            Stage("signal", unchecked((int)0x80070002));
            return;
        }

        var pcm = ReadWav(wavPath, job.Format);
        rec["pcmBytes"] = pcm.Data.Length;
        rec["wavSha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(wavPath))).ToLowerInvariant();

        int hr = Native.MFCreateMediaType(out var inType);
        if (!Stage("createInputType", hr))
        {
            return;
        }

        com.Add(inType);
        if (!Stage("initInputType", Native.MFInitMediaTypeFromWaveFormatEx(inType, pcm.Format, (uint)pcm.Format.Length)))
        {
            return;
        }

        // The properties in the order they are set, the placeholder for the original format resolved.
        var props = job.Props.Select(p => (Def: Props.Get(p.Name), p.Value, p.Base)).ToList();
        object Resolve(object v) => v is "input-format" ? pcm.Format : v;

        // The standalone encoder: enumerates the output types for these properties.
        var enumerated = new JsonArray();
        rec["enumerated"] = enumerated;
        var types = new List<(IMFMediaType Type, byte[] Wfx, long Quality)>();
        object? encoder = null;
        try
        {
            encoder = Activator.CreateInstance(Type.GetTypeFromCLSID(Native2.ClsidWmaEncoder)!);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or NullReferenceException)
        {
            rec["enumException"] = ex.Message;
            Stage("createEncoder", ex is COMException ce ? ce.HResult : unchecked((int)0x80004005));
            return;
        }

        com.Add(encoder!);
        var mft = (IMFTransform)encoder!;
        var store = encoder as IPropertyStore;
        Stage("createEncoder", 0);
        var enumSets = new JsonArray();
        rec["enumSetProps"] = enumSets;
        foreach (var (def, value, isBase) in props)
        {
            int setHr = SetValue(store, def, Resolve(value), out int commitHr);
            enumSets.Add(new JsonObject { ["name"] = def.Name, ["hr"] = Hr(setHr), ["commit"] = Hr(commitHr) });
        }

        if (!Stage("enumSetInputType", mft.SetInputType(0, inType, 0)))
        {
            return;
        }

        for (uint i = 0; ; i++)
        {
            hr = mft.GetOutputAvailableType(0, i, out var t);
            if (hr == NoMoreTypes)
            {
                break;
            }

            if (hr < 0 || t == null)
            {
                Stage("enumOutputType", hr);
                break;
            }

            com.Add(t);
            byte[] wfx = Wfx(t);
            long quality = -1;
            if (store != null && Props.TryKey(Props.Get("MOST_RECENTLY_ENUMERATED_VBRQUALITY"), out var qk) && store.GetValue(ref qk, out var qv) >= 0 && Props.Read(qv) is uint q)
            {
                quality = q;
            }

            types.Add((t, wfx, quality));
            var d = Format.DescribeWfx(wfx);
            enumerated.Add(new JsonObject
            {
                ["index"] = (int)i,
                ["tag"] = (int)d["tag"]!,
                ["channels"] = (int)d["channels"]!,
                ["sampleRate"] = (int)d["sampleRate"]!,
                ["bits"] = (int)d["bitsPerSample"]!,
                ["avgBytesPerSec"] = wfx.Length >= 12 ? (long)BinaryPrimitives.ReadUInt32LittleEndian(wfx.AsSpan(8, 4)) : 0,
                ["vbrQuality"] = quality,
                ["extra"] = wfx.Length > 18 ? Format.Hex(wfx.AsSpan(18).ToArray(), 40) : "",
            });
        }

        rec["enumeratedCount"] = types.Count;
        var fmtMatches = types.Where(t =>
        {
            var d = Format.DescribeWfx(t.Wfx);
            return (int)d["tag"]! == job.FormatTag && (int)d["channels"]! == job.Format.Channels && (int)d["sampleRate"]! == job.Format.Rate;
        }).ToList();
        var withBits = fmtMatches.Where(t => (int)Format.DescribeWfx(t.Wfx)["bitsPerSample"]! == job.Format.Bits).ToList();
        if (withBits.Count > 0)
        {
            fmtMatches = withBits;
        }

        rec["matchingCount"] = fmtMatches.Count;
        if (fmtMatches.Count == 0)
        {
            Stage("selectOutputType", unchecked((int)0xC00D36B4));
            return;
        }

        bool vbr = props.LastOrDefault(p => p.Def.Name == "VBRENABLED").Value is true;
        var chosen = vbr
            ? fmtMatches.OrderBy(t => Math.Abs(t.Quality - DesiredQuality(props, job.Codec))).First()
            : fmtMatches.OrderBy(t => Math.Abs((long)BinaryPrimitives.ReadUInt32LittleEndian(t.Wfx.AsSpan(8, 4)) - (job.TargetBytes ?? Plan.TargetBytesPerSecond(job.Codec, job.Format)))).First();
        rec["chosenIndex"] = types.IndexOf(chosen);
        rec["outputFormat"] = Format.Hex(chosen.Wfx, 80);
        Stage("selectOutputType", 0);

        // The Sink Writer.
        Directory.CreateDirectory(Path.Combine(outDir, "wma"));
        string path = Path.GetFullPath(Path.Combine(outDir, "wma", job.File));
        if (Plan.Video != "none")
        {
            path = Path.ChangeExtension(path, ".wmv");
        }

        if (File.Exists(path))
        {
            File.Delete(path);
        }

        if (!Stage("createSinkWriter", Native2.MFCreateSinkWriterFromURL(path, IntPtr.Zero, null, out var writer)))
        {
            return;
        }

        com.Add(writer);
        if (Plan.AvgBitrate > 0 && chosen.Type is IMFAttributes outAttributes)
        {
            var avgBitrate = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
            Stage("setAvgBitrate", outAttributes.SetUINT32(ref avgBitrate, Plan.AvgBitrate), false);
            rec["declaredAvgBitrate"] = Plan.AvgBitrate;
        }

        if (!Stage("addStream", writer.AddStream(chosen.Type, out uint stream)))
        {
            return;
        }

        IMFAttributes? attributes = null;
        var configSet = new JsonArray();
        rec["configSetProps"] = configSet;
        var viaConfig = props.Where(p => job.Route == "config" || p.Base).ToList();
        if (viaConfig.Count > 0)
        {
            var iid = Native2.IidPropertyStore;
            if (!Stage("createPropertyStore", Native2.PSCreateMemoryPropertyStore(ref iid, out var memory)))
            {
                return;
            }

            com.Add(memory);
            var memStore = (IPropertyStore)memory;
            foreach (var (def, value, _) in viaConfig)
            {
                int setHr = SetValue(memStore, def, Resolve(value), out int commitHr);
                configSet.Add(new JsonObject { ["name"] = def.Name, ["hr"] = Hr(setHr), ["commit"] = Hr(commitHr) });
            }

            Stage("createAttributes", Native2.MFCreateAttributes(out attributes, 1));
            if (attributes != null)
            {
                com.Add(attributes);
                var key = Native2.EncoderConfig;
                Stage("setEncoderConfig", attributes.SetUnknown(ref key, memStore));
            }
        }

        if (!Stage("setInputMediaType", writer.SetInputMediaType(stream, inType, attributes)))
        {
            return;
        }

        VideoTrack? video = null;
        if (Plan.Video != "none")
        {
            video = new VideoTrack(Plan.Video == "quality");
            if (!video.Add(writer, com, (name, result) => Stage(name, result)))
            {
                return;
            }
        }

        // The encoder's own property store.
        IPropertyStore? live = null;
        {
            var service = Guid.Empty;
            var iid = Native2.IidPropertyStore;
            hr = writer.GetServiceForStream(stream, ref service, ref iid, out IntPtr ptr);
            if (Stage("getServiceForStream", hr, false) && ptr != IntPtr.Zero)
            {
                live = (IPropertyStore)Marshal.GetObjectForIUnknown(ptr);
                Marshal.Release(ptr);
                com.Add(live);
            }
        }

        var svcSet = new JsonArray();
        rec["serviceSetProps"] = svcSet;
        if (job.Route == "service")
        {
            foreach (var (def, value, isBase) in props.Where(p => !p.Base))
            {
                int setHr = SetValue(live, def, Resolve(value), out int commitHr);
                svcSet.Add(new JsonObject { ["name"] = def.Name, ["hr"] = Hr(setHr), ["commit"] = Hr(commitHr) });
            }
        }

        rec["before"] = ReadAll(live, job.Codec, after: false);
        if (!Stage("beginWriting", writer.BeginWriting()))
        {
            return;
        }

        int frameBytes = job.Format.Channels * job.Format.Bits / 8;
        int chunk = job.Format.Rate / 10 * frameBytes;
        long position = 0;
        for (int offset = 0; offset < pcm.Data.Length; offset += chunk)
        {
            if (video != null && (hr = video.WriteNext(writer)) < 0)
            {
                Stage("writeVideo", hr);
                return;
            }

            int n = Math.Min(chunk, pcm.Data.Length - offset);
            Native.MFCreateSample(out var sample);
            Native.MFCreateMemoryBuffer((uint)n, out var buffer);
            buffer.Lock(out IntPtr memory, out _, out _);
            Marshal.Copy(pcm.Data, offset, memory, n);
            buffer.Unlock();
            buffer.SetCurrentLength((uint)n);
            sample.AddBuffer(buffer);
            long frames = n / frameBytes;
            sample.SetSampleTime(position * 10_000_000L / job.Format.Rate);
            sample.SetSampleDuration(frames * 10_000_000L / job.Format.Rate);
            position += frames;
            hr = writer.WriteSample(stream, sample);
            Marshal.ReleaseComObject(sample);
            Marshal.ReleaseComObject(buffer);
            if (hr < 0)
            {
                Stage("writeSample", hr);
                return;
            }
        }

        Stage("writeSample", 0);
        Stage("finalize", writer.FinalizeWriter());
        rec["after"] = ReadAll(live, job.Codec, after: true);
    }

    private static long DesiredQuality(List<(PropDef Def, object Value, bool Base)> props, char codec)
    {
        var q = props.LastOrDefault(p => p.Def.Name == "DESIRED_VBRQUALITY").Value;
        return q is uint u ? u : codec == 'L' ? 100 : 75;
    }

    public static JsonNode? Node(object? value) => value switch
    {
        null => null,
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        uint u => JsonValue.Create((long)u),
        long l => JsonValue.Create(l),
        float f => JsonValue.Create((double)f),
        double d => JsonValue.Create(d),
        string s => JsonValue.Create(s),
        _ => JsonValue.Create(value.ToString()),
    };

    // The result of SetValue; Commit is called after a successful one and its result is kept apart (the standalone encoder answers E_NOTIMPL after a value that was set).
    internal static int SetValue(IPropertyStore? store, PropDef def, object value, out int commit)
    {
        commit = 0;
        if (store == null)
        {
            return unchecked((int)0x80004003);
        }

        if (!Props.TryKey(def, out var key))
        {
            return unchecked((int)0x80070490);
        }

        var v = Props.Make(def, value);
        int hr = store.SetValue(ref key, ref v);
        if (hr >= 0)
        {
            commit = store.Commit();
        }

        return hr;
    }

    private static JsonNode ReadAll(IPropertyStore? store, char codec, bool after)
    {
        if (store == null)
        {
            return JsonValue.Create("no property store")!;
        }

        var result = new JsonObject();
        foreach (var def in Props.All)
        {
            if (def.Name == "ENDOFPASS" || (!after && Props.OnlyAfter.Contains(def.Name)) || (!after && def.Name.StartsWith("STAT_")))
            {
                continue;
            }

            if (!Props.TryKey(def, out var key))
            {
                result[def.Name] = "key not in the header";
                continue;
            }

            int hr = store.GetValue(ref key, out var v);
            var entry = new JsonObject { ["hr"] = Hr(hr) };
            if (hr >= 0)
            {
                entry["vt"] = (int)v.Vt;
                entry["value"] = Node(Props.Read(v));
                Native2.PropVariantClear(ref v);
            }

            result[def.Name] = entry;
        }

        return result;
    }

    private static byte[] Wfx(IMFMediaType type)
    {
        if (Native.MFCreateWaveFormatExFromMFMediaType(type, out IntPtr ptr, out uint size, 0) < 0 || ptr == IntPtr.Zero)
        {
            return Array.Empty<byte>();
        }

        var bytes = new byte[size];
        Marshal.Copy(ptr, bytes, 0, (int)size);
        Native.CoTaskMemFree(ptr);
        return bytes;
    }

    private static Pcm ReadWav(string path, Fmt f)
    {
        var bytes = File.ReadAllBytes(path);
        int pos = 12;
        var pcm = new Pcm();
        while (pos + 8 <= bytes.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos + 4, 4));
            if (id == "data")
            {
                pcm.Data = bytes.AsSpan(pos + 8, Math.Min(size, bytes.Length - pos - 8)).ToArray();
            }

            pos += 8 + size + (size & 1);
        }

        pcm.Format = PcmFormat(f);
        return pcm;
    }

    // WAVEFORMATEX for 16-bit mono and stereo, WAVEFORMATEXTENSIBLE (channel mask, PCM sub-format) otherwise.
    public static byte[] PcmFormat(Fmt f)
    {
        int align = f.Channels * f.Bits / 8;
        bool plain = f.Bits == 16 && f.Channels <= 2;
        var b = new byte[plain ? 18 : 40];
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0), plain ? (ushort)1 : (ushort)0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), (ushort)f.Channels);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), (uint)f.Rate);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), (uint)(f.Rate * align));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(12), (ushort)align);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(14), (ushort)f.Bits);
        if (!plain)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(16), 22);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(18), (ushort)f.Bits);
            uint mask = f.Channels switch { 1 => 4u, 2 => 3u, 6 => 0x3Fu, 8 => 0x63Fu, _ => (1u << f.Channels) - 1 };
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(20), mask);
            new Guid("00000001-0000-0010-8000-00aa00389b71").TryWriteBytes(b.AsSpan(24));
        }

        return b;
    }
}
