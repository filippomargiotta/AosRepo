using System.Globalization;
using System.Text;
using System.Text.Json;
using Aos.WebApi.Models;
using Aos.WebApi.Services;

namespace Aos.ReplayCli;

public sealed record DiagnosticsLoadLevel(
    int Concurrency, int Runs, double WallClockMs, double RunsPerSecond, int StableCases, int Cases, int Succeeded, int Replayed,
    LatencySummary Planner, LatencySummary Tool, LatencySummary Sandbox, int? StageDriftAlarm, bool RepeatPassed);
public sealed record DiagnosticsLoadScaling(double ToolP95Ratio, double PlannerP95Ratio, double SandboxP50Ratio, double ThroughputRatio);
public sealed record DiagnosticsLoadReport(
    string SchemaVersion, string Executor, int Cases, int Iterations, IReadOnlyList<DiagnosticsLoadLevel> Levels,
    IReadOnlyList<string> UnstableAcrossLevels, DiagnosticsLoadScaling Scaling, IReadOnlyList<DiagnosticsGateCheck> GateChecks, bool Passed);

// Runs the repeat gate at each concurrency level on one host and reports how planner overhead, tool duration, sandbox overhead
// and throughput change with load. Correctness gates (every level stable/succeeded/replayed, identical outcomes across levels);
// latency and throughput are reported only, because they are host-dependent wall-clock measurements.
public static class DiagnosticsLoadRunner
{
    private static readonly string[] Known = ["--snapshot-dir", "--cases-root", "--output-dir", "--hmac-key", "--executor", "--worker-assembly",
        "--container-image", "--snapshot-dir-v2", "--snapshot-dir-aos", "--levels", "--runs", "--baseline-runs", "--latency-slack", "--latency-threshold"];

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        try
        {
            var options = Parse(args);
            var levels = ParseLevels(options.GetValueOrDefault("--levels", "1,2,4,8"));
            var runs = DiagnosticsRepeatRunner.IntOption(options, "--runs", 3, 1, 1000);
            var baselineRuns = DiagnosticsRepeatRunner.IntOption(options, "--baseline-runs", 1, 1, 1000);
            var slack = DiagnosticsRepeatRunner.DoubleOption(options, "--latency-slack", 0.5);
            var threshold = DiagnosticsRepeatRunner.DoubleOption(options, "--latency-threshold", 2.0);
            var executor = options.GetValueOrDefault("--executor", "container-v1");
            if (executor is not ("container-v1" or "process-v1")) throw new ArgumentException("Executor must be container-v1 or process-v1.");
            var (_, snapshotDirs) = DiagnosticsEvaluationRunner.LoadSnapshotDirs(options);
            var cases = DiagnosticsEvaluationRunner.LoadCases(options["--cases-root"], snapshotDirs);
            var outputRoot = Path.GetFullPath(options["--output-dir"]);
            Directory.CreateDirectory(outputRoot);
            var reports = new List<DiagnosticsRepeatReport>();
            foreach (var level in levels)
            {
                var dir = Path.Combine(outputRoot, $"c{level}");
                var report = await DiagnosticsRepeatRunner.ExecuteAsync(options, snapshotDirs, cases, runs, level, baselineRuns, slack, threshold,
                    executor, dir, stdout, stderr, cancellationToken);
                await File.WriteAllTextAsync(Path.Combine(dir, "repeat-report.json"), Json(report), cancellationToken);
                await stdout.WriteLineAsync($"Concurrency {level}: repeat gate {(report.Passed ? "PASS" : "FAIL")}, {report.TotalRuns} runs in {report.WallClockMs:0} ms");
                reports.Add(report);
            }
            var load = Build(executor, cases.Length, runs, reports);
            await File.WriteAllTextAsync(Path.Combine(outputRoot, "load-report.json"), Json(load), cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(outputRoot, "load-report.md"), Markdown(load), cancellationToken);
            foreach (var check in load.GateChecks) await stdout.WriteLineAsync($"  {(check.Passed ? "PASS" : "FAIL")} {check.Name}: {check.Detail}");
            await stdout.WriteLineAsync($"  INFO scaling c{levels[0]}->c{levels[^1]}: tool p95 x{load.Scaling.ToolP95Ratio}, planner p95 x{load.Scaling.PlannerP95Ratio}, " +
                $"sandbox p50 x{load.Scaling.SandboxP50Ratio}, throughput x{load.Scaling.ThroughputRatio} (not gating)");
            await stdout.WriteLineAsync($"Load gate: {(load.Passed ? "PASS" : "FAIL")}; levels {string.Join("/", levels)}, {runs} iteration(s) each.");
            return load.Passed ? 0 : 1;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or IOException or RepositoryPolicyException or InvalidOperationException or JsonException)
        {
            await stderr.WriteLineAsync(ex.Message);
            return 2;
        }
    }

    public static DiagnosticsLoadReport Build(string executor, int cases, int runs, IReadOnlyList<DiagnosticsRepeatReport> reports)
    {
        if (reports.Count == 0) throw new ArgumentException("At least one concurrency level is required.");
        var levels = reports.Select(r =>
        {
            var wall = r.WallClockMs ?? 0;
            return new DiagnosticsLoadLevel(r.Concurrency, r.TotalRuns, wall, wall <= 0 ? 0 : Math.Round(r.TotalRuns / (wall / 1000), 3),
                r.Cases.Count(c => c.Stable), r.Cases.Count, r.Cases.Sum(c => c.Successes), r.Cases.Sum(c => c.Runs - c.ReplayFailures),
                r.Latency.Planner, r.Latency.Tool, r.Latency.Sandbox, r.Drift.First(d => d.Gating).AlarmIteration, r.Passed);
        }).ToArray();
        // A case is stable across levels when every level produced the same single outcome signature for it.
        var unstable = reports[0].Cases.Select(c => c.CaseId).Where(id =>
            reports.Select(r => r.Cases.SingleOrDefault(c => c.CaseId == id)).Any(c => c is null || !c.Stable) ||
            reports.Select(r => r.Cases.Single(c => c.CaseId == id).Signature).Distinct(StringComparer.Ordinal).Count() > 1).ToArray();
        var first = levels[0];
        var last = levels[^1];
        var scaling = new DiagnosticsLoadScaling(Ratio(last.Tool.P95, first.Tool.P95), Ratio(last.Planner.P95, first.Planner.P95),
            Ratio(last.Sandbox.P50, first.Sandbox.P50), Ratio(last.RunsPerSecond, first.RunsPerSecond));
        var failedLevels = levels.Where(l => !l.RepeatPassed).Select(l => $"c{l.Concurrency}").ToArray();
        var checks = new List<DiagnosticsGateCheck>
        {
            new("level-gates", failedLevels.Length == 0, failedLevels.Length == 0
                ? $"repeat gate passed at concurrency {string.Join("/", levels.Select(l => l.Concurrency))}" : "failed: " + string.Join(", ", failedLevels)),
            new("cross-level-stability", unstable.Length == 0, unstable.Length == 0
                ? $"{reports[0].Cases.Count} cases produced one outcome signature across all levels" : "unstable: " + string.Join(", ", unstable))
        };
        return new("0.1", executor, cases, runs, levels, unstable, scaling, checks, checks.All(c => c.Passed));
    }

    public static string Markdown(DiagnosticsLoadReport report)
    {
        var text = new StringBuilder();
        string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        text.AppendLine($"# Diagnostics load report ({report.Executor})");
        text.AppendLine();
        text.AppendLine($"{report.Cases} cases x {report.Iterations} iteration(s) per level. Gate: **{(report.Passed ? "PASS" : "FAIL")}**. Latency and throughput are host-dependent and not gated.");
        text.AppendLine();
        text.AppendLine("| Concurrency | Runs | Wall s | Runs/s | Stable | Succeeded | Replayed | Planner p50/p95 ms | Tool p50/p95 ms | Sandbox p50/p95 ms | Stage drift |");
        text.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var l in report.Levels)
            text.AppendLine($"| {l.Concurrency} | {l.Runs} | {F(l.WallClockMs / 1000)} | {F(l.RunsPerSecond)} | {l.StableCases}/{l.Cases} | {l.Succeeded}/{l.Runs} | {l.Replayed}/{l.Runs} | " +
                $"{F(l.Planner.P50)} / {F(l.Planner.P95)} | {F(l.Tool.P50)} / {F(l.Tool.P95)} | {F(l.Sandbox.P50)} / {F(l.Sandbox.P95)} | {(l.StageDriftAlarm is null ? "none" : $"alarm @{l.StageDriftAlarm}")} |");
        text.AppendLine();
        text.AppendLine($"Scaling from c{report.Levels[0].Concurrency} to c{report.Levels[^1].Concurrency}: tool p95 x{F(report.Scaling.ToolP95Ratio)}, " +
            $"planner p95 x{F(report.Scaling.PlannerP95Ratio)}, sandbox p50 x{F(report.Scaling.SandboxP50Ratio)}, throughput x{F(report.Scaling.ThroughputRatio)}.");
        text.AppendLine();
        foreach (var check in report.GateChecks) text.AppendLine($"- {(check.Passed ? "PASS" : "FAIL")} {check.Name}: {check.Detail}");
        return text.ToString();
    }

    public static int[] ParseLevels(string text)
    {
        var levels = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(t => int.Parse(t, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();
        if (levels.Length is 0 or > 8 || levels.Any(l => l is < 1 or > 64) || levels.Distinct().Count() != levels.Length ||
            !levels.SequenceEqual(levels.Order()))
            throw new ArgumentException("--levels must be 1-8 distinct ascending values between 1 and 64.");
        return levels;
    }

    private static double Ratio(double now, double before) => before <= 0 ? 0 : Math.Round(now / before, 2);
    private static string Json<T>(T value) =>
        JsonSerializer.Serialize(value, new JsonSerializerOptions(RepositoryToolExecutor.JsonOptions) { WriteIndented = true }) + "\n";

    private static Dictionary<string, string> Parse(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index += 2)
            if (index + 1 >= args.Length || !Known.Contains(args[index]) || !result.TryAdd(args[index], args[index + 1]))
                throw new ArgumentException("Usage: load-diagnostics --snapshot-dir <dir> --cases-root <dir> --output-dir <dir> --hmac-key <key> [--executor container-v1|process-v1] [--worker-assembly <dll>] [--snapshot-dir-v2 <dir>] [--snapshot-dir-aos <dir>] [--levels 1,2,4,8] [--runs <n>] [--baseline-runs <n>] [--latency-slack <fraction>] [--latency-threshold <fraction>]");
        foreach (var key in Known.Take(4)) if (!result.ContainsKey(key)) throw new ArgumentException($"Missing {key}.");
        return result;
    }
}
