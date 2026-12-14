import { useCallback, useEffect, useLayoutEffect, useRef, useState, type RefObject } from "react"
import type { WalkthroughStep } from "../../../engine"
import { glide } from "./motion"
import { stageKey, steadyIndex } from "./walkthroughModel"

// v0.23.2, owner: "Right now, scrolling is a bit messy ... The scrolling
// should feel, you know, kind of better, maybe better animation for the
// transitioning between the screens." Which step is being read and which the
// stage shows, as one piece:
//
// - Scrolling: the step under the reading line, measured once per frame and
//   held until the line is clearly past a boundary, so nothing flickers.
// - Going to a step (a click on it, J / K, a step link): that step is the
//   one being read and staged at once, the story glides to it, and nothing
//   in between is ever shown. It stays the step until the owner scrolls away.

const SETTLE_MS = 140
/** How far the owner scrolls before a step he went to gives way to the one under the line. */
const HOLD_PX = 32
/** Where a step he went to comes to rest: this share of the column above it. */
const REST = 0.1

export function useStoryScroll(
  steps: WalkthroughStep[],
  story: RefObject<HTMLDivElement | null>,
  stepEls: RefObject<Map<string, HTMLDivElement>>,
  start: number,
) {
  const [reading, setReading] = useState(start)
  const [staged, setStaged] = useState(start)
  // The step he went to: `top` is where the story came to rest, null while it glides.
  const held = useRef<{ index: number; top: number | null } | null>(null)
  const stop = useRef<(() => void) | null>(null)
  const frame = useRef(0)

  const place = useCallback(
    (index: number, smooth: boolean) => {
      const el = stepEls.current.get(steps[index]?.id ?? "")
      const box = story.current
      if (!el || !box) return false
      stop.current?.()
      held.current = { index, top: null }
      const arrived = () => {
        held.current = { index, top: box.scrollTop }
        stop.current = null
      }
      const top = Math.max(0, el.offsetTop - box.clientHeight * REST)
      if (smooth) stop.current = glide(box, top, arrived)
      else {
        box.scrollTop = Math.min(top, box.scrollHeight - box.clientHeight)
        arrived()
      }
      return true
    },
    [steps, story, stepEls],
  )

  const go = useCallback(
    (id: string) => {
      const index = steps.findIndex((s) => s.id === id)
      if (index < 0 || !place(index, true)) return
      setReading(index)
      setStaged(index)
    },
    [place, steps],
  )

  /** J / K: one step from where he is going, not from where the glide happens to be. */
  const stepBy = (d: number) => {
    const n = Math.min(steps.length - 1, Math.max(0, (held.current?.index ?? reading) + d))
    if (steps[n]) go(steps[n].id)
  }

  // Open where the owner stopped.
  const opened = useRef(false)
  useLayoutEffect(() => {
    if (opened.current || steps.length === 0) return
    opened.current = true
    if (start > 0) place(start, false)
  }, [place, start, steps.length])

  const measure = useCallback(() => {
    frame.current = 0
    const box = story.current
    if (!box) return
    const h = held.current
    if (h) {
      if (h.top === null || Math.abs(box.scrollTop - h.top) < HOLD_PX) return
      held.current = null
    }
    const tops = steps.map((s) => stepEls.current.get(s.id)?.offsetTop ?? 0)
    const atEnd = box.scrollTop + box.clientHeight >= box.scrollHeight - 4
    setReading((now) => (atEnd ? steps.length - 1 : steadyIndex(tops, box.scrollTop, box.clientHeight, now)))
  }, [steps, story, stepEls])

  const onScroll = () => {
    if (!frame.current) frame.current = requestAnimationFrame(measure)
  }
  /** The owner took the scroll back (wheel, touch, the scrollbar): a glide in flight stops. */
  const onGrab = () => {
    if (!stop.current) return
    stop.current()
    stop.current = null
    held.current = null
    onScroll()
  }
  useEffect(
    () => () => {
      stop.current?.()
      cancelAnimationFrame(frame.current)
    },
    [],
  )

  // The stage follows the story: at once within the same file (it scrolls),
  // after scrolling settles when the stage changes what it shows.
  useEffect(() => {
    if (reading === staged || !steps[reading]) return
    const same = steps[staged] && stageKey(steps[staged]) === stageKey(steps[reading])
    if (same) {
      setStaged(reading)
      return
    }
    const t = window.setTimeout(() => setStaged(reading), SETTLE_MS)
    return () => window.clearTimeout(t)
  }, [reading, staged, steps])

  return { reading, staged, go, stepBy, onScroll, onGrab }
}
