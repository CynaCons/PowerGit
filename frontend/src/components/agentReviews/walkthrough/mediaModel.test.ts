import { describe, expect, it } from "vitest"
import { htmlDocument, PAGE_SANDBOX, pageSlot, pageUrl } from "./mediaModel"
import { shortName, stageKey } from "./walkthroughModel"
import type { WalkthroughStep } from "../../../engine"

const step = (kind: WalkthroughStep["kind"]): WalkthroughStep => ({
  id: "s4",
  title: "t",
  body: "",
  kind,
  actor: null,
  edge: null,
  file: null,
  lines: null,
  focus: null,
  anchor: null,
  callouts: null,
  call: null,
})

describe("walkthrough media", () => {
  it("wraps the agent's page with a CSP that runs its own scripts but allows no network", () => {
    const doc = htmlDocument("<p>hi</p>", "dark")
    expect(doc).toContain("default-src 'none'; script-src 'unsafe-inline' 'unsafe-eval'")
    expect(doc).not.toContain("connect-src")
    expect(PAGE_SANDBOX).toBe("allow-scripts")
    expect(doc).toContain('<meta name="color-scheme" content="dark">')
    expect(doc).toContain("<body><p>hi</p></body>")
  })

  it("gives each picture and page its own stage", () => {
    expect(stageKey(step("image"))).toBe("media:s4")
    expect(stageKey(step("html"))).toBe("media:s4")
    expect(shortName(step("image"))).toBe("Image")
    expect(shortName(step("html"))).toBe("View")
  })

  it("loads a keyed page from the engine's page route, and a diff step gets its own stage", () => {
    const s = { ...step("html"), html: { html: "<canvas></canvas>", height: null, caption: null, key: "k".repeat(32) } }
    expect(pageUrl("http://127.0.0.1:7733", "/repos/r1", "w 1", s, "dark")).toBe(
      `http://127.0.0.1:7733/repos/r1/walkthroughs/w%201/pages/s4?key=${"k".repeat(32)}&mode=dark`,
    )
    expect(pageUrl("http://x", "/repos/r1", "w", step("html"), "light")).toBeNull()
    expect(pageSlot("s4")).toBe("page:s4")
    const d = {
      ...step("diff"),
      diff: { file: "src/pay.ts", from: null, to: "b".repeat(40), text: "", added: 1, removed: 0 },
    }
    expect(stageKey(d)).toBe("diff:s4")
    expect(shortName(d)).toBe("pay.ts · diff")
  })
})
