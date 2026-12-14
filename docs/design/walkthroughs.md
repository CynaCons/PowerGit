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
story column with a sticky code stage and a route strip; layout B, the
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
  counts, *Copy as Markdown*, then the route strip (steps grouped by actor,
  folder or recap; open questions dotted).
- Story column: the question and the answer, then the steps. The step being
  read is the last whose top is above a line 30 % down the column.
- Code stage: within one file it scrolls the new lit lines to the upper
  middle; a new file, a call or the route crossfades in after scrolling
  settles (140 ms), so a fast flick never flashes intermediate files.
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

## Limits

Lines ≤ 400 per step, focus ranges ≤ 8, callouts ≤ 12, title ≤ 200 chars,
body ≤ 20 000; files over 1 MB, binary, LFS pointers and submodules are
refused; a file over 3000 lines or 256 KB is served as a window around the
steps' lines.
