using System.Text.Json;
using System.Text.RegularExpressions;

namespace Encspect.Tests.Ci;

// The ruleset requires only the all-checks job, so a job missing from its needs list would go
// unchecked. The workflow is read as text: job keys are the two-space-indented keys under "jobs:".
public sealed class CiWorkflowTests
{
    private const string AggregateJob = "all-checks";
    private const string DecisionJob = "changes";

    // Run on every event; every other job except the aggregate runs only when the changes job says so.
    private static readonly string[] UnconditionalJobs = [DecisionJob, "docs"];

    // Jobs of the nightly run and a full manual run, which a change to the pipeline does not turn on: their skip is accepted all the same.
    private static readonly string[] NightlyJobs = ["random-damage", "unit-tests-mac"];

    [Fact]
    public void AggregateJobNeedsEveryOtherJob()
    {
        string[] lines = File.ReadAllLines(Path.Combine(FindRepositoryRoot(), ".github", "workflows", "ci.yml"));
        int jobsStart = Array.FindIndex(lines, l => l == "jobs:");
        Assert.True(jobsStart >= 0, "ci.yml has no jobs section");
        string[] jobLines = lines[(jobsStart + 1)..];

        string[] jobs = jobLines
            .Select(l => Regex.Match(l, @"^  ([A-Za-z0-9_-]+):\s*$"))
            .Where(m => m.Success)
            .Select(m => m.Groups[1].Value)
            .ToArray();
        Assert.Contains(AggregateJob, jobs);

        int start = Array.FindIndex(jobLines, l => l == "  " + AggregateJob + ":");
        List<string> needs = [];
        bool inNeeds = false;
        foreach (string line in jobLines[(start + 1)..])
        {
            if (Regex.IsMatch(line, @"^  \S"))
            {
                break;
            }

            if (Regex.IsMatch(line, @"^    needs:\s*(#.*)?$"))
            {
                inNeeds = true;
            }
            else if (inNeeds && Regex.Match(line, @"^      - ([A-Za-z0-9_-]+)\s*(#.*)?$") is { Success: true } item)
            {
                needs.Add(item.Groups[1].Value);
            }
            else if (inNeeds && !Regex.IsMatch(line, @"^\s*(#.*)?$"))
            {
                inNeeds = false;
            }
        }

        Assert.Equal(jobs.Where(j => j != AggregateJob).Order(StringComparer.Ordinal), needs.Order(StringComparer.Ordinal));
    }

    // GitHub gives this repository a few macOS runners and drops a job that waits too long for one: the unit tests of
    // the Macs are a job of their own that queues a few at a time, with the steps and check names of the others.
    [Fact]
    public void TheMacUnitTestsRunAFewAtATimeWithTheStepsOfTheOthers()
    {
        Dictionary<string, string[]> jobs = ReadJobs();
        string name = Assert.Single(jobs["unit-tests"], l => l.StartsWith("    name: ", StringComparison.Ordinal));
        Assert.Contains(name, jobs["unit-tests-mac"]);
        Assert.Contains("      max-parallel: 3", jobs["unit-tests-mac"]);
        Assert.Contains("    steps: &unit-test-steps", jobs["unit-tests"]);
        Assert.Contains("    steps: *unit-test-steps", jobs["unit-tests-mac"]);
    }

    // A job skipped by the change filter is accepted by the aggregate job only because the changes job
    // published "false" under the job's own ID: each conditional job must test that output, and the changes
    // job must publish it.
    [Fact]
    public void EveryConditionalJobIsGatedByItsOwnChangesOutput()
    {
        Dictionary<string, string[]> jobs = ReadJobs();
        string[] changesLines = jobs[DecisionJob];

        foreach ((string job, string[] lines) in jobs.Where(j => j.Key != AggregateJob && !UnconditionalJobs.Contains(j.Key)))
        {
            Assert.Contains("    needs: " + DecisionJob, lines);
            Assert.Contains($"    if: needs.{DecisionJob}.outputs.{job} == 'true'", lines);
            string always = NightlyJobs.Contains(job) ? "" : "steps.pipeline.outputs.changed == 'true' && 'true' || ";
            Assert.Contains($"      {job}: ${{{{ {always}steps.decide.outputs.{job} }}}}", changesLines);
        }

        foreach (string job in UnconditionalJobs.Where(j => j != DecisionJob))
        {
            Assert.DoesNotContain(jobs[job], l => Regex.IsMatch(l, @"^    if:"));
        }
    }

