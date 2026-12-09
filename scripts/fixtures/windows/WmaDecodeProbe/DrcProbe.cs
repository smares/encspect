// Dynamic range control of Microsoft's WMA decoder, a black-box probe (docs/development.md, "WMA dynamic range gain"). The WMA decoder DMO is given decoder properties
// (MFPKEY_WMADEC_DRCMODE, WMADRC_AVGREF, PEAKREF, AVGTARGET, PEAKTARGET) through its IPropertyStore, decodes each file once for each configuration, and one JSON line
// per decode says what was set and read back and gives the output's RMS and peak per window of samples and channel. Nothing of the decoder is linked or read.
//
//   wma-decode-probe wma-drc <out folder> <keys.json> <configs.json> <file>...
//
// keys.json maps a property name to {"guid", "pid"} (gen_wma_drc_keys.py reads them from the SDK's wmcodecdsp.h). configs.json is a list of
// {"name", "stage": "created"|"input"|"output", "props": {name: int}, "keepPcm": bool}. The decoder offers only 16-bit PCM (2 channels, the 5.1 files folded down).
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WmaDecodeProbe;

[StructLayout(LayoutKind.Sequential)]
public struct DrcPropertyKey
{
    public Guid Fmtid;
    public uint Pid;
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
public struct DrcPropVariant
{
    [FieldOffset(0)] public ushort Vt;
    [FieldOffset(8)] public long Data;
    [FieldOffset(16)] public long Data2;
}

[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IDrcPropertyStore
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out DrcPropertyKey key);
    [PreserveSig] int GetValue(ref DrcPropertyKey key, out DrcPropVariant value);
    [PreserveSig] int SetValue(ref DrcPropertyKey key, ref DrcPropVariant value);
    [PreserveSig] int Commit();
}

public static class DrcProbe
{
    private const int Window = 512;
    private static readonly string[] Names = ["WMADEC_DRCMODE", "WMADRC_AVGREF", "WMADRC_PEAKREF", "WMADRC_AVGTARGET", "WMADRC_PEAKTARGET"];

    public static int Run(string outDir, string keysPath, string configsPath, IEnumerable<string> files)
    {
        Directory.CreateDirectory(outDir);
        var keys = new Dictionary<string, DrcPropertyKey>();
        using (var doc = JsonDocument.Parse(File.ReadAllText(keysPath)))
        {
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                keys[p.Name] = new DrcPropertyKey { Fmtid = Guid.Parse(p.Value.GetProperty("guid").GetString()!), Pid = p.Value.GetProperty("pid").GetUInt32() };
            }
        }

        var configs = JsonDocument.Parse(File.ReadAllText(configsPath)).RootElement.EnumerateArray().ToList();
        DmoProbe.PcmForAnyFormat = true;
        DmoProbe.PreferFloat = false;
        using var lines = new StreamWriter(Path.Combine(outDir, "drc.jsonl"), append: true);
        int failures = 0;
        foreach (string file in files.Select(f => f.Trim()))
        {
            foreach (var config in configs)
            {
                string name = config.GetProperty("name").GetString()!;
                string stage = config.TryGetProperty("stage", out var st) ? st.GetString()! : "input";
                bool keep = config.TryGetProperty("keepPcm", out var kp) && kp.GetBoolean();
                var props = new List<(string, int)>();
                foreach (var p in config.GetProperty("props").EnumerateObject())
                {
                    props.Add((p.Name, p.Value.GetInt32()));
                }

                string pcmPath = Path.Combine(outDir, "pcm-" + Guid.NewGuid().ToString("N") + ".bin");
                var record = new Dictionary<string, object?> { ["type"] = "wma-drc", ["file"] = Path.GetFileName(file), ["config"] = name, ["stage"] = stage, ["props"] = props.ToDictionary(x => x.Item1, x => x.Item2) };
                DmoProbe.PcmPath = pcmPath;
                DmoProbe.Configure = (dmo, at, into) => Apply(dmo, at, into, stage, props, keys, record);
                try
                {
                    var task = Task.Run(() => DmoProbe.Run(file, record));
                    if (!task.Wait(TimeSpan.FromSeconds(90)))
                    {
                        record["error"] = "timeout";
                        lines.WriteLine(JsonSerializer.Serialize(record));
                        lines.Flush();
                        Console.WriteLine($"timeout {file} {name}");
                        failures++;
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    record["error"] = ex.GetType().Name + ": " + ex.Message;
                    failures++;
                }

                try
                {
                    if (File.Exists(pcmPath))
                    {
                        Summarize(pcmPath, record);
                        if (keep)
                        {
                            File.Move(pcmPath, Path.Combine(outDir, $"{Path.GetFileName(file)}__{name}.f32"), true);
                        }
                        else
                        {
                            File.Delete(pcmPath);
                        }
                    }
                }
                catch (Exception ex)
                {
                    record["summaryError"] = ex.Message;
                }

                record.Remove("objects");
                record.Remove("inputs");
                lines.WriteLine(JsonSerializer.Serialize(record));
                lines.Flush();
            }

            Console.WriteLine("done " + file);
        }

        return failures == 0 ? 0 : 1;
    }

