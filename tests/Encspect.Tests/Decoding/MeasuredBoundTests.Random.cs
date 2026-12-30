using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Encspect.Tests.Decoding;

// The nightly run of the same comparison at random places (docs/design/measured-bound.md): MEASURED_BOUND_SECONDS of damages on every core, every case an equal share of them, in the order
// MEASURED_BOUND_SEED gives; the report goes to MEASURED_BOUND_REPORT. A sample off the rule is reported and fails nothing; an exception, a hang and a case without a damage fail.
public partial class MeasuredBoundTests
{
    private static readonly TimeSpan Hang = TimeSpan.FromMinutes(5);

    // What the report lists, so that it fits the job summary: findings of each case, and errors.
    private const int ListedFindings = 100;
    private const int ListedErrors = 20;

    private sealed record Finding(Case One, string Line, double Off, long Uncompared, long Unchecked);

    private sealed record Count(int Damages, int Revealed);

    private sealed class RandomRun
    {
        public ConcurrentDictionary<string, Count> Counts { get; } = new();

        public ConcurrentQueue<Finding> Findings { get; } = new();

        public ConcurrentQueue<string> Errors { get; } = new();
    }

    // The damages of a case, each once, in an order that depends on the seed and the fixtures alone. A file that bench gives nothing for is passed over.
    private static IEnumerable<(string Path, Damage Damage)> Draws(Case one, int seed, Func<string, DamageBench?> bench)
    {
        var random = new Random(one.Name.Aggregate(seed, (hash, c) => unchecked((hash * 31) + c)));
        string[] files = FilesOf(one, isSweep: true);
        var drawn = new HashSet<(string, Damage)>();
        for (int misses = 0; misses < 1000; misses++)
        {
            string path = files[random.Next(files.Length)];
            DamageKind kind = one.Kinds[random.Next(one.Kinds.Length)];
            if (bench(path) is not { } file)
            {
                continue;
            }

            (int from, int units) = Places(file, one.Codec, kind);
            if (units <= from)
            {
                continue;
            }

            int unit = random.Next(from, units);
            // The seed picks the bits that are flipped, or the place in the unit where the file ends or the zeros begin; the other kinds ignore it.
            int flips = kind is DamageKind.FlippedUnit or DamageKind.FailedPacket or DamageKind.CutEnd or DamageKind.ZeroedTail ? random.Next(100_000) : 0;
            // Half of the time a second unit a few after the first one is damaged too, but not with flipped bits: those of one unit can be shown and those of the other by nothing,
            // which the rule does not cover.
            int second = kind is not (DamageKind.FlippedUnit or DamageKind.CutEnd) && random.Next(2) == 0 ? unit + 1 + random.Next(6) : 0;
            var damage = new Damage(kind, unit, flips, second < units ? second : 0);
            if (drawn.Add((path, damage)))
            {
                misses = 0;
                yield return (path, damage);
            }
        }
    }

    // The line that repeats a damage, as a row of WhatIsMeasuredAfterThisSeededDamageIsTheUndamagedDecode.
    private static string Row(Case one, string path, Damage damage) => string.Create(CultureInfo.InvariantCulture,
        $"[InlineData(\"{Path.GetRelativePath(Fixtures.FixtureDirectory, path).Replace('\\', '/')}\", \"{one.Codec}\", DamageKind.{damage.Kind}, {damage.Unit}, {damage.Seed}{(damage.Second > 0 ? $", {damage.Second}" : "")})]");

