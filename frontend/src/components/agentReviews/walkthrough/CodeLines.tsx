import Box from "@mui/material/Box"
import { forwardRef } from "react"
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
  const first = range ? Math.max(range[0], shown.start) : shown.start
  const last = range ? Math.min(range[1], shown.start + shown.lines.length - 1) : shown.start + shown.lines.length - 1
  const rows = []
  for (let n = first; n <= last; n++) {
    const i = n - shown.start
    const isLit = lit.has(n)
    const mark = marks.get(n)
    rows.push(
      <Box
        key={n}
        data-line={n}
        data-lit={isLit ? "true" : "false"}
        className={isLit ? "wt-lit" : undefined}
        sx={{
          display: "grid",
          gridTemplateColumns: "46px 22px minmax(0, 1fr)",
          borderLeft: "2px solid",
          borderLeftColor: isLit ? "var(--pg-grid-sel-border)" : "transparent",
          bgcolor: hot === n ? "var(--pg-agent-bg)" : isLit ? "var(--pg-review-ok-bg)" : "transparent",
          opacity: isLit || hot === n || step.kind !== "code" ? 1 : 0.42,
          // v0.23.2: the highlight moves from one step's lines to the next's
          // (tint, bar and dimming together) instead of the bar snapping.
          transition: ["opacity", "background-color", "border-left-color"]
            .map((p) => `${p} ${TONE_MS}ms ${EASE}`)
            .join(", "),
          "@media (prefers-reduced-motion: reduce)": { transition: "none" },
        }}
      >
        <Box
          component="span"
          sx={{ color: "var(--pg-text-disabled)", textAlign: "right", pr: 1.25, userSelect: "none", fontSize: 11.5 }}
        >
          {n}
        </Box>
        <Box component="span" sx={{ display: "grid", placeItems: "center" }}>
          {mark && (
            <Box
              component="span"
              data-testid="walkthrough-gutter-callout"
              onMouseEnter={() => onHot(n)}
              onMouseLeave={() => onHot(null)}
              sx={{ ...bubbleSx, cursor: "default" }}
            >
              {mark}
            </Box>
          )}
        </Box>
        <Box
          component="span"
          sx={{
            whiteSpace: isLit ? "pre-wrap" : "pre",
            overflowWrap: isLit ? "anywhere" : undefined,
            // A wrapped lit line hangs under its own start.
            pl: isLit ? "4ch" : 0,
            textIndent: isLit ? "-4ch" : 0,
            pr: 2,
          }}
        >
          {tokens?.[i] ? codeTokens(tokens[i]) : shown.lines[i] || " "}
        </Box>
      </Box>,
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
        ...(scroll
          ? { position: "absolute", inset: 0, overflow: "auto", pt: 1, pb: 6, scrollbarWidth: "thin" }
          : { overflowX: "auto", py: 0.75 }),
      }}
    >
      {rows}
    </Box>
  )
})
