import Box from "@mui/material/Box"
import { forwardRef, memo, type ReactNode } from "react"
import type { Token } from "../../../highlight"
import type { WalkthroughStep } from "../../../engine"
import { codeTokens } from "../../codeTokens"
import { LINE_PX, bubbleSx } from "./codeStyle"
import { EASE, TONE_MS } from "./motion"
import { litLines, type ShownLines } from "./walkthroughModel"

// v0.23.0: a walkthrough's code, as the stage and the notebook show it: line
// numbers, the step's numbered callouts in the gutter, its lit lines tinted
// with a bar and wrapped (a lit line is never clipped), everything else
// dimmed so the eye lands on the lit lines without losing the file around them.
//
// v0.24.0, owner: "for performance I mostly struggle with the walkthrough and
// reviews". Every line used to be four MUI boxes, each with its own sx (one
// emotion rule per box, re-serialised on every step), and every step change
// re-rendered the whole file: a 900-line file cost 400–580 ms per step (dev).
// Rows are now plain elements styled once from the container, memoised on
// what they show, so a step within a file re-renders only the lines whose
// tint changed, and a file's syntax spans are built once.

const tokenRows = new WeakMap<Token[][], ReactNode[]>()

/** The file's syntax spans, built once per highlighted file. */
function spansOf(tokens: Token[][]): ReactNode[] {
  let rows = tokenRows.get(tokens)
  if (!rows) {
    rows = tokens.map((t) => codeTokens(t))
    tokenRows.set(tokens, rows)
  }
  return rows
}

const Row = memo(function Row({
  n,
  lit,
  hot,
  dim,
  mark,
  content,
  onHot,
}: {
  n: number
  lit: boolean
  hot: boolean
  dim: boolean
  mark: number | undefined
  content: ReactNode
  onHot: (line: number | null) => void
}) {
  const cls = ["wt-row", lit && "wt-lit", hot && "wt-hot", dim && "wt-dim"].filter(Boolean).join(" ")
  return (
    <div data-line={n} data-lit={lit ? "true" : "false"} className={cls}>
      <span className="wt-n">{n}</span>
      <span className="wt-g">
        {mark !== undefined && (
          <span
            data-testid="walkthrough-gutter-callout"
            className="wt-mark"
            onMouseEnter={() => onHot(n)}
            onMouseLeave={() => onHot(null)}
          >
            {mark}
          </span>
        )}
      </span>
      <span className="wt-c">{content}</span>
    </div>
  )
})

const tone = ["opacity", "background-color", "border-left-color"].map((p) => `${p} ${TONE_MS}ms ${EASE}`).join(", ")

const rowsSx = {
  "& .wt-row": {
    display: "grid",
    gridTemplateColumns: "46px 22px minmax(0, 1fr)",
    borderLeft: "2px solid transparent",
    // v0.23.2: the highlight moves from one step's lines to the next's
    // (tint, bar and dimming together) instead of the bar snapping.
    transition: tone,
    "@media (prefers-reduced-motion: reduce)": { transition: "none" },
  },
  "& .wt-dim": { opacity: 0.42 },
  "& .wt-lit": { borderLeftColor: "var(--pg-grid-sel-border)", bgcolor: "var(--pg-review-ok-bg)" },
  "& .wt-hot": { bgcolor: "var(--pg-agent-bg)", opacity: 1 },
  "& .wt-n": { color: "var(--pg-text-disabled)", textAlign: "right", pr: 1.25, userSelect: "none", fontSize: 11.5 },
  "& .wt-g": { display: "grid", placeItems: "center" },
  "& .wt-mark": { ...bubbleSx, cursor: "default" },
  "& .wt-c": { whiteSpace: "pre", pr: 2 },
  // A wrapped lit line hangs under its own start.
  "& .wt-lit .wt-c": { whiteSpace: "pre-wrap", overflowWrap: "anywhere", pl: "4ch", textIndent: "-4ch" },
} as const

export const CodeLines = forwardRef<
  HTMLDivElement,
  {
    step: WalkthroughStep
    shown: ShownLines
    tokens: Token[][] | null
    /** Only these lines (the notebook); the whole shown text otherwise. */
    range?: [number, number] | null
    hot: number | null
    onHot: (line: number | null) => void
    scroll?: boolean
  }
>(function CodeLines({ step, shown, tokens, range, hot, onHot, scroll }, ref) {
  const lit = litLines(step)
  const marks = new Map((step.callouts ?? []).map((c, i) => [c.line, i + 1]))
  const spans = tokens ? spansOf(tokens) : null
  const code = step.kind === "code"
  const first = range ? Math.max(range[0], shown.start) : shown.start
  const last = range ? Math.min(range[1], shown.start + shown.lines.length - 1) : shown.start + shown.lines.length - 1
  const rows = []
  for (let n = first; n <= last; n++) {
    const i = n - shown.start
    const isLit = lit.has(n)
    rows.push(
      <Row
        key={n}
        n={n}
        lit={isLit}
        hot={hot === n}
        dim={code && !isLit && hot !== n}
        mark={marks.get(n)}
        content={spans?.[i] ?? (shown.lines[i] || " ")}
        onHot={onHot}
      />,
    )
  }
  return (
    <Box
      ref={ref}
      data-testid="walkthrough-code"
      sx={{
        fontFamily: "var(--pg-font-mono)",
        fontSize: 12.5,
        lineHeight: `${LINE_PX}px`,
        fontVariantLigatures: "none",
        bgcolor: "var(--pg-code-bg)",
        color: "var(--pg-diff-context)",
        ...rowsSx,
        ...(scroll
          ? { position: "absolute", inset: 0, overflow: "auto", pt: 1, pb: 6, scrollbarWidth: "thin" }
          : { overflowX: "auto", py: 0.75 }),
      }}
    >
      {rows}
    </Box>
  )
})
