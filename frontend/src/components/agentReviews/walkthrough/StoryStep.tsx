import Box from "@mui/material/Box"
import Button from "@mui/material/Button"
import TextField from "@mui/material/TextField"
import Typography from "@mui/material/Typography"
import { forwardRef, useState } from "react"
import type { AgentReviewThread, Walkthrough, WalkthroughFile, WalkthroughStep } from "../../../engine"
import type { Token } from "../../../highlight"
import { Markdown } from "../../Markdown"
import { CodeLines } from "./CodeLines"
import { bubbleSx } from "./codeStyle"
import { PathLabel, DriftChip } from "./CodeStage"
import { HtmlView, ImageView } from "./MediaViews"
import { CallView, RouteView } from "./StageViews"
import { isOpenQuestion, linkSteps, shownLines } from "./walkthroughModel"

// v0.23.0: one step of the story column: its number, where it runs, its
// title, the agent's explanation with step links, the numbered callouts
// (hovering one lights its line on the stage), the owner's questions with
// the agent's answers under them, and a quiet "Ask about this step". In the
// notebook (a narrow window) the step carries its own code under the text.

function kindLabel(step: WalkthroughStep) {
  if (step.kind === "code") return step.actor ?? "code"
  if (step.kind === "call") return "example call"
  if (step.kind === "output") return "output"
  if (step.kind === "recap") return "recap"
  if (step.kind === "image") return step.actor ? `${step.actor} · image` : "image"
  if (step.kind === "html") return step.actor ? `${step.actor} · view` : "view"
  return step.actor ?? "note"
}

export const StoryStep = forwardRef<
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
    onAsk: ((body: string) => Promise<void>) | null
    asking: boolean
    onAskOpen: (open: boolean) => void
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
  const [draft, setDraft] = useState("")
  const [sending, setSending] = useState(false)
  const shown = notebook ? shownLines(step, files) : null
  const send = async () => {
    if (!onAsk || !draft.trim()) return
    setSending(true)
    try {
      await onAsk(draft.trim())
      setDraft("")
      onAskOpen(false)
    } finally {
      setSending(false)
    }
  }
  return (
    <Box
      ref={ref}
      className="wt-step"
      data-testid="walkthrough-step"
      data-step={step.id}
      data-kind={step.kind}
      data-active={active ? "true" : "false"}
      sx={{
        position: "relative",
        pl: 5,
        pr: 2,
        py: 2.25,
        borderBottom: 1,
        borderColor: "divider",
        opacity: active || notebook ? 1 : 0.62,
        transition: "opacity 220ms ease",
        "@media (prefers-reduced-motion: reduce)": { transition: "none" },
      }}
    >
      <Box
        aria-hidden
        sx={{
          position: "absolute",
          left: 12,
          top: 20,
          width: 22,
          height: 22,
          borderRadius: "50%",
          display: "grid",
          placeItems: "center",
          fontSize: 11.5,
          fontWeight: 700,
          border: "1.5px solid var(--pg-agent)",
          bgcolor: active ? "var(--pg-agent)" : "var(--pg-surface)",
          color: active ? "var(--pg-surface)" : "var(--pg-agent)",
          transition: "background-color 220ms ease, color 220ms ease",
        }}
      >
        {n}
      </Box>
      <Typography sx={{ fontSize: 11.5, color: "text.secondary", letterSpacing: 0.2, mb: 0.25 }}>
        {kindLabel(step)}
        {step.kind === "code" && step.file && ` · ${step.file.slice(step.file.lastIndexOf("/") + 1)}`}
      </Typography>
      <Typography component="h3" sx={{ fontSize: 15.5, fontWeight: 600, lineHeight: 1.35, mb: 0.75 }}>
        {step.title}
      </Typography>
      <Box sx={{ fontSize: 14, lineHeight: 1.6, "& p": { my: 0.75 } }}>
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
          <HtmlView step={step} />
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
                transition: "background-color 160ms ease",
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

      {questions.length > 0 && (
        <Box sx={{ mt: 1.25, display: "flex", flexDirection: "column", gap: 1 }}>
          {questions.map((t) => (
            <Box
              key={t.id}
              data-testid="walkthrough-question"
              data-open={isOpenQuestion(t) ? "true" : "false"}
              sx={{ borderLeft: "2px solid var(--pg-review-todo)", pl: 1.25, fontSize: 13 }}
            >
              <Typography sx={{ fontSize: 12, color: "text.secondary" }}>You asked</Typography>
              <Box sx={{ "& p": { my: 0.25 } }}>
                <Markdown text={t.body} />
              </Box>
              {t.replies.map((r, i) => (
                <Box
                  key={i}
                  data-testid="walkthrough-answer"
                  sx={{ mt: 0.5, pl: 1.25, borderLeft: r.author === "human" ? 0 : "2px solid var(--pg-agent)" }}
                >
                  <Typography
                    sx={{
                      fontSize: 12,
                      color: r.author === "human" ? "text.secondary" : "var(--pg-agent)",
                      fontWeight: 600,
                    }}
                  >
                    {r.author === "human" ? "You" : r.author}
                  </Typography>
                  <Box sx={{ "& p": { my: 0.25 } }}>
                    <Markdown text={linkSteps(r.body, walk.steps)} />
                  </Box>
                </Box>
              ))}
              {isOpenQuestion(t) && (
                <Typography sx={{ fontSize: 12, color: "var(--pg-review-todo)", mt: 0.25 }}>
                  Waiting for {agent ?? "the agent"}…
                </Typography>
              )}
            </Box>
          ))}
        </Box>
      )}

      {onAsk &&
        (asking ? (
          <Box sx={{ mt: 1.25, display: "flex", flexDirection: "column", gap: 0.75 }}>
            <TextField
              autoFocus
              multiline
              minRows={2}
              size="small"
              placeholder={`Ask ${agent ?? "the agent"} about this step`}
              value={draft}
              onChange={(e) => setDraft(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) {
                  e.preventDefault()
                  void send()
                } else if (e.key === "Escape") {
                  e.stopPropagation()
                  onAskOpen(false)
                }
              }}
              slotProps={{ htmlInput: { "data-testid": "walkthrough-ask-input" } }}
            />
            <Box sx={{ display: "flex", gap: 1, justifyContent: "flex-end" }}>
              <Button size="small" onClick={() => onAskOpen(false)} sx={{ textTransform: "none" }}>
                Cancel
              </Button>
              <Button
                size="small"
                variant="contained"
                disabled={sending || !draft.trim()}
                data-testid="walkthrough-ask-send"
                onClick={() => void send()}
                sx={{ textTransform: "none" }}
              >
                Ask
              </Button>
            </Box>
          </Box>
        ) : (
          <Button
            size="small"
            data-testid="walkthrough-ask"
            onClick={() => onAskOpen(true)}
            sx={{
              mt: 0.75,
              textTransform: "none",
              color: "text.secondary",
              px: 0.75,
              minWidth: 0,
              opacity: active ? 1 : 0,
              "&:focus-visible": { opacity: 1 },
              ".wt-step:hover &": { opacity: 1 },
            }}
          >
            Ask about this step
          </Button>
        ))}
    </Box>
  )
})
