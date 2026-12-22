<p align="center">
  <img src="ui/apps/local/public/orkka-logo-full.svg" alt="Orkka" height="88">
</p>

<p align="center">
  <b>Your Jira, Azure DevOps and GitHub Projects tickets, worked by an AI dev team on your own machine.</b><br>
  You keep your git credentials, your AI subscription and your code. Orkka provides the board, the pipeline and the guardrails.
</p>

<p align="center">
  <a href="https://github.com/ruanpelissoli/orkka/actions/workflows/ci.yml"><img src="https://github.com/ruanpelissoli/orkka/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <img src="https://img.shields.io/badge/runs-127.0.0.1%20only-2ea44f" alt="Runs on 127.0.0.1 only">
  <img src="https://img.shields.io/badge/account-none-lightgrey" alt="No account">
</p>

<p align="center">
  <a href="#-the-60-second-tour">Tour</a> ·
  <a href="#-how-it-works">How it works</a> ·
  <a href="#-quick-start">Quick start</a> ·
  <a href="#-security-model">Security</a> ·
  <a href="#-reference">Reference</a>
</p>

---

## Why Orkka?

If you work several jobs or clients at once, each has its own tracker, repositories and rules.
Orkka points a persistent, named AI team (**PM, developers, QA and a reviewer**) at the tickets assigned to you,
and runs the whole loop on your laptop:

> ticket assigned to you → plan → you approve → code → tests → review → **pull request on your forge** → optional status update to *Code Review*

| | |
|---|---|
| 🏠 **Local-only** | One process on `127.0.0.1`. No account, no server and no telemetry. Data lives in `~/.orkka`. |
| 🔑 **Your credentials** | Git pushes with *your* sign-in, and PRs open with *your* `gh` / `az` / `glab`. Tracker tokens stay in your OS keychain. |
| 🤖 **Your AI subscription** | Claude Code, Codex (ChatGPT) or Copilot CLI, on any sign-in type: a personal or team plan, an API key, Bedrock, Vertex, Azure OpenAI or a company gateway. Pick one per workspace in *Settings → Workspace*: a company Copilot plan puts every agent on Copilot Auto. |
| 🧭 **Your workflow** | Statuses are configurable per project. Pick which tracker statuses to take tickets from, and which status each step moves them to. |
| 🧑‍💼 **One workspace per job** | Projects, tracker connections and AI sign-ins are kept apart per employer. |
| 🛡️ **Guardrails** | Agents can't push, read your keys, reach other hosts or leave their task folder. These limits are enforced on your machine. |
| 📦 **Nothing installed** | `git clone` and `./orkka start`. No installer and no PATH changes. Uninstalling means deleting two folders. |

---

## 🎬 The 60-second tour

### 1. Point Orkka at a folder

Create a project from **one folder on your machine**. You can pick a plain folder, a Git repository, or a folder containing several projects.
Orkka finds Git repositories automatically. Check any plain folders you also want to include.
- A plain folder stays Git-free. Orkka keeps snapshots and task history in its local cache and applies finished changes to your files. Overlapping edits can block a merge.
- A repository with an `origin` gets a pull request on your forge.
- A Git repository without an `origin` gets work squash-merged locally.

### 2. Connect your tracker

Add a Jira Cloud, Azure DevOps or GitHub Projects connection. The token goes straight into your OS secret store and never into Orkka's database.
For GitHub you can skip the token entirely and use your own `gh` login (github.com, or your GHE.com host for Enterprise Managed Users): Orkka asks `gh` for it at each call and stores nothing.
Choose the statuses to **pick up** from, such as *To Do* or *Reopened*. New ticket sources leave **Ticket status sync** off. Turning it on lets you choose which steps move the ticket. Existing sources keep their saved settings.

Under **Workflow options**, enter alternative status names separated by a vertical bar, such as `Active | In Progress`. Jira can require a transition through another status. Enter only approved intermediate destinations in **Allowed intermediate statuses**, separated by commas. Each intermediate move changes the real ticket and can trigger notifications. Orkka prefers a direct transition and stops if no configured path is available. If a move fails repeatedly, check the reason on the task, correct the mapping and save it to retry.

