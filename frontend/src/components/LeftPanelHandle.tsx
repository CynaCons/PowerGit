import { useState } from "react"
import { SplitHandle } from "./SplitHandle"

// v0.24.1, owner: "left side panel is not resizable in the tree view". The
// branch tree was a fixed 240 px card; it now has a drag handle on its right
// edge (in the desk gap, quiet until hovered), double-click or Home resets,
// and the width is remembered across sessions like the bottom file column.

const KEY = "pg.leftPanelWidth"
export const DEFAULT_LEFT_WIDTH = 240
const MIN = 160
const MAX_RATIO = 0.5

export function readLeftWidth(): number {
  try {
    const n = Number(window.localStorage.getItem(KEY))
    return Number.isFinite(n) && n >= MIN ? n : DEFAULT_LEFT_WIDTH
  } catch {
    return DEFAULT_LEFT_WIDTH
  }
}

/** The tree card's width and the handle that sets it (CSS var --pg-left-width on the card). */
export function useLeftPanelWidth(panel: React.RefObject<HTMLDivElement | null>) {
  const [width, setWidth] = useState(readLeftWidth)
  const handle = (
    <SplitHandle
      testid="left-panel-handle"
      quiet
      value={width}
      defaultValue={DEFAULT_LEFT_WIDTH}
      min={MIN}
      maxRatio={MAX_RATIO}
      getContainerWidth={() => panel.current?.parentElement?.clientWidth ?? window.innerWidth}
      onChange={(w) => panel.current?.style.setProperty("--pg-left-width", `${w}px`)}
      onCommit={(w) => {
        setWidth(w)
        try {
          window.localStorage.setItem(KEY, String(Math.round(w)))
        } catch {
          // Storage off (private mode, quota): the width lasts this session.
        }
      }}
    />
  )
  return { width, handle }
}
