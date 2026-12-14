import { describe, expect, it } from "vitest"
import { htmlDocument } from "./mediaModel"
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
  it("wraps the agent's page with a CSP that allows no network or scripts", () => {
    const doc = htmlDocument("<p>hi</p>", "dark")
    expect(doc).toContain("default-src 'none'; img-src data:; style-src 'unsafe-inline'")
    expect(doc).not.toContain("script-src")
    expect(doc).toContain('<meta name="color-scheme" content="dark">')
    expect(doc).toContain("<body><p>hi</p></body>")
  })

  it("gives each picture and page its own stage", () => {
    expect(stageKey(step("image"))).toBe("media:s4")
    expect(stageKey(step("html"))).toBe("media:s4")
    expect(shortName(step("image"))).toBe("Image")
    expect(shortName(step("html"))).toBe("View")
  })
})
