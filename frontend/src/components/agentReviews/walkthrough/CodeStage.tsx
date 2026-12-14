import Box from "@mui/material/Box"
import Typography from "@mui/material/Typography"
import { useLayoutEffect, useRef } from "react"
import type { Walkthrough, WalkthroughFile } from "../../../engine"
import type { Token } from "../../../highlight"
import { paneSx } from "../../../theme/panels"
import { Chip } from "../reviewChips"
import { CodeLines } from "./CodeLines"
import { HtmlView, ImageView } from "./MediaViews"
import { CallView, RouteView } from "./StageViews"
import { focusSpan, shortName, shownLines, stageKey } from "./walkthroughModel"

// v0.23.0: the code stage beside the story. It holds still while a step is
// read and moves only when the next one takes over: within a file the code
// scrolls to the new lit lines; a new file (or a call, or the route) fades in.
// The screen decides when (after scrolling settles); this draws it.

export function PathLabel({ path }: { path: string }) {
  const cut = path.lastIndexOf("/") + 1
  return (
    <Box
      component="span"
      sx={{
        fontFamily: "var(--pg-font-mono)",
        fontSize: 12.5,
        color: "text.secondary",
        minWidth: 0,
        overflow: "hidden",
        textOverflow: "ellipsis",
        whiteSpace: "nowrap",
      }}
    >
      {path.slice(0, cut)}
      <Box component="b" sx={{ color: "text.primary", fontWeight: 500 }}>
        {path.slice(cut)}
      </Box>
    </Box>
  )
}

export function DriftChip({
  drift,
  headLines,
  at,
}: {
  drift?: string | null
  headLines?: [number, number] | null
  at: string
}) {
  if (drift === "moved" && headLines)
    return (
      <Chip tone="wait" testid="walkthrough-drift">
        moved: lines {headLines[0]}–{headLines[1]} at HEAD
      </Chip>
    )
  if (drift === "changed")
    return (
      <Chip tone="wait" testid="walkthrough-drift">
        changed since {at.slice(0, 7)}
      </Chip>
    )
  return null
}

export function CodeStage({
  walk,
  index,
  files,
  tokens,
  hot,
  onHot,
  agent,
  onGo,
  assets,
}: {
  walk: Walkthrough
  index: number
  files: Map<string, WalkthroughFile>
  tokens: Map<string, Token[][]>
  hot: number | null
  onHot: (line: number | null) => void
  agent: string | null
  onGo: (id: string) => void
  assets: Map<string, string>
}) {
  const step = walk.steps[index]
  const code = useRef<HTMLDivElement | null>(null)
  const key = step ? stageKey(step) : "empty"
  const previous = walk.steps[index - 1]
  const shown = step ? shownLines(step, files) : null

  // Bring the lit lines to the upper middle of the stage, smoothly unless the
  // file just changed (its body fades in already) or motion is reduced.
  const lastKey = useRef<string | null>(null)
  useLayoutEffect(() => {
    const box = code.current
    const span = step ? focusSpan(step) : null
    if (!box || !span) return
    const a = box.querySelector<HTMLElement>(`[data-line="${span[0]}"]`)
    const b = box.querySelector<HTMLElement>(`[data-line="${span[1]}"]`)
    if (!a || !b) return
    const height = b.offsetTop + b.offsetHeight - a.offsetTop
    const top = Math.max(0, a.offsetTop - Math.max(24, (box.clientHeight - height) / 2.6))
    const reduced = window.matchMedia?.("(prefers-reduced-motion: reduce)").matches
    box.scrollTo({ top, behavior: lastKey.current === key && !reduced ? "smooth" : "auto" })
    lastKey.current = key
  }, [step, key])

  if (!step) return <Box sx={{ ...paneSx }} />
  const fromOther = previous?.file && step.file && previous.file !== step.file
  return (
    <Box
      data-testid="walkthrough-stage"
      data-step={step.id}
      data-stage={key}
      sx={{ ...paneSx, display: "flex", flexDirection: "column", minWidth: 0, minHeight: 0 }}
    >
      <Box
        sx={{
          display: "flex",
          alignItems: "center",
          gap: 1,
          px: 1.5,
          py: 0.75,
          minHeight: 40,
          borderBottom: 1,
          borderColor: "divider",
          flexWrap: "wrap",
        }}
      >
        {step.kind === "code" && step.file ? (
          <>
            {fromOther && (
              <Typography component="span" sx={{ fontSize: 11.5, color: "text.secondary" }}>
                from {shortName(previous!)} →
              </Typography>
            )}
            <PathLabel path={step.file} />
            {step.lines && (
              <Chip tone="muted">
                lines {step.lines[0]}–{step.lines[1]} · {walk.at.slice(0, 7)}
              </Chip>
            )}
            <DriftChip drift={step.drift} headLines={step.headLines} at={walk.at} />
          </>
        ) : (
          <Typography sx={{ fontSize: 13, fontWeight: 600 }}>
            {step.kind === "call"
              ? (step.edge?.label ?? "Example call")
              : step.kind === "output"
                ? "Output"
                : step.kind === "image" || step.kind === "html"
                  ? step.title
                  : "The route"}
          </Typography>
        )}
      </Box>
      <Box
        key={key}
        sx={{
          flex: 1,
          minHeight: 0,
          position: "relative",
          animation: "pgWalkIn 160ms ease-out",
          "@keyframes pgWalkIn": {
            from: { opacity: 0, transform: "translateY(4px)" },
            to: { opacity: 1, transform: "none" },
          },
          "@media (prefers-reduced-motion: reduce)": { animation: "none" },
        }}
      >
        {step.kind === "code" && shown ? (
          <CodeLines
            ref={code}
            step={step}
            shown={shown}
            tokens={tokens.get(step.file!) ?? null}
            hot={hot}
            onHot={onHot}
            scroll
          />
        ) : step.kind === "call" || step.kind === "output" ? (
          <Box sx={{ position: "absolute", inset: 0, overflow: "auto", p: 2, bgcolor: "var(--pg-code-bg)" }}>
            <CallView key={step.id} step={step} agent={agent} />
          </Box>
        ) : step.kind === "image" || step.kind === "html" ? (
          <Box sx={{ position: "absolute", inset: 0, overflow: "auto", p: 2, bgcolor: "var(--pg-code-bg)" }}>
            {step.kind === "image" ? (
              <ImageView step={step} src={step.image ? (assets.get(step.image.asset) ?? null) : null} fill />
            ) : (
              <HtmlView step={step} fill />
            )}
          </Box>
        ) : (
          <Box sx={{ position: "absolute", inset: 0, overflow: "auto", p: 2, bgcolor: "var(--pg-code-bg)" }}>
            <RouteView walk={walk} onGo={onGo} />
          </Box>
        )}
      </Box>
    </Box>
  )
}
