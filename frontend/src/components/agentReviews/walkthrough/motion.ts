// v0.23.2, owner: "scrolling is a bit messy ... It's not very clean, not very
// smooth. So please maybe work on the smoothness." One easing and one set of
// durations for the whole walkthrough, and a scroll that is ours rather than
// the browser's: it can be retargeted mid-flight (a second J), it tells its
// caller when it arrived, and it lasts as long as the distance deserves.

/** The curve every transition of the walkthrough uses: quick to start, slow to land. */
export const EASE = "cubic-bezier(0.22, 1, 0.36, 1)"
/** Colour and opacity changes (the active step, lit lines, the progress line). */
export const TONE_MS = 260
/** The stage's crossfade from one file (or call, or view) to the next. */
export const FADE_MS = 240

export const reducedMotion = () => window.matchMedia?.("(prefers-reduced-motion: reduce)").matches ?? false

/** How long a scroll of `px` takes: short hops are quick, long ones never drag. */
export const glideMs = (px: number) => Math.round(Math.min(520, Math.max(220, 180 + Math.sqrt(Math.abs(px)) * 9)))

const easeOut = (t: number) => 1 - Math.pow(1 - t, 3)

/**
 * Scrolls `box` to `top`, eased, and calls `done` on arrival. Returns a
 * function that stops it where it is (without calling `done`). With reduced
 * motion, or no distance to cover, it arrives at once.
 */
export function glide(box: HTMLElement, top: number, done?: () => void): () => void {
  const from = box.scrollTop
  const to = Math.max(0, Math.min(top, box.scrollHeight - box.clientHeight))
  if (Math.abs(to - from) < 1 || reducedMotion()) {
    box.scrollTop = to
    done?.()
    return () => {}
  }
  const ms = glideMs(to - from)
  const t0 = performance.now()
  let frame = 0
  const tick = (now: number) => {
    const t = Math.min(1, (now - t0) / ms)
    box.scrollTop = from + (to - from) * easeOut(t)
    if (t < 1) frame = requestAnimationFrame(tick)
    else done?.()
  }
  frame = requestAnimationFrame(tick)
  return () => cancelAnimationFrame(frame)
}
