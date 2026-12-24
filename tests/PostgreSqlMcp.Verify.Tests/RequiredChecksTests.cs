// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

namespace PostgreSqlMcp.Verify.Tests;

/// <summary>The release waits for the required checks of the tagged commit; anything but a trusted success must stop it.</summary>
public sealed class RequiredChecksTests
{
    private const string App = "github-actions";
    private static readonly string[] Required = ["build", "lint"];
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(2);
    private int _fetches;

    private static CheckRun Run(long id, string name, string status, string? conclusion, string app = App) => new(id, name, status, conclusion, app);

    private static CheckRun Done(long id, string name, string? conclusion, string app = App) => Run(id, name, "completed", conclusion, app);

    private static (IReadOnlyList<string> Pending, IReadOnlyList<string> Failed) Evaluate(params CheckRun[] runs) => RequiredChecks.Evaluate(App, Required, runs);

    private static void Passes(params CheckRun[] runs)
    {
        (IReadOnlyList<string> pending, IReadOnlyList<string> failed) = Evaluate(runs);
        Assert.Empty(pending);
        Assert.Empty(failed);
    }

    [Fact]
    public void Success_passes_and_checks_that_are_not_required_are_ignored() =>
        Passes(Done(1, "build", "success"), Done(2, "lint", "success"), Done(3, "unrelated", "failure"));

    [Fact]
    public void Skipped_and_neutral_conclusions_pass() => Passes(Done(1, "build", "skipped"), Done(2, "lint", "neutral"));

    [Fact]
    public void A_check_that_never_reported_is_pending()
    {
        (IReadOnlyList<string> pending, IReadOnlyList<string> failed) = Evaluate(Done(1, "build", "success"));

        Assert.StartsWith("lint ", Assert.Single(pending), StringComparison.Ordinal);
        Assert.Empty(failed);
    }

    [Theory]
    [InlineData("failure")]
    [InlineData("cancelled")]
    [InlineData("timed_out")]
    [InlineData("action_required")]
    [InlineData("stale")]
    [InlineData("startup_failure")]
    public void An_unsuccessful_conclusion_fails(string conclusion) =>
        Assert.Contains(conclusion, Assert.Single(Evaluate(Done(1, "build", "success"), Done(2, "lint", conclusion)).Failed), StringComparison.Ordinal);

    [Fact]
    public void A_completed_run_without_a_conclusion_fails() => Assert.Single(Evaluate(Done(1, "build", "success"), Done(2, "lint", null)).Failed);

    [Theory]
    [InlineData("queued")]
    [InlineData("in_progress")]
    [InlineData("waiting")]
    [InlineData("pending")]
    public void An_unfinished_status_is_pending(string status)
    {
        (IReadOnlyList<string> pending, IReadOnlyList<string> failed) = Evaluate(Done(1, "build", "success"), Run(2, "lint", status, null));

        Assert.Single(pending);
        Assert.Empty(failed);
    }

    [Fact]
    public void A_successful_rerun_supersedes_an_earlier_failure() =>
        Passes(Done(1, "build", "failure"), Done(5, "build", "success"), Done(2, "lint", "success"));

    [Fact]
    public void A_failed_rerun_supersedes_an_earlier_success() =>
        Assert.Single(Evaluate(Done(1, "build", "success"), Done(5, "build", "failure"), Done(2, "lint", "success")).Failed);

    [Fact]
    public void A_newer_unfinished_rerun_makes_the_check_pending() =>
        Assert.Single(Evaluate(Done(1, "build", "success"), Run(5, "build", "in_progress", null), Done(2, "lint", "success")).Pending);

    [Fact]
    public void A_success_from_another_app_does_not_satisfy_the_check() =>
        Assert.Single(Evaluate(Done(1, "build", "success", "other-app"), Done(2, "lint", "success")).Pending);

    [Fact]
    public void A_newer_run_from_another_app_does_not_supersede_a_failure() =>
        Assert.Single(Evaluate(Done(1, "build", "failure"), Done(9, "build", "success", "other-app"), Done(2, "lint", "success")).Failed);

    [Fact]
    public void A_valid_policy_is_parsed()
    {
        var policy = RequiredCheckPolicy.Parse("""{"app":"github-actions","commit":["a","b"],"pullRequest":["c"]}""");

        Assert.Equal(App, policy.App);
        Assert.Equal(2, policy.Commit.Count);
        Assert.Single(policy.PullRequest);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"commit":["a"]}""")]
    [InlineData("""{"app":"","commit":["a"]}""")]
    [InlineData("""{"app":"x","commit":[]}""")]
    [InlineData("""{"app":"x"}""")]
    [InlineData("""{"app":"x","commit":["a","a"]}""")]
    [InlineData("""{"app":"x","commit":["a"],"pullRequest":["a"]}""")]
    [InlineData("""{"app":"x","commit":[" a"]}""")]
    [InlineData("""{"app":"x","commit":[""]}""")]
    [InlineData("""{"app":"x","commit":"a"}""")]
    [InlineData("""{"app":"x","commit":["a"],"extra":1}""")]
    [InlineData("""{"app":"x","commit":[1]}""")]
    public void A_malformed_policy_is_rejected(string json) => Assert.ThrowsAny<InvalidOperationException>(() => RequiredCheckPolicy.Parse(json));

    [Fact]
    public void The_policy_of_this_repository_is_valid()
    {
        string? repository = RepositoryRoot.Find();

        Assert.NotNull(repository);
        Assert.NotEmpty(RequiredCheckPolicy.Parse(File.ReadAllText(Path.Combine(repository, RequiredChecks.PolicyFile))).Commit);
    }

    /// <summary>Polls one check; each fetch reports the next conclusion, null meaning still in progress, and the last one repeats.</summary>
    private Task PollAsync(TimeSpan wait, params string?[] conclusions) => RequiredChecks.RequireAsync("test", App, ["build"], () =>
    {
        string? conclusion = conclusions[Math.Min(_fetches++, conclusions.Length - 1)];
        return Task.FromResult<IReadOnlyList<CheckRun>>([Run(1, "build", conclusion is null ? "in_progress" : "completed", conclusion)]);
    }, wait, Tick);

    [Fact]
    public async Task Polling_continues_until_the_pending_check_completes()
    {
        await PollAsync(TimeSpan.FromSeconds(30), null, null, "success");

        Assert.Equal(3, _fetches);
    }

    [Fact]
    public async Task A_failure_ends_polling_immediately()
    {
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => PollAsync(TimeSpan.FromSeconds(30), null, "failure", "success"));

        Assert.Equal(2, _fetches);
    }

    [Fact]
    public async Task Polling_retries_until_the_wait_elapses_and_then_fails()
    {
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => PollAsync(TimeSpan.FromMilliseconds(30), [null]));

        Assert.True(_fetches > 1, $"Expected more than one evaluation, got {_fetches}.");
    }

    [Fact]
    public async Task Without_a_wait_a_pending_check_fails_after_one_evaluation()
    {
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => PollAsync(TimeSpan.Zero, [null]));

        Assert.Equal(1, _fetches);
    }

    [Fact]
    public async Task A_check_that_is_missing_fails() => await Assert.ThrowsAnyAsync<InvalidOperationException>(static () =>
        RequiredChecks.RequireAsync("test", App, ["build"], static () => Task.FromResult<IReadOnlyList<CheckRun>>([]), TimeSpan.Zero, Tick));
}
