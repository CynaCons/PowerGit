export function formatBytes(n: number): string {
  if (n < 1024) return `${n} B`
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`
  return `${(n / (1024 * 1024)).toFixed(1)} MB`
}

/**
 * v0.24.0: how long ago, the way a person says it ("just now", "5 min ago",
 * "3 h ago", "yesterday", "4 days ago"), then the date once it is over a
 * week old ("12 Nov", with the year when it is not this year's).
 */
export function timeAgo(iso: string, now: Date = new Date()): string {
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return iso
  const s = Math.round((now.getTime() - d.getTime()) / 1000)
  if (s < 45) return "just now"
  const m = Math.round(s / 60)
  if (m < 60) return `${m} min ago`
  const h = Math.round(m / 60)
  const sameDay = d.toDateString() === now.toDateString()
  if (h < 24 && sameDay) return `${h} h ago`
  const midnight = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime()
  const days = Math.ceil((midnight - d.getTime()) / 86_400_000)
  if (days <= 1) return "yesterday"
  if (days < 7) return `${days} days ago`
  const month = d.toLocaleString("en-GB", { month: "short" })
  return d.getFullYear() === now.getFullYear()
    ? `${d.getDate()} ${month}`
    : `${d.getDate()} ${month} ${d.getFullYear()}`
}

/** The exact local time, for a tooltip: 2026-12-14 20:58. */
export function exactTime(iso: string): string {
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return iso.replace("T", " ").slice(0, 16)
  const pad = (n: number) => String(n).padStart(2, "0")
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}`
}

export type Trailer = { key: string; value: string }

/**
 * v0.24.0: a commit body split into its text and its trailers (the
 * "Key: value" lines git appends at the end: Co-authored-by,
 * Signed-off-by, a session link). Only a last paragraph made entirely of
 * such lines counts, as git's own interpret-trailers reads it.
 */
export function splitTrailers(body: string): { text: string; trailers: Trailer[] } {
  const trimmed = body.replace(/\s+$/, "")
  const cut = trimmed.lastIndexOf("\n\n")
  const last = cut < 0 ? trimmed : trimmed.slice(cut + 2)
  const lines = last.split("\n").filter((l) => l.trim() !== "")
  const re = /^([A-Za-z][A-Za-z0-9-]*):\s+(.+)$/
  if (lines.length === 0 || !lines.every((l) => re.test(l))) return { text: trimmed, trailers: [] }
  const trailers = lines.map((l) => {
    const m = re.exec(l)!
    return { key: m[1], value: m[2].trim() }
  })
  return { text: cut < 0 ? "" : trimmed.slice(0, cut), trailers }
}