    // A change to the pipeline is detected in a plain step of the changes job and accepted by no skip, in a step
    // of all-checks that does not depend on the scripts a pull request may change.
    [Fact]
    public void AChangeToThePipelineRunsEverythingAndAcceptsNoSkip()
    {
        Dictionary<string, string[]> jobs = ReadJobs();
        Assert.Contains("      pipeline: ${{ steps.pipeline.outputs.changed }}", jobs[DecisionJob]);
        Assert.Contains(jobs[DecisionJob], l => l.Contains("^(\\.github/|scripts/ci/)", StringComparison.Ordinal));
        string[] aggregate = jobs[AggregateJob];
        Assert.Contains(aggregate, l => l.Contains("PIPELINE: ${{ needs.changes.outputs.pipeline }}", StringComparison.Ordinal));
        Assert.Contains(aggregate, l => l.Contains("any(.[]; .result == \"skipped\")", StringComparison.Ordinal));
        // A run that owes the Macs' unit tests may not skip them, whatever the changes job published.
        Assert.Contains(aggregate, l => l.Contains("MACS_DUE: ${{ (github.event_name == 'schedule' || github.event_name == 'workflow_dispatch') && !(", StringComparison.Ordinal));
        Assert.Contains(aggregate, l => l.Contains(".\"unit-tests-mac\".result == \"skipped\"", StringComparison.Ordinal));
        string leftOut = string.Join(", ", NightlyJobs.Select(j => $".\"{j}\""));
        Assert.Contains(aggregate, l => l.Contains($"jq -e 'del({leftOut}) | any(", StringComparison.Ordinal));
    }

