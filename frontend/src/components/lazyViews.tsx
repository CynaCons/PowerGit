import { lazy, Suspense, type ComponentProps } from "react"

// v0.24.0: the agent reviews (walkthroughs, branch plans, the Markdown
// renderer) and Settings load when first opened, so a launch parses only
// what the graph needs (the main script was 1.3 MB, 420 kB gzipped).

const loadReviews = () => import("./agentReviews/AgentReviewsView")
const loadSettings = () => import("./settings/SettingsView")
const AgentReviewsLazy = lazy(() => loadReviews().then((m) => ({ default: m.AgentReviewsView })))
const SettingsLazy = lazy(() => loadSettings().then((m) => ({ default: m.SettingsView })))

// Fetched once the graph is up, so the first open needs no wait either.
if (typeof window !== "undefined") {
  window.setTimeout(() => {
    void loadReviews()
    void loadSettings()
  }, 2_000)
}

type AgentReviewsProps = ComponentProps<typeof import("./agentReviews/AgentReviewsView").AgentReviewsView>
type SettingsProps = ComponentProps<typeof import("./settings/SettingsView").SettingsView>

export function AgentReviewsView(props: AgentReviewsProps) {
  return (
    <Suspense fallback={null}>
      <AgentReviewsLazy {...props} />
    </Suspense>
  )
}

export function SettingsView(props: SettingsProps) {
  return (
    <Suspense fallback={null}>
      <SettingsLazy {...props} />
    </Suspense>
  )
}
