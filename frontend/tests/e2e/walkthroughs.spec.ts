import { expect, test } from "@playwright/test"
import { mkdirSync, writeFileSync } from "node:fs"
import { basename, join } from "node:path"
import { ENGINE_URL, engineHeaders } from "../engine"
import { commit, currentRepoPath, makeRepo, openRepoOnEngine, removeRepo, write } from "../repoFixture"

// v0.23.0, owner: "I want to understand how a feature works, but ideally I
// wouldn't go myself checking the code directly ... the agent can show me
// code snippets one after the other with a bit of an explanation", then on
// the design: "This is very good. You can build it and release it." An agent
// opens a walkthrough pinned to a commit; the owner reads it as a story beside
// its code, follows a step link, asks about a step and reads the answer.

async function api<T>(path: string, init: RequestInit = {}): Promise<T> {
  const res = await fetch(`${ENGINE_URL}${path}`, {
    ...init,
    headers: engineHeaders({ "Content-Type": "application/json" }),
  })
  if (!res.ok) throw new Error(`${path}: http ${res.status} ${await res.text()}`)
  const text = await res.text()
  return (text ? JSON.parse(text) : null) as T
}

const ROUTES = `import { save } from "./store"

export function handle(req: { path: string; body: string }) {
  if (req.path !== "/notes") return { status: 404 }
  const note = JSON.parse(req.body)
  if (!note.title) return { status: 400 }
  const id = save(note)
  return { status: 201, id }
}
`
const STORE = `const notes = new Map<number, unknown>()
let next = 1

export function save(note: unknown): number {
  const id = next++
  notes.set(id, note)
  return id
}
`