    // Runs that are not pull requests must not share a group: GitHub cancels all but the newest pending run of a
    // group, which would drop the result of a commit on main.
    [Fact]
    public void RunsOfMainAreNeverCanceled()
    {
        string text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), ".github", "workflows", "ci.yml"));
        Assert.Contains("group: ci-${{ github.event_name == 'pull_request' && github.ref || github.run_id }}", text, StringComparison.Ordinal);
        Assert.Contains("cancel-in-progress: ${{ github.event_name == 'pull_request' }}", text, StringComparison.Ordinal);
    }

    // No job rides the moving ubuntu-latest label: every Linux job runs on ubuntu-26.04, the cross-check jobs included,
    // whose tools are that image's packages (the committed golden reports and encoder strings name the older versions that
    // wrote them) and whose versions the scripts assert (scripts/fixtures/tool_versions.py).
    [Fact]
    public void NoWorkflowUsesTheMovingUbuntuLabelAndEveryLinuxJobRunsOnTheCurrentImage()
    {
        string root = FindRepositoryRoot();
        foreach (string workflow in Directory.EnumerateFiles(Path.Combine(root, ".github", "workflows"), "*.yml"))
        {
            string name = Path.GetFileName(workflow);
            string text = File.ReadAllText(workflow);
            Assert.False(text.Contains("ubuntu-latest", StringComparison.Ordinal), $"{name} names ubuntu-latest");
            foreach (Match line in Regex.Matches(text, @"(?m)^\s*runs-on:(.*)$"))
            {
                if (!line.Groups[1].Value.Contains("ubuntu", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string label = Regex.Replace(line.Groups[1].Value, @"\s+#.*$", "").Trim().Trim('[', ']', ' ').Trim('"', '\'');
                Assert.True(label == "ubuntu-26.04", $"{name}: runs-on: {label}, not ubuntu-26.04");
            }
        }

        string changes = File.ReadAllText(Path.Combine(root, "scripts", "ci", "changes.py"));
        Assert.DoesNotContain("ubuntu-latest", changes, StringComparison.Ordinal);
        Assert.DoesNotContain("ubuntu-24.04", changes, StringComparison.Ordinal);
        Assert.Contains(@"{""os"": ""ubuntu-26.04"", ""rid"": ""linux-x64""}", changes, StringComparison.Ordinal);
        Assert.Contains(@"{""os"": ""ubuntu-26.04-arm"", ""rid"": ""linux-arm64""}", changes, StringComparison.Ordinal);

        foreach ((string id, string[] lines) in ReadJobs())
        {
            string[] runsOn = [.. lines.Where(l => l.StartsWith("    runs-on: ", StringComparison.Ordinal))];
            Assert.True(runsOn.Length == 1, $"{id} has {runsOn.Length} runs-on lines");
            string label = runsOn[0]["    runs-on: ".Length..].Trim();
            string expected = id is "build-test" or "unit-tests" or "unit-tests-mac" ? "${{ matrix.os }}" : "ubuntu-26.04";
            Assert.True(label == expected, $"{id} runs on {label}, not {expected}");
        }
    }

    // The runner image's packages.microsoft.com source answered 403 on some runs and failed `apt-get update`, so the
    // source is dropped first: by scripts/ci/apt_update.sh, or on the line before in the NativeAOT toolchain step, which
    // release.yml shares and whose repeated runs check out a tag that may predate the script.
    [Fact]
    public void EveryAptUpdateDropsTheMicrosoftSourceFirst()
    {
        string root = FindRepositoryRoot();
        int calls = 0;
        foreach (string workflow in Directory.EnumerateFiles(Path.Combine(root, ".github"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".yml", StringComparison.Ordinal) || f.EndsWith(".yaml", StringComparison.Ordinal)))
        {
            string name = Path.GetRelativePath(root, workflow);
            string[] lines = File.ReadAllLines(workflow);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimStart();
                if (line.StartsWith('#') || !Regex.IsMatch(line, @"\bapt(-get)?\b.*\bupdate\b"))
                {
                    continue;
                }

                bool dropped = i > 0 && lines[i - 1].Contains(@"packages\.microsoft\.com", StringComparison.Ordinal) && lines[i - 1].Contains("-delete", StringComparison.Ordinal);
                Assert.True(dropped, $"{name}:{i + 1} updates the package lists without scripts/ci/apt_update.sh");
            }

            // The large downloads follow an update: they go through the script that leaves a slow mirror.
            for (int i = 1; i < lines.Length; i++)
            {
                Assert.False(
                    Regex.IsMatch(lines[i - 1], @"^\s*bash scripts/ci/apt_update\.sh\s*$") && Regex.IsMatch(lines[i], @"\bapt-get install\b"),
                    $"{name}:{i + 1} installs packages without scripts/ci/apt_install.sh");
            }

            calls += lines.Count(l => Regex.IsMatch(l, @"^\s*bash scripts/ci/apt_update\.sh\s*$"));
        }

        Assert.True(calls > 20, $"Only {calls} steps call scripts/ci/apt_update.sh.");
        string script = File.ReadAllText(Path.Combine(root, "scripts", "ci", "apt_update.sh"));
        Assert.Contains("packages\\.microsoft\\.com", script, StringComparison.Ordinal);
    }

    // Ubuntu 26.04 does not package GPAC: the MP4 cross-check builds MP4Box from the pinned source release
    // (scripts/fixtures/gpac_tool.py), caches the build under a key that holds that script, and puts it on the PATH.
    [Fact]
    public void Mp4CrosscheckBuildsMp4BoxFromTheSourceInsteadOfInstallingGpac()
    {
        string[] job = ReadJobs()["mp4-crosscheck"];
        string text = string.Join('\n', job);
        Assert.DoesNotMatch(@"apt(-get |_)install[^\n]*\bgpac\b", text);
        Assert.Contains("python3 scripts/fixtures/gpac_tool.py", text, StringComparison.Ordinal);
        Assert.Contains("hashFiles('scripts/fixtures/gpac_tool.py')", text, StringComparison.Ordinal);
        Assert.Contains("GITHUB_PATH", text, StringComparison.Ordinal);
    }

    // A step that may fail without failing the job would be a check nobody reads.
    [Fact]
    public void NoJobOrStepMayFailWithoutFailingTheRun()
    {
        string text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), ".github", "workflows", "ci.yml"));
        Assert.DoesNotMatch(@"(?m)^\s*continue-on-error:", text);
    }

    // The composite actions the workflows use are scanned too: the one allowed pattern is setup-dotnet's first attempt, whose second attempt has no continue-on-error and runs
    // after the first one's failure, so a failure of both fails the job.
    [Fact]
    public void NoCompositeActionMayHideAFailingStep()
    {
        string actions = Path.Combine(FindRepositoryRoot(), ".github", "actions");
        foreach (string file in Directory.GetFiles(actions, "action.yml", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            int count = Regex.Matches(text, @"(?m)^\s*continue-on-error:").Count;
            if (count == 0)
            {
                continue;
            }

            Assert.True(
                Path.GetFileName(Path.GetDirectoryName(file)) == "setup-dotnet" && count == 1
                && text.Contains("if: steps.first.outcome == 'failure'", StringComparison.Ordinal) && text.Contains("id: first", StringComparison.Ordinal),
                $"{file} lets a step fail without failing the run");
        }
    }

    // Every fixture the corrupt-file tests damage is in exactly one of their classes, so none is dropped or run twice
    // when a class is added or a prefix changes.
    [Fact]
    public void EveryCorruptFileFixtureIsInExactlyOneClass()
    {
        var rows = new List<string>();
        foreach (Type type in typeof(CiWorkflowTests).Assembly.GetTypes().Where(t => t.IsPublic && t.Name.StartsWith("Corrupt", StringComparison.Ordinal) && t.Name.EndsWith("FileTests", StringComparison.Ordinal)))
        {
            var names = (TheoryData<string>)type.GetProperty("Names")!.GetValue(null)!;
            foreach (string row in names)
            {
                rows.Add(row);
            }
        }

        string[] all = [.. CorruptFiles.All()];
        Assert.NotEmpty(all);
        Assert.Equal(all.Order(StringComparer.Ordinal), rows.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AggregateJobJudgesTheResultsWithTheScript()
    {
        string[] lines = ReadJobs()[AggregateJob];
        Assert.Contains(lines, l => l.Contains("scripts/ci/check_results.py", StringComparison.Ordinal));
        Assert.Contains("    if: always()", lines);
        Assert.Contains("      - " + DecisionJob, lines);
    }

    [Fact]
    public void TheNightlyRunIsScheduledAtAnOddMinuteAndCanBeStartedByHand()
    {
        string text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), ".github", "workflows", "ci.yml"));
        Match cron = Regex.Match(text, @"^    - cron: ""(\d+) (\d+) \* \* \*""", RegexOptions.Multiline);
        Assert.True(cron.Success, "ci.yml has no daily schedule");
        Assert.DoesNotContain(int.Parse(cron.Groups[1].Value), new[] { 0, 15, 30, 45 });
        Assert.Contains("  workflow_dispatch:", text.Split('\n').Select(l => l.TrimEnd('\r')));
    }

    // The ruleset requires the check "all checks passed", and a manual run on a pull request's branch reports to the same commit: a run
    // limited to one platform or shard ends in a check of another name, and its title tells it from a full run.
    [Fact]
    public void ARunLimitedToAPlatformOrShardDoesNotPublishTheRequiredCheck()
    {
        const string Limited = "(inputs.platform && inputs.platform != 'all' || inputs.shard)";
        string text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), ".github", "workflows", "ci.yml"));
        Assert.Contains("    name: ${{ " + Limited + " && 'limited run passed' || 'all checks passed' }}", text, StringComparison.Ordinal);
        Assert.Contains("run-name: ${{ " + Limited + " && format('CI, limited to {0} {1}', inputs.platform, inputs.shard) || '' }}", text, StringComparison.Ordinal);
    }

    // The test classes of the shards named in scripts/ci/shards.json exist, none is listed twice and the
    // last shard takes the rest. That the filters partition the tests is proved by scripts/ci/check_shards.py
    // in the shard-guard job, which lists them.
    [Fact]
    public void ShardsNameExistingTestClassesAndTheLastTakesTheRest()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindRepositoryRoot(), "scripts", "ci", "shards.json")));
        JsonElement[] shards = [.. document.RootElement.GetProperty("shards").EnumerateArray()];
        Assert.True(shards.Length >= 2, "one shard is no split");
        Assert.Equal(JsonValueKind.Null, shards[^1].GetProperty("classes").ValueKind);

        string[] names = [.. shards.Select(s => s.GetProperty("name").GetString()!)];
        Assert.Equal(names.Length, names.Distinct().Count());

        HashSet<string> testClasses = [.. typeof(CiWorkflowTests).Assembly.GetTypes().Where(t => t.IsPublic).Select(t => t.Name)];
        List<string> listed = [];
        foreach (JsonElement shard in shards[..^1])
        {
            string[] classes = [.. shard.GetProperty("classes").EnumerateArray().Select(c => c.GetString()!)];
            Assert.NotEmpty(classes);
            Assert.All(classes, c => Assert.True(testClasses.Contains(c), $"{c} is not a test class"));
            listed.AddRange(classes);

            // A class that is listed again is split by test name: every shard that lists it says which tests it takes.
            if (shard.TryGetProperty("cases", out JsonElement cases))
            {
                Assert.All(cases.EnumerateObject(), c => Assert.Contains(c.Name, classes));
            }
        }

        string[] split = [.. shards[..^1].Where(s => s.TryGetProperty("cases", out _))
            .SelectMany(s => s.GetProperty("cases").EnumerateObject().Select(c => c.Name))];
        Assert.All(listed.Distinct(), c => Assert.True(listed.Count(l => l == c) == 1 || split.Count(x => x == c) == listed.Count(l => l == c), $"{c} is listed twice without being split by every shard that lists it"));
        Assert.Contains("scripts/ci/check_shards.py", File.ReadAllText(Path.Combine(FindRepositoryRoot(), ".github", "workflows", "ci.yml")), StringComparison.Ordinal);
    }

    // A script's own tests that no workflow runs never fail anything.
    [Fact]
    public void EveryPythonTestScriptIsRunByAWorkflow()
    {
        string root = FindRepositoryRoot();
        string workflows = string.Concat(Directory.EnumerateFiles(Path.Combine(root, ".github", "workflows"), "*.yml").Order(StringComparer.Ordinal).Select(File.ReadAllText));
        string[] scripts = [.. Directory.EnumerateFiles(Path.Combine(root, "scripts"), "test_*.py", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))];
        Assert.NotEmpty(scripts);
        Assert.All(scripts, f => Assert.True(workflows.Contains(f, StringComparison.Ordinal), $"{f} is run by no workflow"));
    }

    // VSTest exits 0 when a filter matches no test, so a class a workflow step filters on must exist.
    [Fact]
    public void EveryTestClassAWorkflowFiltersOnExists()
    {
        string root = FindRepositoryRoot();
        string[] testClasses = [.. typeof(CiWorkflowTests).Assembly.GetTypes().Select(t => t.FullName ?? t.Name)];
        int found = 0;
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, ".github", "workflows"), "*.yml"))
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"FullyQualifiedName~([A-Za-z0-9_.]+)"))
            {
                found++;
                string name = m.Groups[1].Value;
                Assert.True(testClasses.Any(c => c.Contains(name, StringComparison.Ordinal)), $"{Path.GetFileName(file)} filters on {name}, which no test class matches");
            }
        }

        Assert.True(found > 0, "no workflow filters on a test class; the check has nothing to read");
    }

    // The GUI's NativeAOT publish is the guard that nothing trim- or AOT-unsafe enters the GUI, and the build that is released: every
    // warning is an error and none is suppressed, so a step that loses -p:PublishAot=true, is limited to a platform, or sets a flag that
    // hides a warning would pass while guarding nothing.
    [Fact]
    public void TheGuiIsPublishedWithNativeAotOnEveryPlatformWithEveryWarningAnErrorAndSelfChecked()
    {
        string[] job = ReadJobs()["build-test"];
        string[] publish = ReadStep(job, "Publish the NativeAOT GUI");
        string[] check = ReadStep(job, "Run the published GUI's self-check");

        Assert.DoesNotContain(publish, l => l.TrimStart().StartsWith("if:", StringComparison.Ordinal));
        Assert.Contains(publish, l => l.Contains("dotnet publish src/Encspect.Gui") && l.Contains("-p:PublishAot=true"));
        Assert.DoesNotContain(job, l => l.Contains("PublishSingleFile", StringComparison.Ordinal) || l.Contains("--self-contained", StringComparison.Ordinal));
        string text = string.Join('\n', publish.Where(l => !l.TrimStart().StartsWith('#')));
        foreach (string banned in new[] { "TreatWarningsAsErrors", "IlcTreatWarningsAsErrors", "NoWarn", "WarningsNotAsErrors", "--nowarn", "--substitution" })
        {
            Assert.DoesNotContain(banned, text);
        }

        Assert.DoesNotContain(check, l => l.TrimStart().StartsWith("if:", StringComparison.Ordinal));
        foreach (string expected in new[] { "Skia and HarfBuzz loaded", "LAME 3.100" })
        {
            Assert.Contains(check, l => l.Contains("grep -q '" + expected + "'"));
        }

        // A library that does not load prints "not loaded: ..." under the same heading, which must not pass.
        Assert.Contains(check, l => l.Contains("grep -Eq 'Platform backend: ([^ ]+ loaded\\.|no native library"));

        Assert.Contains(check, l => l.Contains("publish/gui-${{ matrix.rid }}/encspect-gui") && l.Contains("--self-check"));
        Assert.True(Array.FindIndex(job, l => l.Contains("- name: Publish the NativeAOT GUI")) <
            Array.FindIndex(job, l => l.Contains("- name: Run the published GUI's self-check")));

        // The program is linked against the sysroot of the CLI: the glibc floor holds for it too.
        string[] glibc = ReadStep(job, "Check the glibc the GUI needs");
        Assert.Contains(glibc, l => l.Trim() == "if: runner.os == 'Linux'");
        Assert.Contains(glibc, l => l.Contains("check_glibc_floor.sh publish/gui-${{ matrix.rid }}/encspect-gui"));
        string[] libraries = ReadStep(job, "Check the glibc the GUI's libraries need");
        Assert.Contains(libraries, l => l.Trim() == "if: runner.os == 'Linux'");
        Assert.Contains(libraries, l => l.Contains("check_glibc_floor.sh publish/gui-${{ matrix.rid }}/libSkiaSharp.so"));
        Assert.Contains(libraries, l => l.Contains("check_glibc_floor.sh publish/gui-${{ matrix.rid }}/libHarfBuzzSharp.so"));
    }

    // The publish above shows each warning on its own (TrimmerSingleWarn=false) and fails on it; a suppression in the project would
    // hide a warning from it.
    [Fact]
    public void TheGuiProjectSuppressesNoTrimOrAotWarning()
    {
        string project = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "Encspect.Gui", "Encspect.Gui.csproj"));
        Assert.Contains("<TrimmerSingleWarn>false</TrimmerSingleWarn>", project);
        foreach (string banned in new[] { "NoWarn", "WarningsNotAsErrors", "IlcArg", "--nowarn", "--substitution", "ILLink.Substitutions", "SuppressTrimAnalysisWarnings", "TrimmerRootDescriptor" })
        {
            Assert.DoesNotContain(banned, project);
        }
    }

    private static string[] ReadStep(string[] jobLines, string name)
    {
        int start = Array.FindIndex(jobLines, l => l.Trim() == "- name: " + name);
        Assert.True(start >= 0, "build-test has no step " + name);
        int end = Array.FindIndex(jobLines, start + 1, l => Regex.IsMatch(l, @"^      - "));
        return jobLines[start..(end < 0 ? jobLines.Length : end)];
    }

    private static Dictionary<string, string[]> ReadJobs()
    {
        string[] lines = File.ReadAllLines(Path.Combine(FindRepositoryRoot(), ".github", "workflows", "ci.yml"));
        int jobsStart = Array.FindIndex(lines, l => l == "jobs:");
        Assert.True(jobsStart >= 0, "ci.yml has no jobs section");
        Dictionary<string, string[]> jobs = [];
        string? current = null;
        List<string> body = [];
        foreach (string line in lines[(jobsStart + 1)..])
        {
            if (Regex.Match(line, @"^  ([A-Za-z0-9_-]+):\s*$") is { Success: true } key)
            {
                if (current is not null)
                {
                    jobs[current] = [.. body];
                }

                current = key.Groups[1].Value;
                body = [];
            }
            else if (current is not null)
            {
                body.Add(line);
            }
        }

        if (current is not null)
        {
            jobs[current] = [.. body];
        }

        return jobs;
    }

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Encspect.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository root above " + AppContext.BaseDirectory);
    }
}
