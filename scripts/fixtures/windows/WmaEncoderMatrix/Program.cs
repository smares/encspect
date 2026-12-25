// Encodes the matrix of WMA encoder property settings (docs/development.md, "WMA encoder properties"); runs only on Windows.
//
//   wma-encoder-matrix --codec std|pro|lossless --plan full|smoke|fixtures|music --signals <folder of WAVs> --out <folder> [--filter text] [--limit n]
//   wma-encoder-matrix --list-signals <plan> --codec c   one line per WAV the plan needs: kind channels rate bits seconds
//   wma-encoder-matrix --list-jobs [--plan p]     every file name of the plan
//   wma-encoder-matrix --list-properties          the property table as Markdown
//   --video cbr|quality   writes a Windows Media Video 9 stream beside the audio (VideoTrack.cs)
//
// Writes <out>/wma/<file>.wma, <out>/records/<file>.json (one record per file), <out>/summary.jsonl and <out>/environment.json.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using WmaDecodeProbe;

namespace WmaEncoderMatrix;

public static class Program
{
    public static int Main(string[] args)
    {
        string Arg(string name, string fallback = "") => Array.IndexOf(args, name) is int i and >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;

        if (Arg("--plan", Arg("--list-signals", "full")) == "fixtures")
        {
            Plan.Seconds = 2;
        }

        if (uint.TryParse(Arg("--avg-bitrate"), out uint avgBitrate))
        {
            Plan.AvgBitrate = avgBitrate;
        }

        Plan.Video = Arg("--video", "none");
        if (args.Contains("--list-signals"))
        {
            foreach (var (kind, f) in Plan.SignalFiles(Arg("--list-signals", "full"), Arg("--codec", "std") switch { "std" => "S", "pro" => "P", _ => "L" }))
            {
                Console.WriteLine($"{kind} {f.Channels} {f.Rate} {f.Bits} {Plan.Seconds}");
            }

            return 0;
        }

        if (args.Contains("--list-jobs"))
        {
            foreach (char c in "SPL")
            {
                foreach (var j in Plan.Build(c, Arg("--plan", "full")))
                {
                    Console.WriteLine(j.File);
                }
            }

            return 0;
        }

        if (args.Contains("--list-properties"))
        {
            foreach (var p in Props.All)
            {
                Console.WriteLine($"| {p.Key} | {p.Type} | {p.Codecs} | {p.Access} | {p.Note} |");
            }

            return 0;
        }

        string outDir = Arg("--out", "out");
        string signals = Arg("--signals", "signals");
        Plan.SignalFolder = signals;
        string plan = Arg("--plan", "full");
        string filter = Arg("--filter");
        int limit = int.TryParse(Arg("--limit"), out int l) ? l : int.MaxValue;
        char codec = Arg("--codec", "lossless") switch { "std" => 'S', "pro" => 'P', _ => 'L' };
        Directory.CreateDirectory(Path.Combine(outDir, "records"));
        Directory.CreateDirectory(Path.Combine(outDir, "wma"));

        int hr = Native.MFStartup(Native.MfVersion, 0);
        var env = new JsonObject();
        foreach (var (k, v) in Environment_(hr))
        {
            env[k] = Runner.Node(v);
        }

        File.WriteAllText(Path.Combine(outDir, $"environment-{Arg("--codec", "lossless")}.json"), env.ToJsonString(new JsonSerializerOptions { WriteIndented = true, TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() }));
        if (hr < 0)
        {
            Console.WriteLine("MFStartup " + Runner.Hr(hr));
            return 1;
        }

        var options = new JsonSerializerOptions { WriteIndented = true, TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };
        int done = 0, ok = 0;
        var summary = new StreamWriter(Path.Combine(outDir, $"summary-{Arg("--codec", "lossless")}.jsonl"), append: true);
        foreach (var job in Plan.Build(codec, plan).Where(j => filter.Length == 0 || j.File.Contains(filter)).Take(limit))
        {
            var watch = Stopwatch.StartNew();
            var task = Task.Run(() => Runner.Run(job, signals, outDir));
            JsonObject rec;
            if (task.Wait(TimeSpan.FromSeconds(180)))
            {
                rec = task.Result;
            }
            else
            {
                rec = new JsonObject { ["file"] = job.File, ["status"] = "timeout", ["job"] = job.Id, ["codec"] = job.CodecName, ["format"] = job.Format.Name, ["signal"] = job.Signal };
            }

            rec["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 2);
            File.WriteAllText(Path.Combine(outDir, "records", job.File + ".json"), rec.ToJsonString(options));
            string line = $"{job.File}: {rec["status"]}, {rec["bytes"]} bytes";
            Console.WriteLine(line);
            summary.WriteLine(rec.ToJsonString());
            summary.Flush();
            done++;
            ok += rec["status"]?.ToString() == "ok" ? 1 : 0;
        }

        Console.WriteLine($"{done} jobs, {ok} encoded");
        Native.MFShutdown();
        return 0;
    }

    private static Dictionary<string, object?> Environment_(int startup)
    {
        var d = new Dictionary<string, object?>
        {
            ["os"] = RuntimeInformation.OSDescription,
            ["mfStartup"] = Runner.Hr(startup),
            ["dotnet"] = RuntimeInformation.FrameworkDescription,
        };
        string system = System.Environment.SystemDirectory;
        foreach (string dll in new[] { "wmadmoe.dll", "wmvcore.dll", "wmadmod.dll", "mfreadwrite.dll", "mfasfsrcsnk.dll", "mfplat.dll" })
        {
            string path = Path.Combine(system, dll);
            d[dll] = File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).FileVersion : "not found";
        }

        return d;
    }
}
