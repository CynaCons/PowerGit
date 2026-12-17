import Box from "@mui/material/Box"
import Typography from "@mui/material/Typography"
import { forwardRef, memo, useCallback, type KeyboardEvent, type MouseEvent } from "react"
import type { AgentReviewThread, Walkthrough, WalkthroughFile, WalkthroughStep } from "../../../engine"
import type { Token } from "../../../highlight"
import { Markdown } from "../../Markdown"
import { CodeLines } from "./CodeLines"
import { bubbleSx } from "./codeStyle"
import { PathLabel, DriftChip } from "./CodeStage"
import { DiffChips, DiffStepView } from "./DiffStepView"
import { pageSlot } from "./mediaModel"
import { HtmlView, ImageView } from "./MediaViews"
import { EASE, TONE_MS } from "./motion"
import { CallView, RouteView } from "./StageViews"
import { StepAsk, StepQuestions } from "./StepQuestions"
import { linkSteps, shownLines } from "./walkthroughModel"

// v0.23.0: one step of the story column: its number, where it runs, its
// title, the agent's explanation with step links, the numbered callouts
// (hovering one lights its line on the stage), the owner's questions with
// the agent's answers under them, and a quiet "Ask about this step". In the
// notebook (a narrow window) the step carries its own code under the text.
//
// v0.23.2, owner: "I would prefer to click on the steps on the left." A step
// is the navigation: a click anywhere on it that is not on something of its
// own (a link, a button, the composer, selected text) goes to it, and its
// heading is a button for the keyboard. Owner, same message: "the visuals are
// a bit fuzzy and messy. It's not very clean" - so no rules between steps and
// no heavy dimming: the step being read sits on a soft violet tint, the
// others stay readable a shade quieter, and every change shares one easing.

const tone = `${TONE_MS}ms ${EASE}`
/** Things inside a step that keep their own click. */
const OWN_CLICK = "a, button, input, textarea, select, iframe, [role='button'], [role='tab'], [contenteditable='true']"

function kindLabel(step: WalkthroughStep) {
  if (step.kind === "code") return step.actor ?? "code"
  if (step.kind === "call") return "example call"
  if (step.kind === "output") return "output"
  if (step.kind === "recap") return "recap"
  if (step.kind === "image") return step.actor ? `${step.actor} · image` : "image"
  if (step.kind === "html") return step.actor ? `${step.actor} · view` : "view"
  if (step.kind === "diff") return step.actor ? `${step.actor} · diff` : "diff"
  return step.actor ?? "note"
}