A new project walks you through this in a short **guided setup**: folder and repositories (branches, pull request or local folder, the commands agents run — with the exact `./orkka commands approve` for any your machine would refuse), a machine check (runner, AI CLI, git identity, repository access, `gh`/`az`), the ticket source with a **dry run** listing exactly which tickets would be pulled (and which become Stories), and the team's models.
**Nothing is pulled from your tracker until you press Start.** Leave mid-way and the board offers "Finish setup".

#### Adding a model

Open **Settings → Machine → Custom models** or click **Add model** on the **Team** page. Choose Claude, Codex, Gemini, Grok, Copilot, OpenCode or Ollama. Paste the exact ID your CLI accepts and click **Add model**. For example, use `claude-opus-5-5` for Claude, `qwen3-coder:30b` for Ollama or `provider/model` for OpenCode.

Orkka saves the ID in local SQLite for all workspaces. You can select it immediately for an agent or a task. Adding a model makes no provider request, so check that your CLI and account support it. Removing a manual entry leaves existing assignments unchanged.

#### Choosing a base branch for each repository

Open **Repositories → Manage** and choose **Base branch** beside each repository.
For example, the API can use `main`, the database `master`, and the frontend
`staging`. Each task starts from its repository’s base and opens its pull request
against that branch. This setting applies to new workspaces. Work already underway
keeps its target, including later subtasks on a shared story branch in that repository.

#### Running the project locally

Open the Run panel and use **Detect** if there are no saved targets. Select the services
you need and press **Run**. Review new commands with `./orkka commands` and approve
only the commands you expect.

SQLite stores the run settings. When you explicitly start selected targets, Orkka records
that selection in `~/.orkka/data/play/<project-id>/orkka.json`. Editing this snapshot
cannot change or approve commands. Project setup, detection, automatic starts and
agent tasks do not create it. If the data folder is in a Git checkout, Orkka skips the file.

Older repository copies of `orkka.json` are ignored. If your run targets came from one,
use Detect again and review the result. Configure any setup, check or build commands
you still need under **Repositories → Manage → Workspace settings**.

#### Naming pull request branches

In **Project Settings → General → Pull request branch names**, choose **Automatic** for
`feature/COMPLIANCE-1234-add-new-field`. Bug fixes use `hotfix`, other work uses `feature`.
A ticket label or task tag of `breaking`, `hotfix` or `feature` overrides that choice in
that order. You can also force one prefix for the whole project. Uncheck **Include a short
description from the title** to get `feature/COMPLIANCE-1234`.

All repositories on the same ticket use its original key and title. Azure DevOps work
items use their number, GitHub issues keep the owner and repository in the key
(`acme/web#19` becomes `acme-web-19`), and local tasks use the Orkka project key and
task number. Stories share the parent branch. Resets and follow-ups keep their unique
suffixes to avoid reusing earlier work. Existing branches and PR targets stay unchanged.
**Use existing defaults** restores the ticket source template and local naming.

#### Recovering a rejected branch name

Changing the project default leaves existing task branches alone. For a blocked task
or a pending question, open the task on the machine that holds its checkout. Under
**Task branch**, choose **Change branch** and enter the full new name, for example
`feature/COMPLIANCE-1234-add-new-field`. Choose **Switch branch** before answering
the question or re-queuing the task.

Orkka checks that the work is committed and neither branch exists on `origin`.
It uses an existing local branch only if it points to the same commit, or creates one
at that commit. The previous branch stays local. Switching leaves the task paused.
It does not push or change the PR target. Shared story branches and tasks with a PR
are excluded. No task reset or change to repository rules is needed.

#### Assigning one ticket across repositories

In **Team**, open an agent, choose **Configure → Repositories**, check the repositories and save. For example, a ticket that changes invoice search can span all four repositories.

| Repository | Agent | What the next agent needs |
| --- | --- | --- |
| Database scripts | Sage (DBA) | Tables, stored procedure signatures and result columns |
| Application API | Atlas (Backend) | Request and response shapes, routes and errors |
| Web client | Pixel (Frontend) | Screens, integration routes and configuration keys |
| Infrastructure | Forge (DevOps) | Build artifacts, service ports and rollout dependencies |

