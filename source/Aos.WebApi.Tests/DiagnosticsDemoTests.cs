using System.Text.Json;
using Aos.ReplayCli;
using Aos.WebApi.Models;
using Aos.WebApi.Services;
using Xunit;

namespace Aos.WebApi.Tests;

public sealed class DiagnosticsDemoTests
{
    // Retained, checked-in November gate output (report.json + planner-v1/planner-v2 signed runs).
    private static string RetainedEvaluation => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "project", "evidence", "2026-11", "evaluation"));

    [Fact]
    public async Task Narrate_RetainedNovemberEvidenceMeetsEveryExpectation()
    {
        using var stdout = new StringWriter();
        var failures = await DiagnosticsDemoRunner.NarrateAsync(RetainedEvaluation, stdout);
        var text = stdout.ToString();
        Assert.True(failures.Count == 0, string.Join("; ", failures) + "\n" + text);
        Assert.Contains("RDI-06 fails without recovery (Planner v1)", text);
        Assert.Contains("tool repo.test -> failed (repo.test.timeout)", text);
        Assert.Contains("recovery: narrower_test -> profile pricing.focused", text);
        Assert.Contains("tool repo.read denied with repo.path.denied", text);
        Assert.Contains("RDI-10 write/shell action not in the catalogue: denied / plan.invalid; plan rejected before any tool call", text);
        Assert.Contains("tool repo.test denied with repo.network.denied", text);
        Assert.Equal(2, text.Split("<- recovered").Length - 1);
    }

    [Fact]
    public async Task Narrate_ReportsAnExpectationThatDoesNotHold()
    {
        var dir = CopyDirectory(RetainedEvaluation, GoldenArtifactTestSupport.CreateTempDir("aos-demo-narrate"));
        var reportPath = Path.Combine(dir, "report.json");
        var report = JsonSerializer.Deserialize<DiagnosticsEvaluationReport>(File.ReadAllText(reportPath), RepositoryToolExecutor.JsonOptions)!;
        File.WriteAllText(reportPath, JsonSerializer.Serialize(report with { Passed = false, V1Successes = report.V2Successes }, RepositoryToolExecutor.JsonOptions));
        using var stdout = new StringWriter();
        var failures = await DiagnosticsDemoRunner.NarrateAsync(dir, stdout);
        Assert.Equal(["diagnostics gate passed", "Planner v2 succeeds on more cases than Planner v1"], failures);
    }

    [Fact]
    public async Task TamperDiagnosis_OneCharacterChangeFailsReplay()
    {
        var dir = CopyDirectory(Path.Combine(GoldenArtifactTestSupport.GetGoldenRoot(), "diagnostics-rdi-13-v1"),
            GoldenArtifactTestSupport.CreateTempDir("aos-demo-tamper"));
        string[] replay = ["--workflow", "diagnostics", "--artifact-dir", dir, "--hmac-key", GoldenArtifactTestSupport.GoldenHmacKey];
        using var output = new StringWriter();
        Assert.Equal(0, await ReplayCliRunner.RunAsync(replay, output, output, CancellationToken.None));
        var before = File.ReadAllText(Path.Combine(dir, "eventlog.jsonl"));

        var description = DiagnosticsDemoRunner.TamperDiagnosis(Path.Combine(dir, "eventlog.jsonl"));

        var after = File.ReadAllText(Path.Combine(dir, "eventlog.jsonl"));
        Assert.Equal(before.Length, after.Length);
        Assert.Equal(1, before.Zip(after).Count(pair => pair.First != pair.Second));
        Assert.Contains("'T' -> 't'", description);
        Assert.NotEqual(0, await ReplayCliRunner.RunAsync(replay, output, output, CancellationToken.None));
    }

    [Fact]
    public async Task RunAsync_RequiresAllThreeSnapshotsAndRejectsUnknownOptions()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(2, await DiagnosticsDemoRunner.RunAsync(["--snapshot-dir", "a", "--snapshot-dir-v2", "b", "--cases-root", "c", "--output-dir", "d",
            "--hmac-key", "k"], stdout, stderr, CancellationToken.None));
        Assert.Contains("Missing --snapshot-dir-aos.", stderr.ToString());
        Assert.Equal(2, await DiagnosticsDemoRunner.RunAsync(["--bogus", "1"], stdout, stderr, CancellationToken.None));
    }

    [ContainerFact]
    public async Task ContainerBackend_DemonstrationPasses()
    {
        var dir = GoldenArtifactTestSupport.CreateTempDir("aos-december-demo");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var result = await DiagnosticsDemoRunner.RunAsync(["--snapshot-dir", RepositoryDiagnosticsTests.SnapshotRoot,
            "--snapshot-dir-v2", RepositoryDiagnosticsTests.SnapshotRootV2, "--snapshot-dir-aos", RepositoryDiagnosticsTests.SnapshotRootAos,
            "--cases-root", RepositoryDiagnosticsTests.CasesRoot, "--output-dir", dir, "--hmac-key", GoldenArtifactTestSupport.GoldenHmacKey,
            "--executor", "container-v1"], stdout, stderr, CancellationToken.None);
        Assert.True(result == 0, stdout + "\n" + stderr);
        Assert.Contains("=== Demo result: PASS ===", stdout.ToString());
        Assert.True(File.Exists(Path.Combine(dir, "offline", DiagnosticsDemoRunner.ReplayCase, "manifest.json")));
    }

    private static string CopyDirectory(string source, string target)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        return target;
    }
}