    // Each case takes damages until its share of the time is up, at least one and at most limit.
    private static RandomRun RunAtRandom(IReadOnlyList<Case> cases, int seed, TimeSpan share, int limit, int threads, double bound)
    {
        var run = new RandomRun();
        var waiting = new ConcurrentQueue<Case>(cases);
        var busy = new ConcurrentDictionary<int, (string Row, Stopwatch Since)>();

        void Take(Case one, int thread)
        {
            var watch = Stopwatch.StartNew();
            var benches = new Dictionary<string, DamageBench?>();
            int damages = 0;
            int revealed = 0;

            DamageBench? Open(string path)
            {
                if (!benches.TryGetValue(path, out DamageBench? bench))
                {
                    busy[thread] = ($"{one.Name}: the undamaged decode of {path}", Stopwatch.StartNew());
                    try
                    {
                        bench = Bench(path, one.Codec);
                        bench = IsTooShort(bench) ? null : bench;
                    }
                    catch (Exception e)
                    {
                        run.Errors.Enqueue($"{one.Name}: the undamaged decode of {path}: {e}");
                        bench = null;
                    }

                    benches[path] = bench;
                }

                return bench;
            }

            foreach ((string path, Damage damage) in Draws(one, seed, Open))
            {
                string row = Row(one, path, damage);
                busy[thread] = ($"{one.Name}: {row}", Stopwatch.StartNew());
                damages++;
                try
                {
                    DamageOutcome o = benches[path]!.Apply(damage);
                    revealed += o.IsRevealed ? 1 : 0;
                    if (o.IsRevealed && (o.LargestInStep > Math.Min(bound, DamageRule.MaximumFor(one.Codec)) || o.Uncompared > MaximumUncompared || o.Unchecked > 0))
                    {
                        run.Findings.Enqueue(new Finding(one, row, o.LargestInStep, o.Uncompared, o.Unchecked));
                    }
                }
                catch (Exception e)
                {
                    run.Errors.Enqueue($"{one.Name}: {row}: {e}");
                }

                run.Counts[one.Name] = new Count(damages, revealed);
                if (damages >= limit || watch.Elapsed >= share)
                {
                    break;
                }
            }

            run.Counts[one.Name] = new Count(damages, revealed);
        }

        Thread[] workers = [.. Enumerable.Range(0, threads).Select(thread => new Thread(() =>
        {
            while (waiting.TryDequeue(out Case? one))
            {
                try
                {
                    Take(one, thread);
                }
                catch (Exception e)
                {
                    run.Errors.Enqueue($"{one.Name}: {e}");
                }

                busy.TryRemove(thread, out _);
            }
        }) { IsBackground = true })];
        Array.ForEach(workers, w => w.Start());
        while (!workers.All(w => w.Join(TimeSpan.FromSeconds(1))))
        {
            string[] hung = [.. busy.Values.Where(b => b.Since.Elapsed > Hang).Select(b => b.Row)];
            if (hung.Length > 0)
            {
                Array.ForEach(hung, row => run.Errors.Enqueue($"{row}: no result after {Hang.TotalMinutes} minutes"));
                break;
            }
        }

        return run;
    }

    private static IOrderedEnumerable<Finding> LargestFirst(IEnumerable<Finding> findings) =>
        findings.OrderByDescending(f => f.Off).ThenByDescending(f => f.Uncompared).ThenBy(f => f.Line, StringComparer.Ordinal);