test.describe("walkthroughs", () => {
  let previous: string | null = null
  test.beforeAll(async () => {
    previous = await currentRepoPath()
  })
  test.afterAll(async () => {
    await openRepoOnEngine(previous ?? process.cwd())
  })

  test("a walkthrough reads as a story beside its code, and answers a question on a step", async ({ page }) => {
    test.setTimeout(120_000)
    await page.setViewportSize({ width: 1440, height: 900 })
    const dir = makeRepo("pg-walkthrough-")
    mkdirSync(join(dir, "src"), { recursive: true })
    write(dir, "src/routes.ts", ROUTES)
    write(dir, "src/store.ts", STORE)
    commit(dir, "notes: save a note")
    try {
      const { id: repoId } = await api<{ id: string }>("/repos/open", {
        method: "POST",
        body: JSON.stringify({ path: dir }),
      })
      await page.goto(`/?repo=${repoId}`)
      await expect(page.getByTestId("status-branch")).toHaveText("main", { timeout: 30_000 })
      const walk = await api<{ id: string }>(`/repos/${repoId}/walkthroughs`, {
        method: "POST",
        body: JSON.stringify({
          title: "How a note gets saved",
          question: "What happens when the app posts a note?",
          answer: "The route checks the note, then the store gives it an id ([[s3]]).",
          agent: "notes-guide",
          actors: ["client", "routes", "store"],
          steps: [
            {
              title: "The client posts a note",
              body: "A POST to `/notes` with a JSON body.",
              kind: "call",
              edge: { from: "client", to: "routes", label: "POST /notes" },
              call: {
                request: 'POST /notes\n{"title":"Groceries"}',
                responses: [{ label: "201", body: '{"id":1}' }],
                source: "tests/notes.test.ts",
                lang: "http",
              },
            },
            {
              title: "The route refuses a note without a title",
              body: "Anything but `/notes` is a 404; a note without a title is a 400.",
              kind: "code",
              actor: "routes",
              file: "src/routes.ts",
              lines: [3, 9],
              focus: [[5, 6]],
              callouts: [{ line: 6, body: "No title, no note." }],
            },
            {
              title: "The store hands out the next id",
              body: "Ids count up from 1. Back in [[s2]] the route returns it.",
              kind: "code",
              actor: "store",
              edge: { from: "routes", to: "store", label: "save(note)" },
              file: "src/store.ts",
              lines: [4, 8],
              focus: [[5, 5]],
            },
          ],
        }),
      })

      // The inbox names it a walkthrough and counts its steps.
      await page.getByTestId("agent-reviews-button").click()
      const row = page
        .getByTestId("agent-review-row")
        .filter({ hasText: "How a note gets saved" })
        .filter({ hasText: basename(dir) })
      await expect(row).toContainText("Walkthrough")
      await expect(row).toContainText("3 steps")
      await row.click()

      const screen = page.getByTestId("walkthrough-screen")
      await expect(screen).toBeVisible()
      await expect(page.getByTestId("walkthrough-intro")).toContainText("What happens when the app posts a note?")
      await expect(page.getByTestId("walkthrough-step")).toHaveCount(3)
      await expect(page.getByTestId("walkthrough-route-step")).toHaveCount(3)

      // Step 1 is a call: the stage shows the agent's report, marked as such.
      await expect(screen).toHaveAttribute("data-staged", "s1")
      await expect(page.getByTestId("walkthrough-reported")).toContainText("Reported by notes-guide")

      // J moves to step 2: the stage shows the file with the lit lines.
      await page.keyboard.press("j")
      await expect(screen).toHaveAttribute("data-staged", "s2")
      const stage = page.getByTestId("walkthrough-stage")
      await expect(stage).toHaveAttribute("data-stage", "file:src/routes.ts")
      await expect(stage.locator('[data-line="6"]')).toHaveAttribute("data-lit", "true")
      await expect(stage.locator('[data-line="2"]')).toHaveAttribute("data-lit", "false")
      await expect(stage.locator('[data-line="6"]')).toContainText("status: 400")
      await expect(stage.getByTestId("walkthrough-gutter-callout")).toHaveText("1")

      // A step link in the answer jumps to that step.
      await page.getByTestId("walkthrough-intro").getByTestId("markdown-step-link").click()
      await expect(screen).toHaveAttribute("data-staged", "s3")
      await expect(stage).toHaveAttribute("data-stage", "file:src/store.ts")
      await expect(stage.locator('[data-line="5"]')).toHaveAttribute("data-lit", "true")

      // v0.23.2, owner: "I don't need to click on the one at the top. It can
      // be read-only. I would prefer to click on the steps on the left." The
      // progress line only shows where he is; a click on it goes nowhere.
      const routeStep = (id: string) => page.locator(`[data-testid="walkthrough-route-step"][data-step="${id}"]`)
      await expect(routeStep("s3")).toHaveAttribute("aria-current", "step")
      await expect(page.getByTestId("walkthrough-route-count")).toHaveText("Step 3 of 3")
      await routeStep("s1").click({ force: true })
      await expect(page.getByTestId("walkthrough-route").locator("button, a, [tabindex]")).toHaveCount(0)
      await expect(screen).toHaveAttribute("data-staged", "s3")

      // A click on step 2 of the story goes to it: read, staged, and marked above.
      const step2 = page.locator('[data-testid="walkthrough-step"][data-step="s2"]')
      await step2.getByTestId("walkthrough-step-head").click()
      await expect(screen).toHaveAttribute("data-staged", "s2")
      await expect(screen).toHaveAttribute("data-reading", "s2")
      await expect(step2).toHaveAttribute("data-active", "true")
      await expect(routeStep("s2")).toHaveAttribute("aria-current", "step")
      await expect(stage).toHaveAttribute("data-stage", "file:src/routes.ts")

      // The keyboard does the same from a step's heading.
      const step1 = page.locator('[data-testid="walkthrough-step"][data-step="s1"]')
      await step1.getByTestId("walkthrough-step-head").focus()
      await page.keyboard.press("Enter")
      await expect(screen).toHaveAttribute("data-staged", "s1")
      await step2.locator("p").first().click()
      await expect(screen).toHaveAttribute("data-staged", "s2")

      // Ask about step 2; the agent answers under the question.
      await step2.getByTestId("walkthrough-ask").click()
      await page.getByTestId("walkthrough-ask-input").fill("Why not a 422 here?")
      await page.getByTestId("walkthrough-ask-send").click()
      const question = step2.getByTestId("walkthrough-question")
      await expect(question).toHaveAttribute("data-open", "true")
      await expect(page.getByTestId("walkthrough-route-question")).toHaveCount(1)
      const review = await api<{ comments: { id: string }[] }>(`/repos/${repoId}/agent-reviews/${walk.id}`)
      const cid = review.comments.at(-1)!.id
      await api(`/repos/${repoId}/walkthroughs/${walk.id}/questions/${cid}/answers`, {
        method: "POST",
        body: JSON.stringify({ body: "The client only checks for 400; see [[s1]].", author: "notes-guide" }),
      })
      await expect(question).toHaveAttribute("data-open", "false", { timeout: 10_000 })
      await expect(question.getByTestId("walkthrough-answer")).toContainText("The client only checks for 400")
      await expect(page.getByTestId("walkthrough-route-question")).toHaveCount(0)

      // Reading to the end marks it read.
      await page.keyboard.press("j")
      await expect(screen).toHaveAttribute("data-reading", "s3")
      await expect
        .poll(async () => (await api<{ unread: boolean }>(`/repos/${repoId}/agent-reviews/${walk.id}`)).unread, {
          timeout: 10_000,
        })
        .toBe(false)

      // Narrow, the story becomes a notebook: each code step carries its code.
      await page.setViewportSize({ width: 900, height: 900 })
      await expect(screen).toHaveAttribute("data-notebook", "true")
      await expect(page.getByTestId("walkthrough-stage")).toHaveCount(0)
      await expect(step2.getByTestId("walkthrough-code").locator('[data-line="6"]')).toHaveAttribute("data-lit", "true")
    } finally {
      await removeRepo(dir)
    }
  })

  // v0.23.1, owner: "can we also enable agents to embed HTML or images in the
  // walkthrough?" A picture from the repository and a page the agent wrote
  // show on the stage; the page runs without scripts.
  test("an image step shows its picture and an html step its page, running its own scripts", async ({ page }) => {
    test.setTimeout(120_000)
    await page.setViewportSize({ width: 1440, height: 900 })
    const dir = makeRepo("pg-walkthrough-media-")
    const png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII="
    writeFileSync(join(dir, "shot.png"), Buffer.from(png, "base64"))
    commit(dir, "a screenshot")
    try {
      const { id: repoId } = await api<{ id: string }>("/repos/open", {
        method: "POST",
        body: JSON.stringify({ path: dir }),
      })
      await page.goto(`/?repo=${repoId}`)
      await expect(page.getByTestId("status-branch")).toHaveText("main", { timeout: 30_000 })
      await api(`/repos/${repoId}/walkthroughs`, {
        method: "POST",
        body: JSON.stringify({
          title: "What the page looks like",
          answer: "Two pictures say it.",
          agent: "notes-guide",
          steps: [
            {
              title: "The saved state",
              body: "A screenshot from the repository.",
              kind: "image",
              image: { file: "shot.png", alt: "The saved note", caption: "After saving" },
            },
            {
              title: "The three states",
              body: "Side by side.",
              kind: "html",
              html: {
                html: '<table><tr><td id="cell">saved</td></tr></table><script>document.body.dataset.ran = "yes"</script>',
                height: 240,
                caption: "States",
              },
            },
          ],
        }),
      })
      await page.getByTestId("agent-reviews-button").click()
      await page.getByTestId("agent-review-row").filter({ hasText: "What the page looks like" }).click()
      const screen = page.getByTestId("walkthrough-screen")
      const stage = page.getByTestId("walkthrough-stage")
      await expect(stage).toHaveAttribute("data-stage", "media:s1")
      const img = stage.getByTestId("walkthrough-image").locator("img")
      await expect(img).toHaveAttribute("alt", "The saved note")
      await expect(img).toHaveAttribute("src", /^blob:/)
      await expect.poll(() => img.evaluate((el: HTMLImageElement) => el.naturalWidth)).toBe(1)
      await expect(stage).toContainText("After saving")

      await page.keyboard.press("j")
      await expect(screen).toHaveAttribute("data-staged", "s2")
      const frame = stage.getByTestId("walkthrough-html").locator("iframe")
      // v0.25.0: the page runs its own scripts, in an opaque origin, loaded from the engine's page route.
      await expect(frame).toHaveAttribute("sandbox", "allow-scripts")
      await expect(frame).toHaveAttribute("src", /\/walkthroughs\/[^/]+\/pages\/s2\?key=[0-9a-f]{32}&mode=/)
      await expect(page.frameLocator('[data-testid="walkthrough-html"] iframe').locator("#cell")).toHaveText("saved")
      await expect(page.frameLocator('[data-testid="walkthrough-html"] iframe').locator("body")).toHaveAttribute(
        "data-ran",
        "yes",
      )
      // No same-origin: the app cannot reach into the page, nor the page into the app.
      expect(await frame.evaluate((el: HTMLIFrameElement) => el.contentDocument)).toBeNull()
    } finally {
      await removeRepo(dir)
    }
  })

  // v0.25.0, owner: "In powergit for walkthrough we should also support normal
  // diff views on the right side. Any sort of HTML canvas would be good too."
  // A diff step shows git's diff of one file in the stage's diff view; an HTML
  // step draws on a canvas with its own script, and cannot reach the network.
  test("a diff step shows git's diff on the stage, and an html step draws on a live canvas", async ({ page }) => {
    test.setTimeout(120_000)
    await page.setViewportSize({ width: 1440, height: 900 })
    const dir = makeRepo("pg-walkthrough-diff-")
    mkdirSync(join(dir, "src"), { recursive: true })
    write(dir, "src/store.ts", STORE)
    commit(dir, "store")
    write(
      dir,
      "src/store.ts",
      STORE.replace("  const id = next++\n", '  if (!note) throw new Error("empty note")\n  const id = next++\n'),
    )
    commit(dir, "store: refuse an empty note")
    try {
      const { id: repoId } = await api<{ id: string }>("/repos/open", {
        method: "POST",
        body: JSON.stringify({ path: dir }),
      })
      await page.goto(`/?repo=${repoId}`)
      await expect(page.getByTestId("status-branch")).toHaveText("main", { timeout: 30_000 })
      await api(`/repos/${repoId}/walkthroughs`, {
        method: "POST",
        body: JSON.stringify({
          title: "Why an empty note fails",
          answer: "The store refuses it.",
          agent: "notes-guide",
          steps: [
            {
              title: "The store now refuses an empty note",
              body: "The last commit added the guard.",
              kind: "diff",
              diff: { file: "src/store.ts" },
            },
            {
              title: "Notes saved per hour",
              body: "Drawn live.",
              kind: "html",
              html: {
                html:
                  '<canvas id="c" width="200" height="80"></canvas><script>' +
                  'const x = document.getElementById("c").getContext("2d"); x.fillStyle = "rgb(255,0,0)"; x.fillRect(0, 0, 200, 80);' +
                  'document.body.dataset.drawn = "yes";' +
                  'fetch("https://example.com/").then(() => (document.body.dataset.net = "yes"), () => (document.body.dataset.net = "blocked"))' +
                  "</script>",
                caption: "A canvas",
              },
            },
          ],
        }),
      })
      await page.getByTestId("agent-reviews-button").click()
      await page.getByTestId("agent-review-row").filter({ hasText: "Why an empty note fails" }).click()
      const screen = page.getByTestId("walkthrough-screen")
      const stage = page.getByTestId("walkthrough-stage")
      await expect(stage).toHaveAttribute("data-stage", "diff:s1")
      await expect(stage).toContainText("store.ts")
      await expect(stage.getByTestId("walkthrough-diff-range")).toHaveText(/^[0-9a-f]{7} → [0-9a-f]{7}$/)
      await expect(stage).toContainText("+1 −0")
      const added = stage.getByTestId("walkthrough-diff").locator(".diff-row-added")
      await expect(added).toHaveCount(1)
      await expect(added).toContainText('if (!note) throw new Error("empty note")')

      await page.keyboard.press("j")
      await expect(screen).toHaveAttribute("data-staged", "s2")
      const inner = page.frameLocator('[data-testid="walkthrough-html"] iframe')
      await expect(inner.locator("body")).toHaveAttribute("data-drawn", "yes")
      await expect(inner.locator("body")).toHaveAttribute("data-net", "blocked")
      // The canvas really drew: its pixels on the screen are red.
      const box = await stage.getByTestId("walkthrough-html").locator("iframe").boundingBox()
      const shot = await page.screenshot({ clip: { x: box!.x + 30, y: box!.y + 30, width: 20, height: 20 } })
      const red = await page.evaluate(async (b64) => {
        const img = new Image()
        img.src = `data:image/png;base64,${b64}`
        await img.decode()
        const c = document.createElement("canvas")
        c.width = img.width
        c.height = img.height
        const g = c.getContext("2d")!
        g.drawImage(img, 0, 0)
        const [r, gr, bl] = g.getImageData(c.width / 2, c.height / 2, 1, 1).data
        return r > 200 && gr < 60 && bl < 60
      }, shot.toString("base64"))
      expect(red).toBe(true)

      // The notebook shows the diff inline too.
      await page.setViewportSize({ width: 900, height: 900 })
      await expect(screen).toHaveAttribute("data-notebook", "true")
      await expect(
        page.getByTestId("walkthrough-step").first().getByTestId("walkthrough-diff").locator(".diff-row-added"),
      ).toHaveCount(1)
    } finally {
      await removeRepo(dir)
    }
  })
})
