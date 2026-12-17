# Guided code walkthroughs (v0.23.0)

Owner, 2026-12-13: "I want to understand how a feature works, but ideally I
wouldn't go myself checking the code directly. What I would need instead is
that I have some sort of tool or dashboard or even timeline where the agent
can show me code snippets one after the other with a bit of an explanation,
highlighting, something nice and cozy ... show me the code, show me the
flow, show me the different important interaction points, show me examples
of calls." On the design: "This is very good. You can build it and release
it."

Prototype and review: `docs/prototypes/walkthroughs-v1.html` (layout A,
story column with a sticky code stage and a route strip, since v0.23.2 a
read-only progress line; layout B, the
notebook, is what narrow windows get).

## What it is

An agent-written story about existing code, pinned to one commit. It is not
a review: nothing is approved. The agent answers a question ("how does a
note get saved?") with steps that follow the code in the order it runs.

## Model

- A walkthrough is an agent review session of kind `walkthrough`, mode
  notify, stored like the others in `.powergit/agent-reviews/<id>.json`; its
  round 1 carries `walkthrough` (`WalkthroughDto`). That reuses the inbox,
  the board, close, unread and comment threads.
- Steps have stable ids `s1, s2, …` that never renumber; the reader numbers
  them by position. `[[sN]]` links are checked on every write.
- A code step stores the file's blob id and the text of its lit lines
  (`focusText`) at the pinned commit, so it still reads if the commit is
  garbage-collected (`atGone`).
- Drift is worked out on read against HEAD: `unchanged`, `moved` (the same
  lines elsewhere, `headLines`), or `changed`.
- Questions are comment threads of kind `ask` on path `walkthrough`, line =
  step id, ids `cN`. They go on the board as `cN · step n (sK) · title`; the
  agent answers with `cN: …` on the board or `walkthrough_answer`.
- Position: the reader posts where the owner is; reaching the last step of a
  finished walkthrough marks it read.

## Reader

- Header: title, step count, *still writing*, questions waiting, drift
  counts, *Copy as Markdown*, then a read-only progress line (since v0.23.2,
  owner: "I don't need to click on the one at the top. It can be read-only.
  I would prefer to click on the steps on the left"): "Step n of N", one
  thin segment per step grouped by actor, read ones faded, open questions
  dotted amber. Nothing in it is clickable.
- Story column: the question and the answer, then the steps. The steps are
  the navigation: a click on a step (or Enter on its heading, J / K, a step
  link) makes it the active step at once and glides the story there, so
  the stage goes straight to it. While scrolling, the active step is the
  last whose top is above a line 30 % down the column, with 28 px of
  hysteresis and one measurement per frame, so it never flickers on a
  boundary. Wheel, touch or a press cancels a glide.
- Code stage: within one file it glides the new lit lines to the upper
  middle and the highlight moves with them; a new file, a call or the
  route crossfades over a still copy of the outgoing view (240 ms) after
  scrolling settles (140 ms), so a fast flick never flashes intermediate
  files. One easing curve and duration set (motion.ts) for everything.
  Lit lines are tinted with a bar and wrap; the rest dims. Callout bubbles
  sit in the gutter, and hovering a callout lights its line.
- Calls are labelled *Reported by <agent>* with their source; the export
  redacts tokens and session ids.
- Under 1100 px of width the story becomes a notebook: each code step shows
  its lines (±2) inline.
- Keys: J / K or Space / Shift+Space, Q to ask, Esc back. Reduced motion
  turns the smooth scroll and fades off.

## Images and HTML (v0.23.1)

Owner, 2026-12-14: "For the walkthrough, can we also enable agents to embed
HTML or images in the walkthrough?" Two step kinds:

- `image`: a picture from the repository at the pinned commit, a file on
  the agent's machine, or base64. Its type is sniffed from its bytes (PNG,
  JPEG, GIF, WebP, SVG; 5 MB). It is stored once by content under
  `.powergit/agent-reviews/assets/` and served only for a step that carries
  it (`GET /walkthroughs/{id}/assets/{name}`, nosniff, a sandbox CSP); the
  reader fetches it with the engine token and shows an object URL. An SVG
  goes through `<img>`, where its scripts never run.
- `html`: a static page, kept in the step. The reader shows it in an
  `<iframe sandbox="">` (no scripts, forms, navigation or same origin) whose
  document carries its own CSP with no network; the app's CSP blocks inline
  scripts as well. It fills the stage; in the notebook it takes its height.

## Diffs and live HTML canvases (v0.25.0)

Owner, 2026-12-17: "In powergit for walkthrough we should also support
normal diff views on the right side. Any sort of HTML canvas would be good
too."

- `diff`: one file's diff between two commits, run by PowerGit
  (`diff {file, from?, to?, context?}`). `to` defaults to the pinned commit,
  `from` to its first parent (a root commit diffs against nothing). The text
  git printed is stored in the step with both full shas and the +/− counts,
  so it survives a rebase. Unchanged files, binaries, bad revisions and
  diffs over 3000 lines refuse the call. The stage shows it in the Diff
  tab's own view (hunk bands, line numbers, syntax colour) under a header
  with the path, `from → to` and `+N −M`; the notebook shows it inline.
- `html` pages may now run their own inline scripts (a `<canvas>`, an
  animation, a chart), and may come from `file` (the repository at the
  pinned commit) or `path` (this machine) instead of `html`. The app's CSP
  would block an inline script in a srcdoc frame, so the engine serves the
  page itself at `GET /repos/{repo}/walkthroughs/{sid}/pages/{step}`, under a
  CSP of `default-src 'none'` plus inline scripts and `sandbox allow-scripts`
  (an opaque origin: no access to the app, the engine or its storage, no
  network). A frame cannot send the engine token and must never see it, so
  the route takes `key`: an HMAC of session, step and page under the token,
  added to each html step when the session is read. The iframe is
  `sandbox="allow-scripts"`; Tauri's CSP allows frames from
  `http://127.0.0.1:*`. Without a key (no engine) the reader falls back to a
  srcdoc frame with the same sandbox.

## Limits

Lines ≤ 400 per step, focus ranges ≤ 8, callouts ≤ 12, title ≤ 200 chars,
body ≤ 20 000; files over 1 MB, binary, LFS pointers and submodules are
refused; a file over 3000 lines or 256 KB is served as a window around the
steps' lines.
