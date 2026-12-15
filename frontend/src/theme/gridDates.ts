import { useSyncExternalStore } from "react"

// Appearance → "Dates in the history" (v0.24.0): "2 h ago" / "yesterday" /
// "12 Nov" by default, the exact minute on hover; "exact" is the pre-v0.24
// look (2026-12-14 20:58). Persisted under `pg.gridDates`; same store
// pattern as authorDiscs.ts.

export const GRID_DATES_KEY = "pg.gridDates"
export type GridDates = "relative" | "exact"

export function parseGridDates(raw: string | null): GridDates {
  return raw?.trim().toLowerCase() === "exact" ? "exact" : "relative"
}

function readStored(): GridDates {
  try {
    return parseGridDates(window.localStorage.getItem(GRID_DATES_KEY))
  } catch {
    return "relative"
  }
}

let current: GridDates = typeof window === "undefined" ? "relative" : readStored()
const listeners = new Set<() => void>()

export function getGridDates(): GridDates {
  return current
}

export function setGridDates(next: GridDates) {
  if (next === current) return
  current = next
  try {
    window.localStorage.setItem(GRID_DATES_KEY, next)
  } catch {
    // Storage refused: the choice still applies for this window.
  }
  for (const l of listeners) l()
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

export function useGridDates(): GridDates {
  return useSyncExternalStore(subscribe, getGridDates, () => "relative" as const)
}
