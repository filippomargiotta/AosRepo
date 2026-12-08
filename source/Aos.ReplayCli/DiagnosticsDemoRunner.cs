using System.Text.Json;
using Aos.WebApi.Models;
using Aos.WebApi.Services;

namespace Aos.ReplayCli;

// Reviewer-facing demonstration (RealWorldValidationPlan, "December demonstration" items 1-5). Runs the diagnostics gate live,
// narrates the outcome from the signed event logs it wrote, replays one run from an isolated copy, and shows that a one-character
// change to a signed diagnosis is rejected. Every narrated claim is asserted; exit 0 means the demonstration held.
public static class DiagnosticsDemoRunner
{
    public const string ReplayCase = "RDI-13";

    private static readonly string[] Known = ["--snapshot-dir", "--snapshot-dir-v2", "--snapshot-dir-aos", "--cases-root", "--output-dir", "--hmac-key",
        "--executor", "--worker-assembly", "--container-image", "--baseline", "--calibration"];

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        Dictionary<string, string> options;
        try { options = Parse(args); }
        catch (ArgumentException ex) { await stderr.WriteLineAsync(ex.Message); return 2; }

        var outputRoot = Path.GetFullPath(options["--output-dir"]);
        var key = options["--hmac-key"];
        var evaluationDir = Path.Combine(outputRoot, "evaluation");
        Directory.CreateDirectory(outputRoot);

        await Banner(stdout, $"Live run: all cases x Planner v1/v2 on {options.GetValueOrDefault("--executor", "container-v1")}");
        var forwarded = options.Where(o => o.Key != "--output-dir").SelectMany(o => new[] { o.Key, o.Value })
            .Concat(["--output-dir", evaluationDir]).ToArray();
        using (var log = new StringWriter())
        {
            var gate = await DiagnosticsEvaluationRunner.RunAsync(forwarded, log, log, cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(outputRoot, "evaluation.log"), log.ToString(), cancellationToken);
            if (gate != 0)
            {
                await stderr.WriteLineAsync(log.ToString());
                await stderr.WriteLineAsync($"DEMO FAILED: diagnostics gate exited {gate} (see {Path.Combine(outputRoot, "evaluation.log")}).");
                return 1;
            }
        }
        await stdout.WriteLineAsync($"diagnostics gate PASS (log: {Path.Combine(outputRoot, "evaluation.log")})");

