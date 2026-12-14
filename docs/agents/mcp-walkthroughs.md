# Walkthroughs over MCP

Since v0.23.0 an agent can explain a feature to the owner as a **guided
walkthrough**: a story of steps, each lighting real lines of a file read
from git at one commit, with the agent's explanation beside them. The owner
reads it in PowerGit like an article: the story scrolls on the left, the
code stage on the right holds the lit lines still while a step is read and
moves when the next step takes over. They move by clicking the steps; a
progress line at the top shows where they are.
They ask about any step; the question reaches the agent on the board, and
the answer shows under that step.

Use it when the owner asks *how something works*. To ask for approval of a
change, open an agent review instead; to plan branch moves, a branch plan.

The endpoint is the same `powergit mcp` server as the agent reviews (see
[mcp-agent-review.md](mcp-agent-review.md) for configuring a client).

## Tools

- `walkthrough_open` `{ repo_path, title, answer, steps, question?, agent?, at_sha?, actors?, done?, board? }`
  — opens the walkthrough in the owner's inbox. `at_sha` (default `HEAD`) is
  the commit every code step is read at. `answer` is the short answer the
  steps prove. `done: false` while you are still writing; the inbox then
  says *still writing*. Returns `walkthrough_id` and the steps with their ids.
- `walkthrough_add_steps` `{ repo_path, walkthrough_id, steps?, after?, reply_to?, done? }`
  — adds steps at the end, or after a step (`after: "s3"`). `reply_to: "c2"`
  marks them as your answer to question c2. `done: true` once the last step
  is written (may be sent without steps).
- `walkthrough_update_step` `{ repo_path, walkthrough_id, step, patch }` —
  replaces one step in place; it keeps its id and position.
- `walkthrough_remove_step` `{ repo_path, walkthrough_id, step }` — refused
  while another step links to it.
- `walkthrough_answer` `{ repo_path, walkthrough_id, question, body, agent? }`
  — answers the owner's question `cN`. With a board, `cN: …` on the board
  lands the same way.
- `walkthrough_wait` `{ repo_path, walkthrough_id, timeout_ms? }` — returns
  when the owner asks a question or closes it; `timed_out: true` means call
  again. Questions with `open: true` need your answer.
- `walkthrough_get` `{ repo_path, walkthrough_id }` — steps with drift
  against HEAD, questions and answers, `read` and the owner's `position`.
- `walkthrough_close` `{ repo_path, walkthrough_id, reason? }`.

The HTTP routes behind them live under `/repos/{id}/walkthroughs` (see
`src/engine/PowerGit.Engine/GitHost.Walkthroughs.cs`).

## A step

```json
{
  "title": "The route refuses a note without a title",
  "body": "Anything but `/notes` is a 404. Back in [[s1]] the client only checks for 400.",
  "kind": "code",
  "actor": "Server",
  "edge": { "from": "Server", "to": "Store", "label": "save(note)" },
  "file": "src/routes.ts",
  "lines": [3, 9],
  "focus": [[5, 6]],
  "anchor": "if (!note.title)",
  "callouts": [{ "line": 6, "body": "No title, no note." }]
}
```

- `title` states the step's one idea, not a file name.
- `body` is Markdown; `[[s3]]` links to another step (checked, shown as
  "step 3").
- `kind`: `code` (default when `file` is given), `call`, `output`, `note`,
  `recap`, `image`, `html`.
- `code`: `file` (repo-relative) and `lines` `[start, end]` (1-based, at most
  400) that the stage shows; `focus` the lit ranges inside them (default:
  all of `lines`; aim for 3 to 15 lines); `anchor` a text found exactly once
  in the file; `callouts` numbered notes on the two or three lines that
  carry the point (at most 12).
- `call` / `output`: `call { request?, responses?: [{ label, body }], source?, lang? }`.
  PowerGit cannot check it, so the reader labels it *Reported by &lt;agent&gt;*,
  names `source` (the command or test it came from), and hides tokens and
  session ids when the owner copies the walkthrough.
- `image` (since v0.23.1): `image { file | path | data, alt, caption? }` —
  a picture, when one says it faster than code: a screenshot of what the
  code draws, a diagram, a chart. Exactly one source: `file`, a repository
  path read at `at_sha`; `path`, an absolute path on this machine (a
  screenshot you just took); or `data`, base64 or a `data:` URI. PNG, JPEG,
  GIF, WebP or SVG (checked by its bytes), at most 5 MB. `alt` is required.
  PowerGit stores the picture once, by content, under
  `.powergit/agent-reviews/assets/`, so your temporary file may go.
- `html` (since v0.23.1): `html { html, height?, caption? }` — a small static
  page you write: a comparison table, an SVG or CSS diagram, a rendered mock.
  It fills the code stage, or takes `height` px (80 to 2000, default 420) in
  narrow windows. It is shown in a sandboxed frame with **no scripts, no
  forms, no navigation and no network**: inline any picture as a `data:`
  URI. At most 200,000 characters.
- `actor`: where the step runs, one of `actors`. `edge`: the step is a call
  between actors, drawn as an arrow in the recap's sequence diagram.

Every reference is checked when you send it, and a bad step refuses the
whole call with `step sN: …`: a missing file, a range outside it, a focus
outside `lines`, an anchor found zero or several times, a binary, LFS or
submodule file, a minified line over 1000 characters, an unknown actor or
step link.

## Writing a good one

1. Answer the question in one or two sentences first (`answer`).
2. Follow the code in the order it runs, one idea per step, 6 to 12 steps.
3. Cross a boundary (process, network, thread) only with a step that says
   so, with an `edge`.
4. Show one example call or test run when behaviour depends on data, and a
   picture (`image`) or a small page (`html`) when what the code produces is
   easier to see than to read.
5. End with a `recap` step: the route, the decisions that carry the flow,
   and where to change what.

You may open with the first steps and `done: false`, and add the rest while
the owner starts reading.

## What the owner sees

- The inbox row says *Walkthrough*, its step count, and *still writing*
  while `done` is false.
- The story, the code stage (file, lit lines, numbered callouts; a call's
  request and responses; the route), and the progress line. A click on a
  step goes to it; J / K or Space
  move a step, Q asks about the step being read, Esc goes back.
- Below 1100 px the story becomes a notebook: each step carries its code.
- Drift: a step whose lit lines moved since `at_sha` says where they are at
  HEAD; one whose lines changed says so. If the commit is gone, the steps
  show the lines as they were stored when you wrote them.
- Reaching the last step marks the walkthrough read; it reopens where the
  owner stopped.
- *Copy as Markdown* exports the walkthrough with each step's code inline.
