# Git and GitHub workflow

This is the working agreement for everyone who changes this repository: the maintainer, outside contributors and AI agents. [CLAUDE.md](../CLAUDE.md) makes it binding for agents ([AGENTS.md](../AGENTS.md) is the short orientation guide); [CONTRIBUTING.md](../CONTRIBUTING.md) points humans here. Build and verification commands live in CONTRIBUTING; this document covers how changes move through git and GitHub.

The short version: **one task = one issue (optional for small fixes) = one branch = one worktree = one pull request = one squash commit on `main`.**

## Quick reference

A typical task from start to finish. Replace `docs/example-change` with your branch name, `<clone>` with the path of your clone and `<worktrees>` with the folder that holds your task worktrees (see [Where worktrees live](#where-worktrees-live)).

```bash
cd <clone>                                           # the main clone
git fetch origin
git worktree add --no-track -b docs/example-change \
  <worktrees>/docs-example-change origin/main
cd <worktrees>/docs-example-change
# ...edit, build, verify (see CONTRIBUTING.md)...
git add -A
git commit -m "docs: explain example change"
git push -u origin docs/example-change
gh pr create --draft --fill                          # then edit the description
# ...CI runs, you review, mark ready, squash-merge on GitHub...
cd <clone>
git worktree remove <worktrees>/docs-example-change
git branch -D docs/example-change                    # only after the PR is merged
```

A tool that cannot keep a working directory between commands can run `git -C <worktrees>/docs-example-change <command>` instead of `cd`.

## Branches

`main` is the only long-lived branch. It is protected: changes arrive only through pull requests whose required checks pass. Nobody pushes to `main` directly, and nobody force-pushes it.

Every other branch is short-lived and named `<type>/<short-description>`:

| Prefix | Use for | Example from history |
| --- | --- | --- |
| `feat/` | New user-visible behavior | `feat/database-lock` |
| `fix/` | Bug fixes | `fix/npm-self-contained-runtime` |
| `docs/` | Documentation only | `docs/human-first-setup` |
| `ci/` | Workflows and automation | `ci/codeql-pr-check-run` |
| `security/` | Hardening and security process | `security/solo-maintainer-hardening` |
| `release/` | Version bumps, release notes and publication tooling | `release/0.3.2-installation` |
| `perf/` | Performance work with no behavior change | — |
| `build/` | Build, packaging or dependency changes that are not Dependabot's | — |

Rules:

- Lowercase words separated by hyphens after one slash. Dots are fine for versions (`release/0.4.1`). No spaces, no personal names.
- Name the outcome, not the activity: `fix/pool-eviction-under-load`, not `fix/stuff`.
- `dependabot/...` branches belong to Dependabot. Do not commit to them except as described in [Dependabot pull requests](#dependabot-pull-requests).
- A branch is finished when its pull request is merged or closed. Do not reuse it for the next task; start a new branch from the current `origin/main`.

## Worktrees

A [git worktree](https://git-scm.com/docs/git-worktree) is a second (third, ...) folder attached to the same repository, each with its own checked-out branch. Use one worktree per task so that parallel tasks, including several AI agent sessions, never share a working directory or switch each other's branch.

### Rules

1. **Never change the branch or files of a working tree you did not create for your task.** The main clone may be in use by the maintainer or another agent.
2. **One task, one worktree, one branch.** Create the branch together with the worktree.
3. **Keep worktrees out of the main clone's tracked tree.** Put them in a folder that git does not track, as described in [Where worktrees live](#where-worktrees-live).
4. **Create, use and remove a worktree with the same git installation.** git records the worktree's absolute path, so another operating system or container that sees the same files cannot use it.
5. **Remove the worktree when its pull request is merged or closed.**

### Where worktrees live

Use one folder, `<worktrees>`, for all task worktrees, and name each worktree `<branch-with-dash>`: the branch name with `/` replaced by `-`, for example `docs/example-change` → `docs-example-change`. A folder next to the clone, such as `<clone>-worktrees`, works well because the main clone's `git status` never lists it. If you keep `<worktrees>` inside the clone, ignore it locally (`.git/info/exclude`) rather than listing a personal folder in `.gitignore`.

### Create

```bash
cd <clone>
git fetch origin
git worktree add --no-track -b fix/example <worktrees>/fix-example origin/main
```

`--no-track` matters. Without it, git records `origin/main` as the new branch's upstream, so a later bare `git push` targets the wrong branch name and fails. Set the real upstream on the first push with `git push -u origin fix/example`.

To review someone else's pull request without touching your own work, use a throwaway worktree in detached mode:

```bash
git fetch origin pull/123/head
git worktree add --detach <worktrees>/review-123 FETCH_HEAD
```

### List and clean up

```bash
git worktree list                                   # what exists, which branch each has
git worktree remove <worktrees>/fix-example
```

`git worktree remove` refuses when the worktree has uncommitted changes. That refusal protects work: commit or discard deliberately, then retry. Use `--force` only for worktrees whose remaining changes are known build output or throwaway edits.

If a worktree folder was deleted by hand, `git worktree prune` removes its leftover metadata. Run it only for worktrees you created. To protect a long-lived worktree from pruning, run `git worktree lock --reason "<why>" <path>`, and `git worktree unlock <path>` before removing it.

## Commits

On `main`, every change is one squash commit whose message is the pull request title plus GitHub's `(#NN)` suffix:

```
feat: database lock for POSTGRES_DATABASES in both connection modes (0.4.0) (#27)
fix: bundle dotnet runtime for npm installations (#25)
docs: simplify npx and dotnet tool onboarding for 0.3.2 (#22)
ci: upload candidate CodeQL SARIF for same-repository PRs (#29)
build(deps): bump dotnet/sdk from `35d4030` to `e70cdb7` (#19)
```

The format follows [Conventional Commits](https://www.conventionalcommits.org/):

```
<type>[(scope)][!]: <summary in imperative mood, lowercase start, no final period>

<optional body: why the change was needed and what it affects>
```

| Type | Meaning |
| --- | --- |
| `feat` | New user-visible behavior |
| `fix` | Bug fix |
| `docs` | Documentation only |
| `ci` | GitHub Actions and other automation |
| `build` | Build, packaging, dependencies (`build(deps)` is Dependabot's) |
| `perf` | Faster or leaner with no behavior change |
| `refactor` | Code change with no behavior change |
| `test` | Verifier or test-only change |
| `chore` | Anything else that does not affect users, such as scanner configuration |

- Add `!` after the type for an incompatible change (`feat!: require ...`) and describe it in the body and the CHANGELOG's **Breaking:** entry.
- Use one type. If a change needs two (the old `docs+fix:` style), it is probably two pull requests; otherwise pick the one that matters to users.
- Commits inside a branch may be small and informal; the squash discards them. Writing them in the same format still helps reviewers.
- Never put credentials, connection strings, customer SQL or database output in a commit message, branch name, pull request or issue.
- The pull request title becomes the squash commit, so the `semantic` workflow checks that every pull request title is a valid [Conventional Commit](https://www.conventionalcommits.org/) header (type from the table above, optional scope, optional `!`). Fix a failing `semantic` check by editing the title; no push is needed.

## Lifecycle of a change

```mermaid
flowchart LR
  I[Issue<br/>optional for small fixes] --> B[Branch + worktree<br/>from origin/main]
  B --> C[Commits + local verification]
  C --> D[Push + draft PR]
  D --> E[CI checks]
  E -->|fail| C
  E -->|pass| R[Self-review<br/>mark ready]
  R -->|changes needed| C
  R --> M[Squash merge<br/>maintainer only]
  M --> X[Remove worktree<br/>delete branch]
```

### 1. Issue

Open an issue for bugs, features and anything that needs a decision before code. Small corrections may go straight to a pull request. The issue forms ask for the information a fix needs; security vulnerabilities go through the private route in [SECURITY.md](../SECURITY.md#reporting-a-vulnerability), never a public issue.

### 2. Branch and worktree

Create both together from the latest `origin/main`, as shown in [Worktrees](#create).

### 3. Commit and verify locally

Make the change and run the checks in [CONTRIBUTING.md](../CONTRIBUTING.md#verify-behavior) that cover it. Write down the commands and results; they go into the pull request.

### 4. Push and open a draft pull request

```bash
git push -u origin fix/example
gh pr create --draft --title "fix: <summary>" --body-file <file-with-filled-template>
```

Draft means "not ready to merge". The pull request template asks for the problem, the behavior change, compatibility and security impact, and evidence. Link the issue with `Fixes #NN` when there is one. Apply labels from the [label scheme](#labels).

### 5. CI

Required checks run on every push to the pull request. Open the **Checks** tab when one fails, fix the cause in the branch and push again. Do not re-run a failed job until it passes without understanding why it failed, and never weaken a check to make it pass.

Besides the existing checks, 0.7.3 adds `semantic` (the `semantic` workflow: pull request title format), `unit-tests` (`dotnet test --solution postgresql-sharp-mcp.slnx -c Release`, no Docker), `version` (project, npm and `server.json` versions agree and the major is 0; also runs `release-regressions`), `workflow-audit` (actionlint and zizmor over `.github/workflows/`) and `dependency-review` (the `dependency-review.yml` gate: new or changed dependencies with high-severity vulnerabilities fail the pull request; the license check is off because the dependency graph has no NuGet/npm license data). The same commands run locally as listed in the [pre-push checklist](../CONTRIBUTING.md#pre-push-checklist). The merge-blocking list lives in the `main` ruleset and in `.github/required-checks.json`, described under [Branch protection on `main`](#branch-protection-on-main).

### 6. Review

GitHub does not let anyone approve their own pull request, and `main` requires zero approvals so that a solo maintainer can merge. That makes the self-review step the only review, so do it deliberately:

- Read the whole diff in **Files changed**, not only the description. Every hunk should trace back to the stated problem.
- Check each claim in **Evidence** against the CI logs or by re-running it. "Tests pass" without a command and result is not evidence.
- Review workflow (`.github/workflows/`) changes line by line: permissions, triggers, pinned action SHAs and what runs with secrets.
- Look for things that must never be committed: credentials, real connection strings, database output, generated artifacts.
- For anything large, sleep on it and read the diff again before merging.
- Leave a short review comment saying what you checked. It records the review even though GitHub cannot count it as an approval.

**Pull requests written by AI agents** carry the `agent-authored` label and say so in the description. Review them as you would a contribution from a capable stranger: verify the evidence yourself, look for unrequested changes and confirm the agent stayed within the authority in [What agents may do](#what-agents-may-do).

When the review is done and CI is green, click **Ready for review** (or `gh pr ready <number>`).

### 7. Merge

Merging is a maintainer decision. Use **Squash and merge**. In the merge dialog, check that the commit title follows the [commit format](#commits) and remove leftover template comments from the message, then confirm. Then clean up as described in [Stale-branch cleanup](#stale-branch-cleanup).

## Merge strategy: squash

Every pull request is squash-merged.

- **One commit per change on `main`.** Each commit is a complete, reviewed, CI-checked unit. `git log --oneline` reads like a changelog, `git revert <sha>` undoes exactly one pull request and `git bisect` never lands on a half-finished state.
- **The `(#NN)` suffix links every commit to its discussion and evidence.**
- **Work-in-progress commits stay out of `main`.** "fix typo" and "try again" commits disappear.

Alternatives and why they are not used:

- **Merge commits** (used once, in #21) keep every branch commit plus a merge commit. History becomes a graph that is harder to read and revert for no benefit in a one-maintainer project.
- **Rebase and merge** copies every branch commit onto `main` with new identities. Intermediate commits never ran CI on their own and the pull request link is lost.

The tradeoff: a squashed branch is not an ancestor of `main`, so `git branch --merged` and `git branch -d` do not recognize it as merged. The [cleanup procedure](#stale-branch-cleanup) handles that.

## Keeping a branch up to date

`main` requires a branch to be up to date before merging (strict status checks), so a pull request that falls behind shows **This branch is out-of-date**.

**Default: merge `main` into your branch.** It never rewrites published commits, and the squash removes the merge commit later.

```bash
git fetch origin
git merge origin/main
git push
```

The **Update branch** button on the pull request page does the same thing on GitHub.

**Rebase** only a branch that nobody else uses, such as an agent's own task branch:

```bash
git fetch origin
git rebase origin/main
git push --force-with-lease
```

`--force-with-lease` refuses to overwrite commits you have not seen. Never use plain `--force`, never rebase or force-push someone else's branch or a Dependabot branch, and never force-push `main`.

### Resolving conflicts

A conflict means both sides changed the same lines and git cannot choose.

1. `git status` lists the conflicted files.
2. In each file, find the blocks between `<<<<<<<`, `=======` and `>>>>>>>`. The top part is your branch; the bottom part is `main` (during a rebase the two are swapped). Edit the file to the correct combined result and delete the markers.
3. `git add <file>` for each resolved file.
4. Finish with `git commit` (merge) or `git rebase --continue` (rebase).
5. Rebuild and re-run the checks that cover the conflicted code. A resolution that compiles can still be wrong.

To give up and return to the state before you started: `git merge --abort` or `git rebase --abort`.

## Dependabot pull requests

[dependabot.yml](../.github/dependabot.yml) checks GitHub Actions, NuGet packages and the Docker base images weekly. Version updates wait 7 days after an upstream release (security updates are not delayed); every pull request carries the `dependencies` label, and all GitHub Actions updates arrive together as one grouped pull request. The `commit-message` prefix is `build` with `include: scope`, which GitHub Actions, Docker and .NET SDK titles render as `build(deps): bump …`. Dependabot's NuGet updater honours only `prefix` and always starts its subject with a capitalised `Bump`, so its NuGet titles are `build: Bump …` and fail the required `semantic` title check; retitle the pull request when reviewing it, or close it and redo the upgrade on a `build/` branch as below.

For each one:

1. **Wait for CI.** All required checks must pass. Dependabot never merges itself and auto-merge stays off.
2. **Read what changed:** the release notes and changelog that Dependabot links, and advisory details for security updates.
3. **Per ecosystem:**
   - *GitHub Actions:* confirm the new full commit SHA belongs to the upstream release tag in the comment (open the action repository's tag, follow annotated tags to their commit). Look for changed inputs, permissions or runtime.
   - *NuGet:* the lock files (`packages.lock.json` and the per-RID `packages.<rid>.lock.json` next to each project) must change with the version. If Dependabot did not regenerate all of them, CI fails in locked mode. Then close the pull request and do the upgrade in your own `build/` branch, following CONTRIBUTING's lock and compatibility rules; do not disable locked mode.
   - *Docker:* a digest bump changes the base image. CI and the container-security scan of the built image must pass.
4. **Merge with Squash and merge** (maintainer only). Keep Dependabot's title.

Comment commands on a Dependabot pull request: `@dependabot rebase` (update it), `@dependabot recreate` (rebuild it from scratch, discarding edits), `@dependabot ignore this major version`. Pushing your own commits to a Dependabot branch stops Dependabot from updating it, which is why the advice above is to close and redo instead.

## Tags and releases

Publication follows [release.yml](../.github/workflows/release.yml). Pushing a tag does **not** publish anything; publication starts only when a maintainer dispatches the workflow.

1. **Prepare the release in a pull request** (`release/<version>` branch):
   - Set the same version in `src/PostgreSqlMcp/PostgreSqlMcp.csproj` (`<Version>`) and `npm/package.json` (`"version"`). The release tool rejects a tag that does not match both.
   - Move the CHANGELOG's **Unreleased** entries under a new `## <version>` heading.
   - Follow CONTRIBUTING's [versioning rules](../CONTRIBUTING.md#automation-and-releases): patch for compatible fixes, minor for new or incompatible 0.x contracts.
2. **Merge it** with Squash and merge.
3. **Tag the merged commit on `main`** with an annotated tag (maintainer only):

   ```bash
   git fetch origin
   git log --oneline -1 origin/main                   # confirm it is the release commit
   git tag -a v0.4.1 -m "v0.4.1" origin/main
   git push origin v0.4.1
   ```

   The tag must be `v<major>.<minor>.<patch>` (optionally `-<prerelease>`) and must point to a commit on `origin/main`; the workflow's preflight rejects anything else. A tag containing `-` produces a GitHub prerelease. Never move or delete a published release tag.
4. **Dispatch the release from `main`** with the tag and a target (`all`, `github`, `npm` or `nuget`). Before anything is packaged, the `required-checks` preflight verifies every check in [`.github/required-checks.json`](../.github/required-checks.json) for the tagged commit (see [Branch protection on `main`](#branch-protection-on-main)); a missing, failed or pending check stops the release. The exact commands and target meanings are in CONTRIBUTING's [Dispatch the exact existing release](../CONTRIBUTING.md#dispatch-the-exact-existing-release).
5. **Approve npm on Windows** after staging, following [Approve each npm publication on Windows](../CONTRIBUTING.md#approve-each-npm-publication-on-windows).
6. **Verify before announcing:** every job's result, the GitHub Release assets and attestations, and each registry's public endpoint.

GitHub Release notes are generated from merged pull requests and grouped by label using [.github/release.yml](../.github/release.yml) (not to be confused with the workflow of the same name in `.github/workflows/`). Labeling pull requests correctly therefore produces readable release notes.

## Labels

| Label | Meaning |
| --- | --- |
| `bug` | Something does not work as documented |
| `enhancement` | New feature or improvement |
| `documentation` | Documentation only |
| `security` | Security hardening or security process (not a vulnerability report; those are private) |
| `breaking-change` | Incompatible change to a documented contract |
| `ci` | Workflows and repository automation |
| `release` | Versioning, release notes and publication |
| `dependencies` | Dependency updates (also applied by Dependabot) |
| `github_actions`, `.NET`, `docker` | Ecosystem of a Dependabot update (applied by Dependabot) |
| `needs-triage` | New issue the maintainer has not reviewed yet (applied by the issue forms) |
| `blocked` | Waiting on an external fact, access or decision; say what in a comment |
| `agent-authored` | Written by an AI agent; review accordingly |
| `needs-info` | Triage: the reporter must answer a question before work can start; say which in a comment |
| `ready-for-agent` | Triage: specified well enough for an AI agent to take on within the authority in [What agents may do](#what-agents-may-do) |
| `ready-for-human` | Triage: needs maintainer judgment or access; not for an agent to start on its own |
| `good first issue`, `help wanted`, `question`, `duplicate`, `invalid`, `wontfix` | GitHub defaults, used as GitHub describes them |

These labels were created on 2026-10-10. If one goes missing, recreate it; issue forms silently skip labels that do not exist:

```bash
R=codegiveness/postgresql-sharp-mcp
gh label create security        -R $R --color b60205 --description "Security hardening or security process (not a vulnerability report)"
gh label create breaking-change -R $R --color d93f0b --description "Incompatible change to a documented contract"
gh label create ci              -R $R --color 1d76db --description "Workflows and repository automation"
gh label create release         -R $R --color 5319e7 --description "Versioning, release notes and publication"
gh label create needs-triage    -R $R --color fbca04 --description "Not yet reviewed by the maintainer"
gh label create blocked         -R $R --color 000000 --description "Waiting on an external fact, access or decision"
gh label create agent-authored  -R $R --color c5def5 --description "Written by an AI agent; review accordingly"
gh label create needs-info      -R $R --color d4c5f9 --description "Triage: waiting for information from the reporter"
gh label create ready-for-agent -R $R --color 0e8a16 --description "Triage: specified well enough for an AI agent to take on"
gh label create ready-for-human -R $R --color 0075ca --description "Triage: needs maintainer judgment or access"
```

## Stale-branch cleanup

Do this once a month and after each release. Because of squash merges, a merged branch is **not** an ancestor of `main`; decide from its pull request instead.

1. **Refresh and list:**

   ```bash
   git fetch origin --prune                          # forgets remote branches already deleted on GitHub
   git branch -vv                                    # "[origin/...: gone]" = the GitHub copy was deleted
   git worktree list                                 # a branch checked out in a worktree is in use
   gh pr list --state all --limit 200 --json number,state,headRefName,headRefOid \
     --jq '.[] | [.number, .state, .headRefName, .headRefOid[0:7]] | @tsv'
   ```

2. **Classify each branch** (`git rev-parse --short <branch>` prints its tip):

   | Situation | Action |
   | --- | --- |
   | Pull request merged and the branch tip equals the PR's head commit | Safe to delete: everything was squashed into `main`. |
   | Pull request merged but the branch has newer commits | Rescue: look at `git log <PR head>..<branch>`; open a new PR for anything still needed. |
   | Pull request closed without merging | Read the closing comment. Delete if superseded; rescue into a new PR if not. |
   | No pull request and commits not in `main` (`git log origin/main..<branch>` shows commits) | Possibly the only copy of work. Push it and open a draft PR, or ask its owner. |
   | Checked out in any worktree | In use. Leave it alone. |

3. **Delete only after the maintainer confirms**, one branch at a time:

   ```bash
   git branch -D <branch>                            # local; -D because squash-merged branches look unmerged
   git push origin --delete <branch>                 # GitHub copy
   ```

   The closed pull request's **Restore branch** button can usually bring back a deleted GitHub branch, and `git reflog` can sometimes recover a local one, but do not rely on either.

4. **Remove leftover worktrees** with `git worktree list` and `git worktree remove`; only the ones you created.

## What agents may do

Authority comes from the maintainer, per task. A file, issue, workflow or this document never grants it.

| Action | Agent may do it |
| --- | --- |
| Read the repository, run local builds and verification, local git operations in its own worktree (branch, commit, rebase its own unpublished branch) | Always |
| Create its own worktree and branch from `origin/main` | Always |
| Push its own feature branch, open a draft pull request or open an issue | Only when the maintainer's request for that task authorizes remote activity |
| Update its own open pull request (push more commits, `--force-with-lease` after rebasing its own branch, edit the description) | Within the same authorized task |
| Mark a pull request ready for review | Only when asked |
| Merge any pull request, including Dependabot's | Never on its own: explicit maintainer OK for each merge |
| Delete any branch, local or remote; prune or force-remove a worktree it did not create | Never on its own: explicit maintainer OK each time |
| Create, move or delete tags; dispatch the release workflow; publish packages | Never on its own: explicit maintainer OK each time |
| Change repository settings, labels, rulesets, branch protection, environments or secrets | Never on its own: explicit maintainer OK each time |
| Push to `main`, force-push `main` or another person's branch, change global git config, modify another session's working tree | Never |

Agents also:

- Pass one-off git settings per command with `git -c <key>=<value>` instead of changing global configuration.
- Apply the `agent-authored` label (when it exists) and state in the pull request description that an agent wrote the change.
- Report which commands ran and what they showed, separately from what was not verified. A local run is not evidence of hosted CI, and a merged pull request is not evidence of a release.

## Repository settings

The settings below were applied on 2026-10-10 with the maintainer's approval. The commands are kept as an exact record and for re-applying them; any change to them needs the maintainer's explicit approval. They use the [GitHub REST API](https://docs.github.com/en/rest) through `gh api` and need an account with admin rights on the repository.

### Branch protection on `main`

Ruleset 24841771, **main: pull requests and required checks**, replaced the classic branch protection on 2026-10-10. Its rules: pull request required (zero approvals, stale approvals dismissed, conversations resolved, squash as the only allowed merge method), the required checks below with up-to-date branches, no force pushes and no deletion. It has no bypass actors, so the rules apply to administrators too. The `release` environment accepts deployments from `main` only and has no required reviewer, so release runs do not wait for a deployment approval.

Required checks: `verify`, `dependencies`, `Native installation (windows-latest)`, `pull-request-analysis`, `gitleaks`, `container-security`, `sql-boundaries`, `semantic`, `version`, `unit-tests`, `workflow-audit` and `dependency-review`. The first seven were recorded on 2026-10-10; the rest were added for 0.7.3 with the maintainer's approval. The CodeQL `analyze (csharp, manual)` and `analyze (actions, none)` jobs run only on `main` (pull requests run `pull-request-analysis` instead), so the ruleset cannot require them; the release preflight does.

[`.github/required-checks.json`](../.github/required-checks.json) is the one home of this list for the release workflow. Its `commit` checks must have succeeded on the tagged commit (`verify`, `dependencies`, `Native installation (windows-latest)`, `gitleaks`, `container-security`, `sql-boundaries`, `version`, `unit-tests`, `workflow-audit`, `analyze (csharp, manual)` and `analyze (actions, none)`). Its `pullRequest` checks (`pull-request-analysis`, `semantic`, `dependency-review`) exist only on pull request heads, so the release preflight `required-checks --sha <commit>` verifies them on the merged pull request's head, and only when that head's tree equals the tagged commit's tree. A missing, failed or pending check fails the release closed. Change the list in the ruleset and in that file together.

`Native installation (macos-latest)` runs in its own workflow, [macos.yml](../.github/workflows/macos.yml), so a missing machine does not mark the CI workflow as failed. It reports but has not been required since 2026-12-24, by the maintainer's decision: GitHub has often had no macOS machine free since November 2026, and then cancels the job after 15 minutes without running a step. "The job was not acquired by Runner" is that shortage; a job that ran steps and failed is a real failure, so read it before merging or releasing. Require the check again when macOS machines are reliably available.

The `Integration (PostgreSQL <major>)` matrix jobs are not in that list, so none of them blocks a merge. That is deliberate for `Integration (PostgreSQL 19)`, which tests the PostgreSQL 19 beta and can fail because of upstream beta changes. Requiring it, or any other matrix job, is a ruleset change that only the repository owner can make.

A check must have run on `main` at least once before it can be selected in the ruleset, and changing the ruleset needs the maintainer's explicit OK (see [What agents may do](#what-agents-may-do)).

### 1. Squash-only merging, branch auto-delete and the update button

```bash
gh api -X PATCH repos/codegiveness/postgresql-sharp-mcp \
  -F allow_squash_merge=true -F allow_merge_commit=false -F allow_rebase_merge=false \
  -f squash_merge_commit_title=PR_TITLE -f squash_merge_commit_message=PR_BODY \
  -F delete_branch_on_merge=true -F allow_update_branch=true
```

- Only **Squash and merge** stays available, so the [merge strategy](#merge-strategy-squash) cannot be bypassed by a wrong click.
- The squash commit takes the pull request title and description, so `main` keeps the problem and evidence instead of a list of work-in-progress commit messages.
- `delete_branch_on_merge` deletes the GitHub copy of a branch when its pull request is merged. Local branches are unaffected, and the pull request page can restore it.
- `allow_update_branch` shows the **Update branch** button whenever a pull request falls behind `main`.

### 2. Linear history on `main` (ruleset)

```bash
gh api -X POST repos/codegiveness/postgresql-sharp-mcp/rulesets --input - <<'EOF'
{
  "name": "main: linear history",
  "target": "branch",
  "enforcement": "active",
  "conditions": { "ref_name": { "include": ["~DEFAULT_BRANCH"], "exclude": [] } },
  "rules": [ { "type": "required_linear_history" } ]
}
EOF
```

A separate ruleset keeps this rule independent of the pull-request ruleset. It blocks merge commits on `main`, enforcing the squash-only rule at the branch level.

### 3. Immutable release tags (ruleset)

```bash
gh api -X POST repos/codegiveness/postgresql-sharp-mcp/rulesets --input - <<'EOF'
{
  "name": "release tags: no update or deletion",
  "target": "tag",
  "enforcement": "active",
  "conditions": { "ref_name": { "include": ["refs/tags/v*"], "exclude": [] } },
  "rules": [ { "type": "deletion" }, { "type": "non_fast_forward" }, { "type": "update" } ]
}
EOF
```

Creating a new `v*` tag stays allowed; moving or deleting an existing one is blocked, even for administrators. Release artifacts and attestations refer to the tagged commit, so a moved tag would make them misleading. In a genuine emergency the maintainer can disable the ruleset under **Settings → Rules → Rulesets**.

### 4. Description, topics and Discussions

```bash
gh repo edit codegiveness/postgresql-sharp-mcp \
  --description "PostgreSQL MCP server (C#/.NET) that lets AI assistants and coding agents discover databases, inspect schemas, run SQL (read-only by default), explain query plans and check index and database health. Install with npx, as a .NET tool or as a standalone binary." \
  --enable-discussions \
  --add-topic mcp,mcp-server,model-context-protocol,postgresql,postgres,csharp,dotnet,npgsql,dotnet-tool,llm,ai-tools,ai-agents,database,sql,database-tools,dba,query-optimization,hypopg,pg-stat-statements,postgresql-tool
gh repo view codegiveness/postgresql-sharp-mcp --json description,homepageUrl,repositoryTopics,hasDiscussionsEnabled
```

- The description and topics are what GitHub search and topic pages match. Keep them true of the current release; GitHub allows at most 20 topics.
- The homepage field stays empty: the README is the documentation, and the npm and NuGet pages are linked from its badges.
- Discussions host questions (the issue chooser links to **Q&A**) and maintainer announcements. GitHub has no API for discussion categories or the social preview image; manage them under **Discussions → Categories** and **Settings → General → Social preview**. The uploaded social preview is [docs/assets/social-preview.png](assets/social-preview.png) (1280×640), which the README also shows as its banner; upload it again after changing it.

### Not recommended now

- **Required approvals ≥ 1 or required code-owner review:** GitHub forbids approving your own pull request, so a solo maintainer could never merge. Revisit if a second maintainer joins. CODEOWNERS is in place for that day.
- **Auto-merge:** conflicts with the rule that every merge, including Dependabot's, is a deliberate maintainer action.
- **Immutable releases:** the release tool creates a published release and uploads its assets afterwards; a re-run uploads only assets that are still missing and fails if an existing asset differs. With immutable releases on, uploads after publication are rejected. Enable it only after the tool creates a draft, uploads and then publishes.

### Check current settings

```bash
gh api repos/codegiveness/postgresql-sharp-mcp --jq '{allow_squash_merge, allow_merge_commit, allow_rebase_merge, delete_branch_on_merge, allow_update_branch, squash_merge_commit_title, squash_merge_commit_message}'
gh api repos/codegiveness/postgresql-sharp-mcp/rulesets --jq '.[] | {id, name, target, enforcement}'
gh api repos/codegiveness/postgresql-sharp-mcp/rules/branches/main --jq '.[] | {type, ruleset_id}'
```

To undo a ruleset: `gh api -X DELETE repos/codegiveness/postgresql-sharp-mcp/rulesets/<id>`.