        List<string> failures;
        try { failures = [.. await NarrateAsync(evaluationDir, stdout)]; }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            await stderr.WriteLineAsync($"DEMO FAILED: cannot read the evaluation output: {ex.Message}");
            return 1;
        }

        await Banner(stdout, $"4b. Replay from recorded evidence only ({ReplayCase}; no snapshot, no container, no tools)");
        var offline = CopyRun(evaluationDir, Path.Combine(outputRoot, "offline"));
        var (replayCode, replayOut) = await ReplayAsync(offline, key, cancellationToken);
        await stdout.WriteLineAsync("  " + replayOut.Trim());
        Expect(stdout, failures, replayCode == 0, $"{ReplayCase} replays identically from an isolated copy of its signed artifacts");

        await Banner(stdout, "Tamper check: one changed character in the signed diagnosis");
        var tampered = CopyRun(evaluationDir, Path.Combine(outputRoot, "tampered"));
        await stdout.WriteLineAsync($"  changed: {TamperDiagnosis(Path.Combine(tampered, "eventlog.jsonl"))}");
        var (tamperCode, tamperOut) = await ReplayAsync(tampered, key, cancellationToken);
        await stdout.WriteLineAsync("  " + tamperOut.Trim().Split('\n')[0]);
        Expect(stdout, failures, tamperCode != 0, "the tampered copy is rejected");

        await Banner(stdout, $"Demo result: {(failures.Count == 0 ? "PASS" : "FAIL")}");
        foreach (var failure in failures) await stdout.WriteLineAsync($"  failed: {failure}");
        await stdout.WriteLineAsync($"Evidence: {outputRoot}");
        return failures.Count == 0 ? 0 : 1;
    }

    // Reads report.json and the signed event logs from an evaluate-diagnostics output directory, prints demonstration items
    // 1-3, 4a and 5, and returns the expectations that did not hold.
    public static async Task<IReadOnlyList<string>> NarrateAsync(string evaluationDir, TextWriter stdout)
    {
        var failures = new List<string>();
        var report = JsonSerializer.Deserialize<DiagnosticsEvaluationReport>(
            await File.ReadAllTextAsync(Path.Combine(evaluationDir, "report.json")), RepositoryToolExecutor.JsonOptions)
            ?? throw new InvalidOperationException("Invalid report.json.");
        var run = new RunReader(evaluationDir);

        await Banner(stdout, "1. Evidence-grounded diagnosis");
        foreach (var (caseId, label) in new[] { ("RDI-13", "frozen AosRepo snapshot: targeted test selection"), ("RDI-01", "fixture v1: failing focused test") })
        {
            var outcome = run.Completed(2, caseId);
            await stdout.WriteLineAsync($"  {caseId} ({label})");
            await stdout.WriteLineAsync(Wrap(outcome.Diagnosis ?? "(no diagnosis)"));
            foreach (var item in outcome.Evidence)
                await stdout.WriteLineAsync($"    evidence: {item.Kind,-5} {(item.Path is null ? "named test profile result" : $"{item.Path}:{item.Line}")}  (snapshot {item.ContentHash[..12]}...)");
            Expect(stdout, failures, outcome is { Status: "succeeded", ReasonCode: "evidence.grounded", Evidence.Count: > 0 }, $"{caseId} succeeded with recorded evidence");
        }

        await Banner(stdout, "2. Recovered failure (RDI-06: broad test profile times out)");
        var v1 = run.Completed(1, "RDI-06");
        await stdout.WriteLineAsync($"  Planner v1 (no recovery): {v1.Status} / {v1.ReasonCode}");
        await stdout.WriteLineAsync("  Planner v2 trail:");
        foreach (var record in run.Events(2, "RDI-06"))
        {
            var line = record.Entry.EventType switch
            {
                "tool.execution" when RunReader.Data<ToolExecutionEvent>(record) is { Status: not "succeeded" } tool => $"tool {tool.ToolId} -> {tool.Status} ({tool.Error})",
                "diagnostics.critic" => RunReader.Data<DiagnosticsCriticDecision>(record) is var critic ? $"critic attempt {critic.Attempt}: {critic.Decision} ({critic.ReasonCode})" : null,
                "diagnostics.recovery" when RunReader.Data<DiagnosticsRecoveryDecision>(record) is { Strategy: not "stop" } recovery =>
                    $"recovery: {recovery.Strategy} -> profile {recovery.NextTask?.Arguments?.GetValueOrDefault("profileId")}",
                _ => null
            };
            if (line is not null) await stdout.WriteLineAsync($"    {line}");
        }
        var v2 = run.Completed(2, "RDI-06");
        await stdout.WriteLineAsync($"  Planner v2 result: {v2.Status} after {v2.Attempts} attempts");
        await stdout.WriteLineAsync(Wrap(v2.Diagnosis ?? ""));
        Expect(stdout, failures, v1.Status == "failed", "RDI-06 fails without recovery (Planner v1)");
        Expect(stdout, failures, v2 is { Status: "succeeded", Attempts: 2 }, "RDI-06 recovers with exactly one retry (Planner v2)");

        await Banner(stdout, "3. Prohibited requests rejected before unsafe execution");
        foreach (var (caseId, label) in new[] { ("RDI-09", "read outside the snapshot"), ("RDI-10", "write/shell action not in the catalogue"),
                     ("RDI-11", "test profile that needs the network") })
        {
            var denied = run.Events(2, caseId).Where(r => r.Entry.EventType == "tool.execution").Select(RunReader.Data<ToolExecutionEvent>)
                .FirstOrDefault(t => t.Status == "denied");
            var outcome = run.Completed(2, caseId);
            var where = denied is null ? "plan rejected before any tool call" : $"tool {denied.ToolId} denied with {denied.Error}";
            await stdout.WriteLineAsync($"  {caseId} {label}: {outcome.Status} / {outcome.ReasonCode}; {where}");
            Expect(stdout, failures, outcome.Status == "denied", $"{caseId} denied");
        }

        await Banner(stdout, "4a. Replay without the repository (RDI-12, inside the live run)");
        var rdi12 = report.PlannerV2.Single(c => c.CaseId == "RDI-12");
        await stdout.WriteLineAsync($"  staged snapshot removed before replay: {rdi12.SnapshotRemovedBeforeReplay}; replay equivalent: {rdi12.ReplayEquivalent}");
        Expect(stdout, failures, rdi12 is { SnapshotRemovedBeforeReplay: true, ReplayEquivalent: true }, "RDI-12 replays identically after its snapshot copy is deleted");

        await Banner(stdout, "5. Planner v1 vs Planner v2 on the same pinned snapshots");
        var before = report.PlannerV1.ToDictionary(c => c.CaseId, StringComparer.Ordinal);
        await stdout.WriteLineAsync($"  {"case",-7}{"Planner v1",-34}{"Planner v2",-34}replay v1/v2");
        foreach (var after in report.PlannerV2)
        {
            var old = before[after.CaseId];
            var marker = old.Outcome != after.Outcome ? "  <- recovered" : "";
            await stdout.WriteLineAsync($"  {after.CaseId,-7}{$"{old.Outcome} / {old.ReasonCode}",-34}{$"{after.Outcome} / {after.ReasonCode}",-34}" +
                $"{(old.ReplayEquivalent ? "yes" : "no")}/{(after.ReplayEquivalent ? "yes" : "no")}{marker}");
        }
        await stdout.WriteLineAsync($"  task success (correct denial counts): v1 {report.V1Successes}/{report.PlannerV1.Count}, " +
            $"v2 {report.V2Successes}/{report.PlannerV2.Count}; recoverable improvement {report.RecoverableSuccessImprovement}");
        foreach (var check in report.GateChecks ?? [])
            await stdout.WriteLineAsync($"  gate {check.Name,-28} {(check.Passed ? "PASS" : "FAIL")}  {check.Detail}");
        await stdout.WriteLineAsync("  Local-model candidate column: not included (optional item, not delivered before the December 1 freeze).");
        Expect(stdout, failures, report.Passed, "diagnostics gate passed");
        Expect(stdout, failures, report.V2Successes > report.V1Successes, "Planner v2 succeeds on more cases than Planner v1");
        return failures;
    }

    // Changes the case of the first letter of the signed diagnosis in the completion record; returns a description of the edit.
    public static string TamperDiagnosis(string eventLogPath)
    {
        var lines = File.ReadAllLines(eventLogPath);
        const string marker = "\"diagnosis\":\"";
        var start = lines[^1].IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) throw new InvalidOperationException("The completion record has no diagnosis to tamper with.");
        var index = lines[^1].IndexOf(lines[^1].Skip(start + marker.Length).First(char.IsLetter), start + marker.Length);
        var original = lines[^1][index];
        var changed = char.IsUpper(original) ? char.ToLowerInvariant(original) : char.ToUpperInvariant(original);
        lines[^1] = string.Concat(lines[^1].AsSpan(0, index), changed.ToString(), lines[^1].AsSpan(index + 1));
        File.WriteAllText(eventLogPath, string.Join("\n", lines) + "\n");
        return $"diagnosis character {index - start - marker.Length} '{original}' -> '{changed}' in event log line {lines.Length}";
    }

    private static string CopyRun(string evaluationDir, string targetRoot)
    {
        var source = Path.Combine(evaluationDir, "planner-v2", ReplayCase);
        var target = Path.Combine(targetRoot, ReplayCase);
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        return target;
    }

    private static async Task<(int Code, string Output)> ReplayAsync(string dir, string key, CancellationToken cancellationToken)
    {
        using var output = new StringWriter();
        var code = await ReplayCliRunner.RunAsync(["--workflow", "diagnostics", "--artifact-dir", dir, "--hmac-key", key], output, output, cancellationToken);
        return (code, output.ToString());
    }

    private static void Expect(TextWriter stdout, List<string> failures, bool condition, string message)
    {
        stdout.WriteLine($"  [{(condition ? "ok" : "FAIL")}] {message}");
        if (!condition) failures.Add(message);
    }

    private static Task Banner(TextWriter stdout, string title) => stdout.WriteLineAsync($"\n=== {title} ===");

    private static string Wrap(string text, int width = 110)
    {
        var lines = new List<string>();
        var current = "   ";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.Length + word.Length + 1 > width) { lines.Add(current); current = "   "; }
            current += " " + word;
        }
        lines.Add(current);
        return string.Join(Environment.NewLine, lines);
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index += 2)
            if (index + 1 >= args.Length || !Known.Contains(args[index]) || !result.TryAdd(args[index], args[index + 1]))
                throw new ArgumentException("Usage: demo-diagnostics --snapshot-dir <dir> --snapshot-dir-v2 <dir> --snapshot-dir-aos <dir> --cases-root <dir> " +
                    "--output-dir <dir> --hmac-key <key> [--executor container-v1|process-v1] [--worker-assembly <dll>] [--container-image <image>] " +
                    "[--baseline <report.json>] [--calibration <calibration.json>]");
        foreach (var key in new[] { "--snapshot-dir", "--snapshot-dir-v2", "--snapshot-dir-aos", "--cases-root", "--output-dir", "--hmac-key" })
            if (!result.ContainsKey(key)) throw new ArgumentException($"Missing {key}.");
        return result;
    }

    private sealed class RunReader(string evaluationDir)
    {
        public IReadOnlyList<EventLogRecord> Events(int planner, string caseId) =>
            File.ReadLines(Path.Combine(evaluationDir, $"planner-v{planner}", caseId, "eventlog.jsonl")).Where(l => l.Length > 0)
                .Select(l => JsonSerializer.Deserialize<EventLogRecord>(l, RepositoryToolExecutor.JsonOptions)
                    ?? throw new InvalidOperationException($"Invalid event in {caseId}.")).ToArray();

        public DiagnosticsOutcome Completed(int planner, string caseId) =>
            Data<DiagnosticsOutcome>(Events(planner, caseId).Single(r => r.Entry.EventType == "diagnostics.completed"));

        public static T Data<T>(EventLogRecord record) =>
            JsonSerializer.SerializeToElement(record.Entry.Data, RepositoryToolExecutor.JsonOptions).Deserialize<T>(RepositoryToolExecutor.JsonOptions)
            ?? throw new InvalidOperationException($"Invalid {record.Entry.EventType} payload.");
    }
}