Select the affected repositories on the task or in the ticket routing rules. Team links determine who works on each part. Linking Sage or Forge gives that specialist automatic priority on the selected repositories. For a mixed repository, leave the specialist unlinked and assign individual tasks manually. A manual assignment takes precedence. Sage and Forge are instructed to prepare changes in Git and leave database execution and deployment to you.

Each part runs in its own worktree with the agent’s model unless the task overrides it. At the start of a phase, agents receive a snapshot of the original request, sibling assignments and progress, the shared agreement and available interface summaries. Summaries depend on the runner reading the diff. Private chats and live edits stay separate. When a consumer needs another repository’s change, make the consumer depend on the task that defines it. A manual addition or fallback split queues the repositories in order.

#### Choosing a reasoning level

Open a team member on the **Team** page. Under the model, **Reasoning level** lists the levels that model offers through its CLI, for example Low to Max on Claude Opus 5.5 or Low to Ultra on GPT-5.6 Sol. **Default** keeps whatever your own CLI is set to. Models with no levels Orkka knows of, such as Claude Haiku 4.5 or Copilot Auto, show none.

### 3. Tickets become tasks

Every ticket assigned to you in a pickup status lands on the board.

**Ticket context.** Orkka imports the description, available acceptance criteria and reproduction steps, and up to 30 recent comments per fetch. New comments reach the next agent turn. Prompts have size limits. Eligible Jira and Azure DevOps attachments are cached on the runner and copied into `.orkka/context/attachments/` for the agent. The limits are 25 MiB per file and 100 MiB per ticket. Videos, archives, executables and failed downloads stay listed. GitHub Projects preserves issue and comment Markdown. Attach linked images directly to the Orkka task when needed. Image inspection depends on the selected CLI and model.

**Multiple repositories.** When a ticket spans repositories, each repository gets a task. They share ticket feedback and files. If the planner misses a repository or fails, Orkka queues the selected repositories in order. Each waits for the previous task to complete. The ticket reaches the published or merged step only when the whole group does. To recover an existing single-repository task, open the submitted task and use **Add repositories** before it merges. The current repository runs first, followed by your selections in order.

**Time logging.** In project settings, open **Ticket source** and enable **Time logging**. It starts off and works independently of status sync. The default suggestion is 120 minutes with a 480-minute daily limit. After a pull request opens, choose **Log time** on the task, enter the actual work date, start time and minutes, then review and confirm. A ticket spanning repositories shares one entry. Returned tickets get no new suggestion.

For Jira, use your Jira time zone. Orkka checks your existing time on that ticket and your total across projects on that Jira site. It skips a ticket with any worklog by you and blocks entries above the limit. It never picks a different date. Confirmation posts one worklog under your account with automatic remaining-estimate adjustment and no comment. If the result is unclear, use **Check Jira without posting**. For Azure DevOps and GitHub Projects, entries stay in Orkka’s local SQLite database and share a separate daily total. The task shows the result.

**Returned tickets.** In the ticket source, set **Follow up after these statuses** to the exact completed names, for example `Done | Closed`. Leave it empty to disable follow-ups. Orkka must have observed one of those statuses. After all repositories have merged or landed locally, returning the ticket to a pickup status assigned to you creates a fresh task with the latest feedback. It uses the original repositories and your current pickup rules. With auto-start off, the follow-up waits in Drafting. The original delivery stays intact. This rule excludes shared stories, pinned imports, archived work and open pull requests.

Orkka opens on the **workspace board**: every task of the workspace (one per job) across all its projects, with a filter to narrow it to one project.
A **Story** with sub-tasks (on GitHub: an issue with sub-issues) becomes one shared branch with one pull request, and its sub-tasks are worked in tracker order.

<p align="center"><img src="docs/images/board.png" alt="The board: a two-sub-task Story finished, with time, token and failure-rate stats per lane" width="860"></p>

### 4. Watch the team work, and step in when you want

Each task shows its plan, its code changes and its full history:
- **approve the plan**, or send it back;
- answer the agent's questions;
- review the diff.

For a Story, every sub-task is reviewed on **its own change only**, even on the shared branch.

