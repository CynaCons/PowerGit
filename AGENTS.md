# Agent Instructions

These instructions are the shared source for every coding agent on PowerGit.
Codex and Copilot load `AGENTS.md` from the repo root. Claude loads
`CLAUDE.md`, which is a shim that points here — do not duplicate guidance.

You are working on **PowerGit**: a GPL-3.0 fork of Git Extensions. New UI is
React inside Tauri. Git Extensions is the behavioural reference, not shared
code: the engine is a small C# `net10.0` host around the git CLI
(`PowerGit.Engine` sidecar), and the lane layout is a TypeScript
reimplementation of GE's `RevisionGraph` verified by golden fixtures
(`tools/ge-parity/`). Read [PRD.md](PRD.md) before inventing product behaviour.

**UI work: read the [Power tools app template](https://github.com/CynaCons/PowerScroll/blob/main/docs/APP.md) first.** It is the one
shared spec for every Power tools app (shipping form, update flow, header and
logo, Settings, toolbars, panels, theme, agent bridge, MCP parity) and lists
where this app still differs. Update its lines for this app when you change them.

## Project shape

```
frontend/                # React + Vite + MUI UI (src/), Playwright suites (tests/)
frontend/src-tauri/      # Tauri shell: spawns the engine sidecar, hands it url+token
src/engine/              # headless C# git host, net10.0, no WinForms (+ xunit tests)
website/                 # GitHub Pages showcase + live demo build
docker/ubuntu-check/     # Linux (WebKitGTK) harness, run via scripts/ubuntu-check.ps1
scripts/                 # sidecar build, Windows packaging, Linux check
docs/srs/                # ASPICE-style requirements (what)
docs/agents/             # agent memories and context (living)
powerspawn/              # PowerSpawn MCP + nested powerplan (submodule)
.claude/skills/ .opencode/skills/  # release skill (kept identical)
PLAN.md                  # operational plan — powerplan is the only writer
PRD.md                   # product requirements
```

## Branches

- `powergit` (default) is the product. It carries none of the upstream tree.
- `master` is the untouched Git Extensions mirror at the upstream pin. It is
  an ancestor of `powergit` (connected with an "ours" merge in v0.13.1) so
  diffs and PRs between the two work; never merge it forward for content.
- The behavioural reference (`GitCommands`, `GitUI`, the `Graph/` lane model)
  is read from a sibling worktree, not from this checkout:

  ```bash
  git worktree add ../gitextensions-ref master
  ```

  Read it, cite it, port from it deliberately. Never copy GE files into this
  branch and never add features to the WinForms app.

## Commands

PowerGit UI and engine (dev on Windows). Prefer the user-local .NET 10 SDK
(`%LOCALAPPDATA%\Microsoft\dotnet`) if `dotnet --list-sdks` is empty.

```bash
# engine
dotnet test src/engine/PowerGit.Engine.sln
dotnet run --project src/engine/PowerGit.Engine --urls http://127.0.0.1:7733

# UI (from frontend/)
npm run dev               # Vite http://127.0.0.1:1420
npm run dev:all           # engine + Vite
npm run test:unit         # graph layout + 10k perf
npm run test:e2e          # headless Playwright assertions (default proof)
npm run test:resolution   # layout at 5 viewports up to 4K fullscreen
npm run test:live         # probe the deployed Pages site renders + demo draws
npm run test:perf         # heavy-repo perf budgets (50k commits, 2500 refs; builds the fixture on first run)
npm run test:visual       # pixel diffs — only when the owner asks
npm run test:demo         # slow headed owner walkthrough — only when asked
npm run tauri dev         # native window (needs engine running for health)
```

`test:e2e:debug` exists for headed debugging while writing a test.

## How we verify (token budget)

Proof is **what the owner sees**, asserted by a test. Testing is local and
scoped to the change (owner 2026-10-14: "we don't have to rerun the full test
suite on every release … run an impact analysis of what we have changed and
what features are impacted, and run partial tests to cover the changes").
GitHub Actions does not test on push: `ci.yml` (every suite, Windows + Linux)
runs only when started by hand; `release.yml` builds, checks the AppImage in
the Ubuntu matrix and publishes on a tag; `pages.yml` deploys the site.

Impact analysis, before closing an iteration and before every release:
`git diff --stat <last tag>..HEAD`, then map each changed area to its
features and specs. Always run the engine suite (`dotnet test`, ~2 min) and
`npm run test:unit` + `npm run lint` (~1 min) in full; run the e2e specs of
the touched features plus `tests/e2e/shell.spec.ts`; run the visual subset
when CSS, tokens or graph drawing changed. Write what ran into the plan's
gate task. The full e2e suite (~45 min here) only when a change is wide
(the shell, the session, the engine client) or the owner asks.

- Run `npm run test:e2e` **once** after a UI change. If it fails, do not run it again. Read the first error, fix, then run once.
- Where layers compose (the graph canvas under the DOM rows, dialogs over
  the grid, zoomed `#root`), a DOM assertion cannot see the result. Sample
  the composited pixels instead: `tests/e2e/selected-row-graph.spec.ts` is
  the pattern (screenshot a clip, decode it in-page, count colours). A
  class or computed-style assertion on such a surface is not proof.
- After touching CSS, tokens, `graph/draw.ts`, or layout, run the visual
  subset for that area: `npm run test:visual -- --grep @grid` (`@bottom`,
  `@dialogs`, `@themes`; `tests/visual/visual.spec.ts`). Baselines are per
  platform; seed or refresh them with `npm run test:visual:update` and
  look at the diff images before accepting. Never run the whole suite on CI.
- Look at it: before closing UI work, capture the running window
  (`scripts/capture-window.ps1`, Windows dev/packaged app) or the states in
  docs/agents/memories/visual-walkthrough.md, and have a reviewer with vision
  check them against that list. One screenshot per state is enough; do not
  paste the whole session into the chat.
- Do **not** call Chrome DevTools `take_screenshot` / `take_snapshot` for
  routine debugging. Those images re-enter the chat and dominate the context
  window; use the capture script and the visual subset instead.
- Owner design demo is `npm run test:demo`. Parked until asked.
- If the page is blank, read the browser console or Vite log first. Restart Vite on HMR/`ReferenceError`. Do not screenshot a white page.
- Never `list_dir` `frontend/` — it walks `node_modules` and `src-tauri/target`. Use `frontend/src`.
- Keep specs quiet once green: no `console.log`, no `page.pause`, no `waitForTimeout` in e2e. Use `test:e2e:debug` only while writing a test.
- E2e is configured `retries: 0`, `maxFailures: 1`, traces/screenshots/video off. Do not turn those back on to “be thorough”.

Upstream WinForms Git Extensions (reference only, see Branches):

```bash
dotnet build ../gitextensions-ref/GitExtensions.slnx
```

## Powerplan and PowerSpawn

- **powerplan** is the only sanctioned writer of `PLAN.md`. Direct edits are a
  process violation except when powerplan is not yet runnable (bootstrap).
- Every mutation tool takes optional `plan_path`; default is the nearest PLAN.md.
- **A task is one or two lines** (owner, 2026-09-22): what it is, then `Done
  <sha>` with the number that proves it. Design detail belongs in the
  iteration goal, in `docs/`, or in the commit message — never in the task.
  Backlog entries too: powerplan cannot edit or remove one afterwards.
- Optional `agent` tag on mutations: `[agent: <id>]`.
- **PowerSpawn** is how the coordinator launches workers (`spawn_claude`,
  `spawn_codex`, `spawn_copilot`, `spawn_grok`, …).
- Register both MCP servers (see `.mcp.json`). They do not merge into one server.

## Who owns which files

| File | Owner |
|---|---|
| `PLAN.md` | Coordinator via powerplan |
| `PRD.md`, `docs/srs/*` | Coordinator (or a task that explicitly says so) |
| `AGENTS.md`, `CLAUDE.md` | Coordinator; workers may append a memory under `docs/agents/` |
| Product code | Workers, scoped to the task |

Workers **must not**:

- Edit `PLAN.md`, `PRD.md`, or SRS files unless the task says so.
- Commit, push, or rewrite git history.
- Edit anything under `../gitextensions-ref` (the reference is read-only).
- Shell out to `git` from React. All git I/O goes through the C# engine.

## Recursive improvement (memories)

Agents get smarter across sessions by writing markdown, not by hoping the
context window remembers.

1. **Read** `docs/agents/README.md` and any file in `docs/agents/memories/` or
   `docs/agents/context/` that matches the task (graph, engine, sidecar, …).
2. **Use** that context. Do not rediscover the `net10.0-windows` trap from
   scratch every time.
3. **Write** a short memory when you learn something durable: a landmine, a
   mapping from Git Extensions type → new module, a Linux git quirk, a layout
   measurement. One fact per heading. No essays.
4. **Correct** a memory that is wrong. Stale memories are worse than none.

Naming: `docs/agents/memories/<topic>.md`, `docs/agents/context/<feature>.md`.
Do not put secrets there.

## Engineering rules

- GPL-3.0: this is a combined work with Git Extensions. No proprietary
  relicensing. New files belong in this tree under the same license.
- Match Git Extensions behaviour unless an SRS says otherwise. The graph is
  the product; a pretty-but-wrong lane layout is a defect. Parity is proven,
  not assumed: `frontend/src/graph/layout.ge-parity.test.ts` replays GE's own
  `RevisionGraph` snapshots; divergences live in its `KNOWN_DIVERGENCES` map
  with a reason each. Do not port GE code by copying files (see Branches).
- Engine target is `net10.0` (Linux-capable). Do not take a dependency that
  forces `net10.0-windows` or `UseWindowsForms` into the sidecar.
- UI is React + TypeScript. No WinForms in the new frontend.
- Evidence or it didn't happen: before calling work complete, run the relevant
  smoke (engine test, `npm run tauri dev` / `npm run dev`) and
  put the proof in the worker report.
- Owner reports are symptom-first. When the owner reports a defect, the first
  commit is a failing test that reproduces the owner's sentence, quoted
  verbatim in the test, on the platform it was reported from, asserting what
  the owner sees (pixels where layers compose, timing measured in-page for
  "feels laggy"). Only then fix. Do not rewrite the report into a diagnosis
  and test the diagnosis: "commits disappear when selected" was tested for
  three iterations as "author-highlight class absent" while the selected
  commit's graph node stayed hidden under the row background (v0.12.1 to
  v0.13.13, found 2026-09-05 by looking at the window).
- Owner reports are closed by the owner. A PLAN.md task derived from an owner
  report is never ticked by an agent: when the fix and its symptom test are
  in, update the task text with "fixed <sha>, awaiting owner verification"
  (`powerplan update_task`) and leave the box open. The owner ticks it after
  seeing the fix; the iteration stays open until then.
- Keep diffs small. Do not reformat files you are not changing.

## Reporting

Return a coordinator-usable report: what changed (paths), how it was verified,
what is still open, which memory files you added or updated.

## Additions since v0.4 (current reality)

- website/ — React showcase site deployed to GitHub Pages (workflow:
  .github/workflows/pages.yml). The live demo at /PowerGit/demo/ is the
  real frontend built with a /PowerGit/demo/ Vite base and `VITE_DEMO=1`.
  Sample data is only ever shown in explicit demo mode (`VITE_DEMO=1` or
  `?demo=1`, v0.13.12); an unreachable engine shows the recovery states.
- Screenshots: canonical location is website/public/assets/. Regenerate with
  `node frontend/scripts/capture-showcase.mjs` (needs a live engine).
  Do not write screenshots anywhere else.
- Packaging & release: see the `release` skill (.opencode/skills/release/
  and .claude/skills/release/). Key scripts: scripts/build-engine-sidecar.ps1|.sh,
  scripts/package-windows.ps1, tag-triggered .github/workflows/release.yml.
- Engine URL is overridable with VITE_ENGINE_URL for dev/demo setups
  (default http://127.0.0.1:7733).
- Engine auth (v0.13.0): every request needs `Authorization: Bearer <token>`.
  Dev shares `frontend/.engine-token` between engine.ps1 and Vite; specs and
  scripts import `tests/engine.ts`. A bare `dotnet run` must get
  `POWERGIT_ENGINE_TOKEN`. See docs/agents/memories/engine-token.md.
- Linux smoke check: pwsh scripts/ubuntu-check.ps1 (requires Docker Desktop).
- Engine sessions (v0.13.6): every repo route is `/repos/{id}/...`; a colliding
  mutation answers 409. See docs/agents/memories/engine-sessions.md.
- Engine client (v0.13.12): `frontend/src/engine/` — immutable
  `EngineClient` per `{baseUrl, token, repoId}`, `useEngine()` in components,
  `?repo=<id>` pins a window. Session phases are one state machine
  (`src/session/state.ts`); see docs/agents/memories/frontend-session-state.md.
- Every git child runs through `GitProcess` (v0.13.10): concurrent pipe
  draining, timeout armed up front, tree kill, stdout cap. Read routes pass
  `HttpContext.RequestAborted`; the UI aborts superseded requests. See
  docs/agents/memories/engine-process-runner.md.
- AppImage/Linux: supported Ubuntu 22.04/24.04/26.04, guarded by
  `docker/appimage-check/run-matrix.sh` in release.yml; see
  docs/agents/memories/appimage-compat-matrix.md.
- Review files and the agent bridge (v0.19.0 → v0.20.1): the owner's line
  marks and comments live at `<repo>/.powergit/reviews/<key>.json`, an
  agent's review session at `.powergit/agent-reviews/<id>.json` (the id is
  the session's review key), both excluded through `.git/info/exclude`;
  the engine hosts an MCP server on a private per-user pipe and
  `powergit mcp` is the stdio shim agents launch. docs/agents/mcp-agent-review.md,
  docs/agents/memories/agent-review-sessions.md, mcp-host.md, mcp-shim.md.

## MCP Registry

`.github/workflows/mcp-registry.yml` runs after every release. It packs the MCP server as `powergit.mcpb`
(`mcpb/`), starts it from the bundle to check that it answers, attaches it to the GitHub Release and
lists that version on the [MCP Registry](https://registry.modelcontextprotocol.io) as
`io.github.CynaCons/powergit`. No npm or PyPI account is involved. `server.json` holds the name, title and
description; the workflow fills in the version, the bundle's URL and its SHA-256.

For a release that exists already, run the workflow by hand with its tag. `publish=false` only builds
and tests. A registry version can't be changed once published: fix a mistake with a new version.
`mcpb/bundle.mjs` is the same file in every Power tools repository.