    // Markdown, for the job summary: the damages of each case, then the findings, largest first, those of the cases that are open (Known) after the others.
    private static string ReportOf(RandomRun run, IReadOnlyList<Case> cases, int seed)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"## Random damages, seed {seed}");
        text.AppendLine().AppendLine("| Case | Damages | Shown by the stream |").AppendLine("| --- | ---: | ---: |");
        foreach (Case one in cases)
        {
            Count count = run.Counts.GetValueOrDefault(one.Name) ?? new Count(0, 0);
            text.AppendLine(CultureInfo.InvariantCulture, $"| {one.Name} | {count.Damages} | {count.Revealed} |");
        }

        foreach ((string heading, bool isOpen) in new[] { ("Off the rule", false), ("Off the rule, in cases that are open", true) })
        {
            Finding[] found = [.. run.Findings.Where(f => f.One.Known > 0 == isOpen)];
            Finding[] listed = [.. LargestFirst(found.GroupBy(f => f.One).SelectMany(g => LargestFirst(g).Take(ListedFindings)))];
            string cut = listed.Length < found.Length ? $", of which the {ListedFindings} largest of each case are listed" : "";
            text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"### {heading}: {found.Length}{cut}").AppendLine();
            if (found.Length == 0)
            {
                continue;
            }

            text.AppendLine("```");
            foreach (Finding f in listed)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"{f.Line} // {f.One.Name}: {f.Off:F1} LSB off, {f.Uncompared} uncompared, {f.Unchecked} unchecked");
            }

            text.AppendLine("```");
        }

        if (!run.Errors.IsEmpty)
        {
            text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"### Errors: {run.Errors.Count}").AppendLine().AppendLine("```");
            foreach (string error in run.Errors.Take(ListedErrors))
            {
                text.AppendLine(error);
            }

            text.AppendLine("```");
        }

        return text.ToString();
    }

    [Fact]
    public void RandomDamagesAreComparedWithTheUndamagedDecode()
    {
        if (Environment.GetEnvironmentVariable("MEASURED_BOUND_SECONDS") is not { } time)
        {
            return;
        }

        int seconds = int.Parse(time, CultureInfo.InvariantCulture);
        int seed = int.Parse(Environment.GetEnvironmentVariable("MEASURED_BOUND_SEED")!, CultureInfo.InvariantCulture);
        string? only = Environment.GetEnvironmentVariable("MEASURED_BOUND_CASE");
        Case[] cases = [.. Cases.Where(c => only is null || c.Name == only)];
        Assert.True(cases.Length > 0, $"MEASURED_BOUND_CASE: no case is named {only}");
        int threads = Math.Min(Environment.ProcessorCount, cases.Length);
        TimeSpan share = TimeSpan.FromSeconds((double)seconds / ((cases.Length + threads - 1) / threads));

        RandomRun run = RunAtRandom(cases, seed, share, int.MaxValue, threads, DamageRule.MaximumLsb);

        string report = ReportOf(run, cases, seed);
        output.WriteLine(report);
        if (Environment.GetEnvironmentVariable("MEASURED_BOUND_REPORT") is { } path)
        {
            File.WriteAllText(path, report);
        }

        Assert.True(run.Errors.IsEmpty, string.Join("\n", run.Errors));
        Assert.All(cases, c => Assert.True(run.Counts.GetValueOrDefault(c.Name) is { Damages: > 0 }, $"{c.Name}: no damage"));
    }

    [Fact]
    public void TheSameSeedDrawsTheSameDamages()
    {
        Case one = Cases.Single(c => c.Name == "Layer II");
        var benches = new Dictionary<string, DamageBench?>();
        DamageBench? Open(string path) => benches.TryGetValue(path, out DamageBench? b) ? b : benches[path] = Bench(path, one.Codec) is var bench && !IsTooShort(bench) ? bench : null;
        (string, Damage)[] First(int seed) => [.. Draws(one, seed, Open).Take(40)];

        Assert.Equal(First(7), First(7));
        Assert.NotEqual(First(7), First(8));
        Assert.Contains(First(7), d => d.Item2.Second > 0);
        Assert.Equal(First(7).Length, First(7).Distinct().Count());
        Assert.All(First(7), d => Assert.True(d.Item2.Seed == 0 || d.Item2.Kind is DamageKind.FlippedUnit, $"{d.Item2.Kind} with a seed"));
    }

    // With a bound that every sample breaks, each damage the stream shows is reported with the row that repeats it.
    [Fact]
    public void ARuleBrokenOnPurposeIsReported()
    {
        Case[] cases = [Cases.Single(c => c.Name == "Layer II")];

        RandomRun run = RunAtRandom(cases, 1, TimeSpan.MaxValue, 6, 1, -1);

        Assert.Empty(run.Errors);
        Count count = run.Counts["Layer II"];
        Assert.Equal(6, count.Damages);
        Assert.InRange(count.Revealed, 1, 6);
        Assert.Equal(count.Revealed, run.Findings.Count);
        Assert.All(run.Findings, f => Assert.Contains(f.Line + " // Layer II: ", ReportOf(run, cases, 1), StringComparison.Ordinal));
        Assert.All(run.Findings, f => Assert.StartsWith("[InlineData(\"mpeg-audio/", f.Line, StringComparison.Ordinal));
    }
}
