import Box from "@mui/material/Box"
import type { AgentReviewThread, WalkthroughStep } from "../../../engine"
import { EASE, TONE_MS } from "./motion"
import { isOpenQuestion, routeGroups } from "./walkthroughModel"

// v0.23.2, owner: "clicking in the timeline at the top is not very good.
// Actually, this timeline at the top is not very good. I don't need to click
// on the one at the top. It can be read-only. I would prefer to click on the
// steps on the left ... a different visuals for the timeline at the top."
//
// So the chips are gone. What is left says where he is and nothing else:
// "Step 3 of 8", then one thin segment per step, grouped by where the step
// runs, filled up to the one being read. A step with a question still
// waiting carries a small amber dot. Nothing here can be clicked or focused;
// the steps of the story are the navigation.

const tone = `${TONE_MS}ms ${EASE}`

export function RouteProgress({
  steps,
  index,
  questions,
}: {
  steps: WalkthroughStep[]
  index: number
  questions: Map<string, AgentReviewThread[]>
}) {
  return (
    <Box
      data-testid="walkthrough-route"
      role="group"
      aria-label={`Step ${index + 1} of ${steps.length}`}
      sx={{ display: "flex", alignItems: "center", gap: 2, px: 1.5, pt: 1, pb: 0.75, userSelect: "none" }}
    >
      <Box
        data-testid="walkthrough-route-count"
        sx={{
          fontSize: 12,
          lineHeight: "14px",
          color: "text.secondary",
          whiteSpace: "nowrap",
          fontVariantNumeric: "tabular-nums",
          mt: "-1px",
        }}
      >
        Step{" "}
        <Box component="b" sx={{ color: "text.primary", fontWeight: 600 }}>
          {index + 1}
        </Box>{" "}
        of {steps.length}
      </Box>
      <Box sx={{ flex: 1, minWidth: 0, display: "flex", gap: "10px" }}>
        {routeGroups(steps).map((g, gi) => {
          const here = g.steps.some(({ n }) => n === index + 1)
          return (
            <Box
              key={`${g.label}-${gi}`}
              sx={{ flex: `${g.steps.length} 1 0`, minWidth: 0, display: "flex", flexDirection: "column", gap: "5px" }}
            >
              <Box sx={{ display: "flex", gap: "3px", pt: "4px" }}>
                {g.steps.map(({ step, n }) => {
                  const at = n - 1
                  const open = (questions.get(step.id) ?? []).some(isOpenQuestion)
                  return (
                    <Box
                      key={step.id}
                      component="span"
                      data-testid="walkthrough-route-step"
                      data-step={step.id}
                      data-state={at < index ? "read" : at === index ? "reading" : "ahead"}
                      aria-current={at === index ? "step" : undefined}
                      title={`${n}. ${step.title}`}
                      sx={{ position: "relative", flex: 1, minWidth: 6, height: 6, display: "block" }}
                    >
                      <Box
                        component="span"
                        sx={{
                          position: "absolute",
                          left: 0,
                          right: 0,
                          top: at === index ? 0 : 1,
                          height: at === index ? 6 : 4,
                          borderRadius: 3,
                          bgcolor: at <= index ? "var(--pg-agent)" : "var(--pg-border)",
                          opacity: at < index ? 0.38 : 1,
                          transition: `background-color ${tone}, opacity ${tone}, top ${tone}, height ${tone}`,
                          "@media (prefers-reduced-motion: reduce)": { transition: "none" },
                        }}
                      />
                      {open && (
                        <Box
                          component="span"
                          data-testid="walkthrough-route-question"
                          aria-label="A question is waiting"
                          sx={{
                            position: "absolute",
                            top: -3,
                            right: -1,
                            width: 8,
                            height: 8,
                            borderRadius: "50%",
                            bgcolor: "var(--pg-review-todo)",
                            border: "1.5px solid var(--pg-surface)",
                            boxSizing: "border-box",
                          }}
                        />
                      )}
                    </Box>
                  )
                })}
              </Box>
              <Box
                sx={{
                  fontSize: 11,
                  lineHeight: "14px",
                  color: here ? "text.primary" : "text.secondary",
                  fontWeight: here ? 600 : 400,
                  whiteSpace: "nowrap",
                  overflow: "hidden",
                  textOverflow: "ellipsis",
                  transition: `color ${tone}`,
                }}
              >
                {g.label}
              </Box>
            </Box>
          )
        })}
      </Box>
    </Box>
  )
}
