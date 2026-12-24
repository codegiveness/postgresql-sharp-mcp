// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Text.Json;
using System.Text.Json.Nodes;

namespace PostgreSqlMcp.Verify.Tests;

/// <summary>
/// The comparator against CodeQL-shaped reports. A rejection must come from the intended gate check: the exception type and a
/// fixed message fragment both have to match.
/// </summary>
public sealed class SarifGateCodeQlTests : IDisposable
{
    private const string NewHighFindings = "rejected new high-severity findings";
    private readonly TemporaryDirectory _temporary = new();
    private readonly string _baseline;
    private readonly string _candidate;

    public SarifGateCodeQlTests()
    {
        _baseline = Directory.CreateDirectory(Path.Combine(_temporary.Path, "baseline")).FullName;
        _candidate = Directory.CreateDirectory(Path.Combine(_temporary.Path, "candidate")).FullName;
    }

    public void Dispose() => _temporary.Dispose();

    private string BaselineFile => Path.Combine(_baseline, "csharp.sarif");
    private string CandidateFile => Path.Combine(_candidate, "csharp.sarif");

    private static JsonObject Finding(string? fingerprint = "stable", int line = 10, string path = "src/File.cs", string severity = "7")
    {
        JsonObject result = JsonSerializer.SerializeToNode(new
        {
            ruleId = "cs/security-rule",
            ruleIndex = 0,
            properties = new Dictionary<string, string> { ["security-severity"] = severity },
            message = new { text = "sensitive-finding-message" },
            locations = new[] { new { physicalLocation = new { artifactLocation = new { uri = path }, region = new { startLine = line, startColumn = 1 }, contextRegion = new { snippet = new { text = "sensitive-source-snippet" } } } } }
        })!.AsObject();
        if (fingerprint is not null) result["partialFingerprints"] = new JsonObject { ["primaryLocationLineHash"] = fingerprint };
        return result;
    }

    private static JsonObject Report(params JsonObject[] results) => JsonSerializer.SerializeToNode(new
    {
        version = "2.1.0",
        runs = new[] { new
        {
            tool = new { driver = new { name = "CodeQL", version = "2.27.1", rules = new[] { new { id = "cs/security-rule", defaultConfiguration = new { level = "warning" } } } } },
            invocations = new[] { new { executionSuccessful = true } },
            results
        } }
    })!.AsObject();

    private void Write(JsonObject before, JsonObject after)
    {
        File.WriteAllText(BaselineFile, before.ToJsonString());
        File.WriteAllText(CandidateFile, after.ToJsonString());
    }

    private void Accepts(JsonObject before, JsonObject after)
    {
        Write(before, after);
        SarifGate.Run(_baseline, _candidate, TextWriter.Null);
    }

    private void Rejects(JsonObject before, JsonObject after, string expected)
    {
        Write(before, after);
        RejectsFiles(_candidate, expected);
    }

    private void RejectsFiles(string candidate, string expected) =>
        Assert.Contains(expected, Assert.Throws<VerificationException>(() => SarifGate.Run(_baseline, candidate, TextWriter.Null)).Message, StringComparison.Ordinal);

    [Fact]
    public void A_new_finding_exactly_at_the_cvss_boundary_is_rejected() => Rejects(Report(), Report(Finding()), NewHighFindings);

    [Fact]
    public void An_unchanged_high_finding_is_accepted() => Accepts(Report(Finding()), Report(Finding()));

    [Fact]
    public void A_stable_fingerprint_survives_file_and_line_movement() => Accepts(Report(Finding()), Report(Finding(line: 90, path: "moved.cs")));

    [Fact]
    public void A_new_low_severity_finding_is_accepted() => Accepts(Report(), Report(Finding(severity: "6.9")));

    [Fact]
    public void A_severity_escalation_is_a_new_high_finding() => Rejects(Report(Finding(severity: "6.9")), Report(Finding()), NewHighFindings);

    [Fact]
    public void A_different_fingerprint_of_the_same_rule_is_rejected() => Rejects(Report(Finding()), Report(Finding(fingerprint: "new")), NewHighFindings);

    [Fact]
    public void A_duplicate_candidate_finding_consumes_the_baseline_once() => Rejects(Report(Finding()), Report(Finding(), Finding()), NewHighFindings);

    [Fact]
    public void The_location_fallback_accepts_an_unchanged_location() => Accepts(Report(Finding(fingerprint: null)), Report(Finding(fingerprint: null)));

    [Fact]
    public void The_location_fallback_rejects_a_different_file() =>
        Rejects(Report(Finding(fingerprint: null)), Report(Finding(fingerprint: null, path: "other.cs")), NewHighFindings);

    [Fact]
    public void The_location_fallback_rejects_a_shifted_line() =>
        Rejects(Report(Finding(fingerprint: null)), Report(Finding(fingerprint: null, line: 11)), NewHighFindings);