    private static void Apply(object dmo, string at, Dictionary<string, object?> into, string stage, List<(string, int)> props, Dictionary<string, DrcPropertyKey> keys, Dictionary<string, object?> record)
    {
        try
        {
            var store = dmo as IDrcPropertyStore;
            if (store == null)
            {
                record["propertyStore"] = "not available";
                return;
            }

            if (at == stage)
            {
                var results = new Dictionary<string, string>();
                foreach (var (name, value) in props)
                {
                    var key = keys[name];
                    var v = new DrcPropVariant { Vt = 3, Data = value };
                    results[name] = Format.Hr(store.SetValue(ref key, ref v));
                }

                record["set@" + at] = results;
            }

            var read = new Dictionary<string, object?>();
            foreach (string name in Names)
            {
                if (!keys.TryGetValue(name, out var key))
                {
                    continue;
                }

                int hr = store.GetValue(ref key, out var v);
                read[name] = hr < 0 ? Format.Hr(hr) : v.Vt is 3 or 19 ? (int)v.Data : $"vt{v.Vt}:{v.Data}";
            }

            record["read@" + at] = read;
        }
        catch (Exception ex)
        {
            record["propertyError@" + at] = ex.GetType().Name + ": " + ex.Message;
        }
    }

    // RMS and largest absolute value per window of 512 samples per channel, over the output (floats, or 16-bit integers scaled to 1.0), rounded to 6 significant digits.
    private static void Summarize(string path, Dictionary<string, object?> record)
    {
        int channels = 2, bits = 32;
        if (record.TryGetValue("outputFormat", out var f) && f is Dictionary<string, object?> d)
        {
            channels = d.TryGetValue("channels", out var c) && c is int ci ? ci : 2;
            bits = d.TryGetValue("bitsPerSample", out var b) && b is int bi ? bi : 32;
        }

        byte[] bytes = File.ReadAllBytes(path);
        int width = bits / 8;
        long frames = bytes.Length / (width * channels);
        var rms = new List<double[]>();
        var peak = new List<double[]>();
        for (int ch = 0; ch < channels; ch++)
        {
            var r = new List<double>();
            var p = new List<double>();
            for (long start = 0; start < frames; start += Window)
            {
                long end = Math.Min(frames, start + Window);
                double sum = 0, max = 0;
                for (long i = start; i < end; i++)
                {
                    long at = (i * channels + ch) * width;
                    double x = bits == 32 ? BitConverter.ToSingle(bytes, (int)at) : BitConverter.ToInt16(bytes, (int)at) / 32768.0;
                    sum += x * x;
                    max = Math.Max(max, Math.Abs(x));
                }

                r.Add(Math.Round(Math.Sqrt(sum / (end - start)), 9));
                p.Add(Math.Round(max, 9));
            }

            rms.Add(r.ToArray());
            peak.Add(p.ToArray());
        }

        record["window"] = Window;
        record["frames"] = frames;
        record["rms"] = rms;
        record["peak"] = peak;
    }
}