// v0.24.0: memoised, so scrolling the story (which moves the step being
// read) re-renders the two steps whose state changed, not every step's Markdown.
export const StoryStep = memo(
  forwardRef<
    HTMLDivElement,
    {
      step: WalkthroughStep
      n: number
      walk: Walkthrough
      active: boolean
      questions: AgentReviewThread[]
      agent: string | null
      hot: number | null
      onHot: (line: number | null) => void
      onGo: (id: string) => void
      onAsk: ((id: string, body: string) => Promise<void>) | null
      asking: boolean
      onAskOpen: (id: string, open: boolean) => void
      notebook: boolean
      files: Map<string, WalkthroughFile>
      tokens: Map<string, Token[][]>
      assets: Map<string, string>
    }
  >(function StoryStep(
    {
      step,
      n,
      walk,
      active,
      questions,
      agent,
      hot,
      onHot,
      onGo,
      onAsk,
      asking,
      onAskOpen,
      notebook,
      files,
      tokens,
      assets,
    },
    ref,
  ) {
    const shown = notebook ? shownLines(step, files) : null
    const askHere = useCallback((body: string) => onAsk!(step.id, body), [onAsk, step.id])
    const askOpenHere = useCallback((on: boolean) => onAskOpen(step.id, on), [onAskOpen, step.id])
    const pick = (e: MouseEvent<HTMLDivElement>) => {
      const head = e.currentTarget.querySelector("[data-testid='walkthrough-step-head']")
      const on = e.target as HTMLElement
      const own = on.closest(OWN_CLICK)
      if (own && own !== head) return
      // Dragging over the text to select it is not a click on the step.
      if (window.getSelection()?.toString()) return
      onGo(step.id)
    }
    const pickByKey = (e: KeyboardEvent<HTMLDivElement>) => {
      if (e.key !== "Enter" && e.key !== " ") return
      // Space on a step's heading goes to that step, not (as elsewhere) to the next one.
      e.preventDefault()
      e.stopPropagation()
      onGo(step.id)
    }
    return (
      <Box
        ref={ref}
        className="wt-step"
        data-testid="walkthrough-step"
        data-step={step.id}
        data-kind={step.kind}
        data-active={active ? "true" : "false"}
        onClick={pick}
        sx={{
          position: "relative",
          mx: 1,
          my: 0.5,
          pl: 5.5,
          pr: 2,
          pt: 1.75,
          pb: 1.25,
          borderRadius: 2,
          cursor: active ? "auto" : "pointer",
          bgcolor: active ? "var(--pg-agent-bg)" : "transparent",
          transition: `background-color ${tone}`,
          "&:hover": { bgcolor: active ? "var(--pg-agent-bg)" : "var(--pg-surface-sunken)" },
          // Quieter, not faded out: the next step can be read before it takes over.
          "& > .wt-step-text": {
            opacity: active || notebook ? 1 : 0.74,
            transition: `opacity ${tone}`,
          },
          "&:hover > .wt-step-text": { opacity: 1 },
          "@media (prefers-reduced-motion: reduce)": {
            transition: "none",
            "& > .wt-step-text": { transition: "none" },
          },
        }}
      >
        <Box
          data-testid="walkthrough-step-head"
          role="button"
          tabIndex={0}
          aria-current={active ? "step" : undefined}
          aria-label={`Step ${n}: ${step.title}`}
          onKeyDown={pickByKey}
          sx={{
            borderRadius: 1,
            outline: "none",
            "&:focus-visible": { outline: "2px solid", outlineColor: "primary.main", outlineOffset: 3 },
          }}
        >
          <Box
            aria-hidden
            sx={{
              position: "absolute",
              left: 12,
              top: 15,
              width: 24,
              height: 24,
              borderRadius: "50%",
              display: "grid",
              placeItems: "center",
              fontSize: 12,
              fontWeight: 700,
              fontVariantNumeric: "tabular-nums",
              border: "1.5px solid",
              borderColor: active ? "var(--pg-agent)" : "var(--pg-border-strong)",
              bgcolor: active ? "var(--pg-agent)" : "var(--pg-surface)",
              color: active ? "var(--pg-surface)" : "text.secondary",
              transition: `background-color ${tone}, color ${tone}, border-color ${tone}`,
              ".wt-step:hover &": {
                borderColor: "var(--pg-agent)",
                color: active ? "var(--pg-surface)" : "var(--pg-agent)",
              },
              "@media (prefers-reduced-motion: reduce)": { transition: "none" },
            }}
          >
            {n}
          </Box>
          <Typography
            sx={{
              fontSize: 11.5,
              lineHeight: "16px",
              color: active ? "var(--pg-agent)" : "text.secondary",
              fontWeight: 500,
              mb: 0.25,
              transition: `color ${tone}`,
            }}
          >
            {kindLabel(step)}
            {step.kind === "code" && step.file && ` · ${step.file.slice(step.file.lastIndexOf("/") + 1)}`}
            {step.kind === "diff" && step.diff && ` · ${step.diff.file.slice(step.diff.file.lastIndexOf("/") + 1)}`}
          </Typography>
          <Typography component="h3" sx={{ fontSize: 15.5, fontWeight: 600, lineHeight: 1.35 }}>
            {step.title}
          </Typography>
        </Box>
        <Box className="wt-step-text" sx={{ fontSize: 14, lineHeight: 1.6, mt: 0.5, "& p": { my: 0.5 } }}>
          <Markdown text={linkSteps(step.body, walk.steps)} />
        </Box>

        {notebook && step.kind === "code" && step.file && (
          <Box sx={{ mt: 1, border: 1, borderColor: "divider", borderRadius: 1, overflow: "hidden" }}>
            <Box
              sx={{
                display: "flex",
                alignItems: "center",
                gap: 1,
                px: 1.25,
                py: 0.5,
                borderBottom: 1,
                borderColor: "divider",
                flexWrap: "wrap",
              }}
            >
              <PathLabel path={step.file} />
              <DriftChip drift={step.drift} headLines={step.headLines} at={walk.at} />
            </Box>
            {shown && step.lines && (
              <CodeLines
                step={step}
                shown={shown}
                tokens={tokens.get(step.file) ?? null}
                range={[step.lines[0] - 2, step.lines[1] + 2]}
                hot={hot}
                onHot={onHot}
              />
            )}
          </Box>
        )}
        {notebook && (step.kind === "call" || step.kind === "output") && (
          <Box sx={{ mt: 1 }}>
            <CallView step={step} agent={agent} />
          </Box>
        )}
        {notebook && step.kind === "image" && (
          <Box sx={{ mt: 1 }}>
            <ImageView step={step} src={step.image ? (assets.get(step.image.asset) ?? null) : null} />
          </Box>
        )}
        {notebook && step.kind === "html" && (
          <Box sx={{ mt: 1 }}>
            <HtmlView step={step} src={assets.get(pageSlot(step.id)) ?? null} />
          </Box>
        )}
        {notebook && step.kind === "diff" && step.diff && (
          <Box sx={{ mt: 1, border: 1, borderColor: "divider", borderRadius: 1, overflow: "hidden" }}>
            <Box
              sx={{
                display: "flex",
                alignItems: "center",
                gap: 1,
                px: 1.25,
                py: 0.5,
                borderBottom: 1,
                borderColor: "divider",
                flexWrap: "wrap",
              }}
            >
              <PathLabel path={step.diff.file} />
              <DiffChips step={step} />
            </Box>
            <DiffStepView step={step} />
          </Box>
        )}
        {notebook && step.kind === "recap" && (walk.actors ?? []).length > 1 && (
          <Box sx={{ mt: 1, overflowX: "auto" }}>
            <RouteView walk={walk} onGo={onGo} />
          </Box>
        )}

        {(step.callouts ?? []).length > 0 && (
          <Box
            component="ol"
            className="wt-step-text"
            data-testid="walkthrough-callouts"
            sx={{ listStyle: "none", p: 0, m: 0, mt: 1, display: "flex", flexDirection: "column", gap: 0.5 }}
          >
            {(step.callouts ?? []).map((c, i) => (
              <Box
                component="li"
                key={c.line}
                data-testid="walkthrough-callout"
                onMouseEnter={() => onHot(c.line)}
                onMouseLeave={() => onHot(null)}
                sx={{
                  display: "flex",
                  gap: 1,
                  alignItems: "baseline",
                  fontSize: 13,
                  px: 0.75,
                  py: 0.25,
                  borderRadius: 1,
                  bgcolor: hot === c.line ? "var(--pg-agent-bg)" : "transparent",
                  transition: `background-color ${tone}`,
                }}
              >
                <Box component="span" sx={bubbleSx}>
                  {i + 1}
                </Box>
                <Box component="span" sx={{ minWidth: 0 }}>
                  <Box
                    component="span"
                    sx={{ color: "text.secondary", fontFamily: "var(--pg-font-mono)", fontSize: 11.5, mr: 0.75 }}
                  >
                    line {c.line}
                  </Box>
                  {c.body}
                </Box>
              </Box>
            ))}
          </Box>
        )}

        <StepQuestions questions={questions} steps={walk.steps} agent={agent} />
        {onAsk && <StepAsk agent={agent} active={active} asking={asking} onAsk={askHere} onAskOpen={askOpenHere} />}
      </Box>
    )
  }),
)