    [Fact]
    public void A_fingerprint_cannot_suppress_another_rule()
    {
        JsonObject differentRule = Report(Finding());
        differentRule["runs"]![0]!["tool"]!["driver"]!["rules"]![0]!["id"] = "cs/other-rule";
        differentRule["runs"]![0]!["results"]![0]!["ruleId"] = "cs/other-rule";

        Rejects(Report(Finding()), differentRule, NewHighFindings);
    }

    [Fact]
    public void A_different_tool_is_an_inventory_mismatch()
    {
        JsonObject differentTool = Report(Finding());
        differentTool["runs"]![0]!["tool"]!["driver"]!["name"] = "Other scanner";

        Rejects(Report(Finding()), differentTool, "tool inventories differ");
    }

    [Fact]
    public void A_severity_on_the_result_counts()
    {
        JsonObject finding = Finding(severity: "1");
        finding["properties"] = new JsonObject { ["security-severity"] = "9.8" };

        Rejects(Report(), Report(finding), NewHighFindings);
    }

    [Fact]
    public void A_rule_severity_cannot_be_lowered_by_the_result_severity()
    {
        JsonObject report = Report(Finding(severity: "1"));
        report["runs"]![0]!["tool"]!["driver"]!["rules"]![0]!["properties"] = new JsonObject { ["security-severity"] = "8.1" };

        Rejects(Report(), report, NewHighFindings);
    }

    [Fact]
    public void A_named_high_severity_counts()
    {
        JsonObject finding = Finding(severity: "1");
        finding["properties"] = new JsonObject { ["severity"] = "high" };

        Rejects(Report(), Report(finding), NewHighFindings);
    }

    [Fact]
    public void An_error_level_counts()
    {
        JsonObject finding = Finding(severity: "1");
        finding["level"] = "error";

        Rejects(Report(), Report(finding), NewHighFindings);
    }

    [Fact]
    public void A_malformed_severity_fails_closed() =>
        Rejects(Report(), Report(Finding(severity: "not-a-score")), "Invalid SARIF security severity");

    [Fact]
    public void A_failed_invocation_is_not_clean()
    {
        JsonObject report = Report();
        report["runs"]![0]!["invocations"]![0]!["executionSuccessful"] = false;

        Rejects(Report(), report, "invocation failed or omitted execution status");
    }

    [Fact]
    public void Missing_invocation_evidence_is_rejected()
    {
        JsonObject report = Report();
        report["runs"]![0]!.AsObject().Remove("invocations");

        Rejects(Report(), report, "required array is missing or malformed");
    }

    [Fact]
    public void An_error_notification_overrides_the_success_flag()
    {
        JsonObject report = Report();
        report["runs"]![0]!["invocations"]![0]!["toolExecutionNotifications"] = new JsonArray(new JsonObject { ["level"] = "error", ["message"] = new JsonObject { ["text"] = "sensitive-notification" } });

        Rejects(Report(), report, "reported an error notification");
    }

    [Fact]
    public void A_high_finding_without_a_safe_matching_identity_is_rejected()
    {
        JsonObject finding = Finding(fingerprint: null);
        finding.Remove("locations");

        Rejects(Report(), Report(finding), "neither a fingerprint nor a precise location");
    }

    [Fact]
    public void Malformed_json_is_rejected()
    {
        File.WriteAllText(BaselineFile, Report().ToJsonString());
        File.WriteAllText(CandidateFile, "{");

        Assert.Contains("JSON payload", Assert.ThrowsAny<JsonException>(() => SarifGate.Run(_baseline, _candidate, TextWriter.Null)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_directory_without_reports_is_rejected()
    {
        File.WriteAllText(BaselineFile, Report().ToJsonString());

        RejectsFiles(_candidate, "contains no reports");
    }

    [Fact]
    public void A_missing_directory_is_rejected()
    {
        File.WriteAllText(BaselineFile, Report().ToJsonString());

        RejectsFiles(Path.Combine(_temporary.Path, "absent"), "directory is missing");
    }

    [Fact]
    public void A_missing_language_report_is_rejected()
    {
        Write(Report(), Report());
        File.WriteAllText(Path.Combine(_baseline, "actions.sarif"), Report().ToJsonString());

        RejectsFiles(_candidate, "tool inventories differ");
    }

    [Fact]
    public void Diagnostics_identify_count_and_location_without_unsafe_or_sensitive_text()
    {
        Write(Report(), Report(Finding(path: "file\n::error::injected\u001b.cs")));
        using StringWriter diagnostics = new();

        VerificationException exception = Assert.Throws<VerificationException>(() => SarifGate.Run(_baseline, _candidate, diagnostics));

        Assert.Contains(NewHighFindings, exception.Message, StringComparison.Ordinal);
        string output = diagnostics.ToString();
        Assert.Contains("new=1", output, StringComparison.Ordinal);
        Assert.Contains("line=10", output, StringComparison.Ordinal);
        Assert.All(["sensitive-finding-message", "sensitive-source-snippet", "\n::error::injected", "\u001b"],
            secret => Assert.DoesNotContain(secret, output, StringComparison.Ordinal));
    }
}
