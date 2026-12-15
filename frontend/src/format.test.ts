import { describe, expect, it } from "vitest"
import { splitTrailers, timeAgo } from "./format"

describe("timeAgo", () => {
  const now = new Date(2026, 11, 15, 21, 0, 0)
  const at = (y: number, mo: number, d: number, h = 12, mi = 0, s = 0) => new Date(y, mo, d, h, mi, s).toISOString()
  it("speaks like a person, then gives the date", () => {
    expect(timeAgo(at(2026, 11, 15, 20, 59, 40), now)).toBe("just now")
    expect(timeAgo(at(2026, 11, 15, 20, 55), now)).toBe("5 min ago")
    expect(timeAgo(at(2026, 11, 15, 18, 0), now)).toBe("3 h ago")
    expect(timeAgo(at(2026, 11, 14, 23, 0), now)).toBe("yesterday")
    expect(timeAgo(at(2026, 11, 11), now)).toBe("4 days ago")
    expect(timeAgo(at(2026, 10, 12), now)).toBe("12 Nov")
    expect(timeAgo(at(2025, 10, 12), now)).toBe("12 Nov 2025")
  })
})

describe("splitTrailers", () => {
  it("takes the last paragraph when every line is a trailer", () => {
    const body =
      "Why it changed.\n\nCo-Authored-By: Claude <noreply@anthropic.com>\nClaude-Session: https://claude.ai/x\n"
    expect(splitTrailers(body)).toEqual({
      text: "Why it changed.",
      trailers: [
        { key: "Co-Authored-By", value: "Claude <noreply@anthropic.com>" },
        { key: "Claude-Session", value: "https://claude.ai/x" },
      ],
    })
  })
  it("leaves a body without trailers alone", () => {
    expect(splitTrailers("Line one.\n\nNote: this is prose, and more\nthan one line.")).toEqual({
      text: "Line one.\n\nNote: this is prose, and more\nthan one line.",
      trailers: [],
    })
  })
  it("reads a body that is only trailers", () => {
    expect(splitTrailers("Signed-off-by: A <a@b>").trailers).toHaveLength(1)
  })
})