<p align="center"><img src="docs/images/story-task.png" alt="A Story sub-task: acceptance criteria, the Story panel with both sub-tasks landed, the shared branch and its pull request marked Ready for review" width="860"></p>

### 5. Discuss before (or after) it runs

In **Discuss**, pick an agent and chat about the ticket, repository or plan. The conversation stays separate until you apply a reply or a summary. The action answers a pending question, requests plan changes during approval, or posts context for the next turn. It applies to that task only. A chat message alone does not restart a completed task.

<p align="center"><img src="docs/images/discuss.png" alt="The Discuss tab: the reviewer agent asks which repository to look at, with clickable answers" width="860"></p>

### 6. The pull request is yours

When review passes, Orkka pushes the branch and opens the PR **with your own forge CLI**, and, if status sync is enabled, moves the ticket to the status you mapped.
Your team reviews and merges it like any other PR. Orkka never merges on your forge.

---

## 🧩 How it works

```mermaid
flowchart LR
    subgraph you["Your machine"]
        direction LR
        browser["Browser<br/>127.0.0.1:6750"]
        subgraph orkka["One process: dotnet orkka.dll"]
            host["Host<br/>API · board · pipeline<br/>SQLite ~/.orkka"]
            runner["Runner<br/>git · AI CLIs · guards"]
        end
        cli["Your AI CLI<br/>claude / codex / copilot"]
        repos[("Your repos<br/>task clones in ~/.orkka/repos")]
    end
    tracker["Jira / Azure DevOps / GitHub Projects"]
    forge["GitHub / Azure Repos / GitLab"]

    browser <--> host
    host <-- "loopback" --> runner
    runner --> cli
    cli --> repos
    runner -- "your token<br/>(OS keychain)" --> tracker
    runner -- "your git + gh/az/glab" --> forge
```

- **The host** holds the board, the pipeline and the database, which is one SQLite file.
- **The runner** does everything that touches your machine: git, the AI CLIs, the tracker calls and the guards. It talks to the host over loopback, using the same protocol as a runner on a second machine.
- **The pipeline:** PM refines → developer plans → **you approve** → developer codes → *your* check command (lint, typecheck, tests) gates the result → QA → reviewer → pull request. Any step can ask you a question, and tasks can move backwards.
- **The extras:**
  - project **memory** that agents recall by relevance;
  - per-project **skills**;
  - **autopilot** windows and per-task **spend limits**;
  - an **MCP server** for Claude Code or Cursor;
  - a **Run** button that starts your app locally.

---

## Windows on a managed laptop

Use an approved clone of Orkka in its own directory alongside your work repositories. You can use your company's mirror. Check the prerequisites below and review [the security datasheet](SECURITY-REVIEW.md) with IT.

```powershell
cd C:\Projects\orkka
.\orkka.cmd start
```

There is no `init` step, global package install, admin step, Docker requirement or persistent environment setup. The first build restores npm and NuGet dependencies using your configured sources. Subsequent starts reuse build outputs. Keep the terminal open and press Ctrl+C to stop. The default address is http://127.0.0.1:6750.

Docker and Podman are disabled by default. Orkka skips Docker detection and rejects direct container commands. If your project requires containers and they are approved on this machine, use `.\orkka.cmd start --with-docker` for that session. The next plain start disables them again. Existing scripts using `--no-docker` still work.

1. Choose **New project** and point it at your work folder. Review the repository, target branch and setup, check and build commands. Use native commands. If a project requires a container, ask the project maintainers for an approved native workflow.
2. In **Settings → Trackers**, connect **Jira Cloud** with your site, work email and an approved API token. Select that connection as the project's ticket source. Start with tickets assigned to you and leave automatic pickup and status changes off while testing.
3. Select your approved AI CLI and review its account and data policy. In the pickup preview, use **Try one ticket** for a routed ticket. This asks the provider for a plan and stops before implementation. The trial does not update Jira.
4. Review the preview before enabling continuous pickup. In the project's pipeline settings, use **Ticket automation** for rules and limits. With auto-start on, the first exact match wins. With rules present, unmatched tickets wait for manual start. **Plan for approval** requires a person before development and publication. **Work to PR** lets agent review authorize publication. Remote merging stays with the team.
5. Follow active work on **Board**, resolve decisions in **Inbox**, and check external reviews in **Pull requests**. The foreground app must be running to poll. A published PR keeps dependent work waiting until a confirmed merge.

