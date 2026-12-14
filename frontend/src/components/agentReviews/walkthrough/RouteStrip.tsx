import Box from "@mui/material/Box"
import { useEffect, useRef } from "react"
import type { AgentReviewThread, WalkthroughStep } from "../../../engine"
import { isOpenQuestion, routeGroups, shortName } from "./walkthroughModel"

// v0.23.0: the route strip under the header: every step as a chip, grouped
// by where it runs, the one being read filled, a dot on steps with an open
// question. Clicking a chip scrolls the story there; the strip keeps the
// active chip in view.

export function RouteStrip({
  steps,
  index,
  questions,
  onGo,
}: {
  steps: WalkthroughStep[]
  index: number
  questions: Map<string, AgentReviewThread[]>
  onGo: (id: string) => void
}) {
  const box = useRef<HTMLDivElement | null>(null)
  const active = steps[index]?.id
  useEffect(() => {
    const el = box.current?.querySelector<HTMLElement>(`[data-step="${active}"]`)
    const strip = box.current
    if (!el || !strip) return
    const left = el.offsetLeft - strip.clientWidth / 2 + el.offsetWidth / 2
    strip.scrollTo({ left: Math.max(0, left), behavior: "smooth" })
  }, [active])
  return (
    <Box
      ref={box}
      data-testid="walkthrough-route"
      role="navigation"
      aria-label="Steps"
      sx={{
        display: "flex",
        alignItems: "flex-end",
        gap: 1.5,
        overflowX: "auto",
        px: 1.5,
        py: 0.75,
        scrollbarWidth: "thin",
      }}
    >
      {routeGroups(steps).map((g, gi) => (
        <Box key={`${g.label}-${gi}`} sx={{ display: "flex", flexDirection: "column", gap: 0.25, flexShrink: 0 }}>
          <Box
            sx={{
              fontSize: 10.5,
              color: "text.secondary",
              textTransform: "uppercase",
              letterSpacing: 0.6,
              whiteSpace: "nowrap",
            }}
          >
            {g.label}
          </Box>
          <Box sx={{ display: "flex", gap: 0.5 }}>
            {g.steps.map(({ step, n }) => {
              const on = step.id === active
              const open = (questions.get(step.id) ?? []).some(isOpenQuestion)
              return (
                <Box
                  key={step.id}
                  component="button"
                  type="button"
                  data-testid="walkthrough-route-step"
                  data-step={step.id}
                  aria-current={on ? "step" : undefined}
                  title={step.title}
                  onClick={() => onGo(step.id)}
                  sx={{
                    position: "relative",
                    display: "flex",
                    alignItems: "center",
                    gap: 0.5,
                    border: 1,
                    borderColor: on ? "var(--pg-agent)" : "divider",
                    bgcolor: on ? "var(--pg-agent)" : "var(--pg-surface)",
                    color: on ? "var(--pg-surface)" : "text.primary",
                    borderRadius: 999,
                    px: 1,
                    py: 0.25,
                    fontSize: 12,
                    fontFamily: "inherit",
                    cursor: "pointer",
                    whiteSpace: "nowrap",
                    transition: "background-color 200ms ease, color 200ms ease",
                    "&:hover": { borderColor: "var(--pg-agent)" },
                    "&:focus-visible": { outline: "2px solid", outlineColor: "primary.main" },
                  }}
                >
                  <Box component="span" sx={{ fontWeight: 700, opacity: 0.8 }}>
                    {n}
                  </Box>
                  {shortName(step)}
                  {open && (
                    <Box
                      component="span"
                      data-testid="walkthrough-route-question"
                      sx={{
                        position: "absolute",
                        top: -2,
                        right: -2,
                        width: 8,
                        height: 8,
                        borderRadius: "50%",
                        bgcolor: "var(--pg-review-todo)",
                      }}
                    />
                  )}
                </Box>
              )
            })}
          </Box>
        </Box>
      ))}
    </Box>
  )
}