`%USERPROFILE%\.orkka\data\orkka.db` is the local SQLite database. Treat it, the logs, and task folders as company data. Tracker tokens use the OS credential store by default on Windows. Jira, the forge and networked AI services require network access and may receive ticket or repository content. Approve those integrations separately.

## 🚀 Quick start

You need:

| | Why |
|---|---|
| [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (10.0.300+) | builds and runs Orkka |
| [Node.js](https://nodejs.org/) with npm | Use Node 24+ to build the UI. The pinned packages also support Node 20 from 20.19 and Node 22 from 22.13. |
| [git](https://git-scm.com/downloads) | your repositories, with your own sign-in |
| An AI CLI, signed in | Claude Code (`claude` → `/login`), Codex (`codex login`) or Copilot CLI (`copilot` → `/login`) |
| *Optional:* `gh` / `az` / `glab` | to open pull requests on your forge; `gh` (with the `project` scope) also lets a GitHub Projects connection use your login instead of a token |

```sh
git clone https://github.com/ruanpelissoli/orkka.git
cd orkka
./orkka start          # Windows: .\orkka.cmd start
```

The first start installs the UI's npm packages with dependency scripts disabled, builds everything, and opens <http://127.0.0.1:6750> with a one-time sign-in link.
Later starts rebuild only what changed. Orkka runs in the foreground, and **Ctrl+C stops it.**
Then click **New project**, pick a folder, and follow the setup to Start.

| Command | What it does |
|---|---|
| `./orkka start [--port N] [--no-browser]` | Build and run Orkka (default port 6750) |
| `./orkka open [--print]` | Sign a browser in again with a fresh one-time link; `--print` only prints it |
| `./orkka status` / `./orkka stop` | Is it healthy? / stop it from another terminal |
| `./orkka tracker add jira …` / `ado …` / `github …` | Connect a tracker from the terminal (you can also use Settings → Trackers) |
| `./orkka workspace …` | Jobs on this machine, plus per-job git identity and AI sign-in |
| `./orkka commands …` | Approve the repository commands (setup, check) that agents may run |
| `./orkka doctor` | Diagnose an AI CLI that shows as "not ready" |
| `./orkka help` | Everything else |

**Update:** `git pull && ./orkka start`. **Uninstall:** see [below](#uninstall).

---

## 🛡️ Security model

Orkka was built to pass a corporate security review. The short version:

- **Run from the clone.** Orkka does not register a service, change your persistent PATH or edit your global Git configuration. Build tools use their normal caches and the runner filters secrets in its own process.
- **One listener**, on `127.0.0.1` only. Browser sessions come from one-time launch codes. The host allowlist, CSRF and origin checks are always on.
- **No credentials held.** Orkka stores no git, forge, tracker or AI credential. Tracker tokens live in the OS keychain, and the runner's own token expires and rotates.
- **Agents are fenced in on your machine:**
  - they can't push, read keys or sign-ins, open dotenv files outside the task, call other hosts, or run cloud CLIs;
  - their environment is scrubbed of secrets;
  - repository commands run only when the repository declares them or you approve them.
- **Your code stays put.** Diffs are read live from your machine, and the database keeps file paths and line counts only.
- **Supply chain:** NuGet and npm packages are pinned by lock files, and you build from source you can read.

📄 [SECURITY-REVIEW.md](SECURITY-REVIEW.md) is the datasheet for security reviewers. The agent guards are detailed in [.claude/docs/SECURITY.md](.claude/docs/SECURITY.md).

---

## 📚 Reference

<details>
<summary><b>Your data</b>: what lives where</summary>

Everything Orkka keeps is in `~/.orkka` (`%USERPROFILE%\.orkka` on Windows), or in the folder `ORKKA_HOME` names:

| Path | What |
|---|---|
| `data/orkka.db` | The database (SQLite): tickets' text, tasks, plans, agent messages, settings. Messages and plans may include code snippets. Keep this file private |
| `data/blobs/`, `data/sessions.json` | Attachments; hashes of browser sessions |
| `repos/` | The git clones your agents work in (a mirror + one clone per task) |
| `workspaces/<name>/` | One folder per job: runner profile, tracker settings, cached ticket attachments |
| `logs/orkka.log` | The log (rotated at 20 MB) |
| `run/` | The running instance's lock and port |
| `data/play/<project-id>/orkka.json` | Targets selected the last time you pressed Run |
| `runner.env`, `command-approvals.json` | Optional settings you write; repository commands you approved |

Secrets live in your OS secret store (Windows Credential Manager, macOS Keychain, Linux Secret Service) under names starting with `orkka/`:
- Orkka's own install secret and encryption key;
- runner tokens;
- tracker tokens (a GitHub connection that uses your `gh` login has none: `gh` keeps its own).

</details>

<details>
<summary id="uninstall"><b>Uninstall</b></summary>

Orkka installed nothing, so there is nothing to uninstall:

1. `./orkka stop` (or Ctrl+C in its terminal).
2. Delete this folder.
3. Delete `~/.orkka` (or your `ORKKA_HOME`). It holds your database, clones and logs.
4. Optional: delete the `orkka/…` entries from your OS secret store:
   - Windows: Credential Manager → Windows Credentials;
   - macOS: Keychain Access, search "orkka";
   - Linux: `secret-tool search service orkka`.

Git repositories linked individually get task folders next to them (`<repo>-worktrees/`). Delete those too if any are left.

</details>

<details>
<summary><b>Troubleshooting</b></summary>

| Symptom | What to do |
|---|---|
| "Your .NET SDK does not match global.json" | Install a .NET 10 SDK of the 10.0.300 band or newer |
| "Port 6750 … is in use by another program" | `./orkka start --port 6760` (any free port) |
| "Orkka is already running" | `./orkka open` to sign a browser in, or `./orkka stop` |
| The browser says "Open Orkka from your terminal" | That browser has no session: `./orkka open` |
| "The UI isn't built" | Run `./orkka start` or run `npm ci --ignore-scripts && npm run build` in `ui/` |
| The build fails while Orkka runs (files in use) | `./orkka stop` first, then `./orkka start` |
| cmd asks "Terminate batch job (Y/N)?" after Ctrl+C | That's cmd's own question. Orkka has already stopped, so either answer is fine |
| An AI CLI shows "not ready" on the Machine page | `./orkka doctor` traces one run through the runner's spawn path |
| Anything else | `~/.orkka/logs/orkka.log`; `./orkka start --debug` for detailed logs |

Upgrading from the old `orkka-local` installer? `./orkka doctor` lists what it left behind and how to remove it by hand: a PATH entry, shell lines, `~/.orkka/bin` and `~/.orkka/app`.

</details>

<details>
<summary><b>Repository layout</b></summary>

| Path | What |
|---|---|
| `orkka`, `orkka.cmd` | The launcher scripts (readable, ~50 lines each): check the SDK and Node, build the UI if stale, build, run |
| `src/` | The .NET backend. `src/Orkka` is the entry point; `src/Orkka.Local` is the host; `src/Orkka.LocalRunner` is the runner |
| `tests/` | Unit and integration tests (SQLite, no Docker) |
| `ui/` | The web UI: a Vite + React single-page app built to static files |
| `e2e/` | End-to-end tests: a sandboxed Orkka, a fake Jira/ADO/GitHub, a stub `gh`, local git remotes |
| `.claude/` | Project documentation; start with [`.claude/CLAUDE.md`](.claude/CLAUDE.md) |

</details>

<details>
<summary><b>Development</b></summary>

```sh
dotnet build Orkka.slnx
dotnet test tests/Orkka.Tests
dotnet test tests/Orkka.IntegrationTests
cd ui && npm ci --ignore-scripts && npx eslint -c eslint.config.mjs . && cd apps/local && npx tsc --noEmit && npx vitest run
cd e2e && npm ci && npm run test:offline
```

See [e2e/README.md](e2e/README.md) for the sandboxed end-to-end suites.

</details>
