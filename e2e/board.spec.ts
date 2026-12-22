import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";
import type { Locator, Page } from "@playwright/test";
import { owner } from "./fake-github";
import { expect, shoot, test } from "./fixtures";
import { openIssue, setIssueState } from "./webhook";

test.describe.configure({ mode: "serial" });

// The board polls every 30 s. The page clock jumps over one poll, so the run does not wait for it.
const ONE_POLL = "00:31";

const lane = (page: Page, name: string) =>
  page.getByRole("region", { name: `${name} column` });
const card = (scope: Page | Locator, title: string) =>
  scope.getByRole("button", { name: new RegExp(title) });
const order = (scope: Locator) =>
  scope
    .locator("[data-issue-id]")
    .evaluateAll((els) => els.map((e) => (e as HTMLElement).dataset.issueId));
const savedMove = (page: Page) =>
  page.waitForResponse(
    (r) =>
      r.url().includes("/api/board/cards/") &&
      r.request().method() === "PUT" &&
      r.ok(),
  );

/** Picks a card up with Space, moves it one column right and drops it with Space. */
async function moveRight(page: Page, title: string) {
  const picked = card(lane(page, "Inbox"), title);
  await picked.focus();
  await page.keyboard.press("Space");
  await expect(picked).toHaveAttribute("aria-pressed", "true");
  // dnd-kit listens for the arrow keys only from the task after the pickup, so an early press can go unheard.
  await expect(async () => {
    await page.keyboard.press("ArrowRight");
    await expect(card(lane(page, "Next"), title)).toBeVisible({
      timeout: 1000,
    });
  }).toPass({ timeout: 10_000 });
  const saved = savedMove(page);
  await page.keyboard.press("Space");
  await saved;
}

test("cards move by mouse and keyboard, and filters and the panel work", async ({
  page,
}) => {
  // Diagnostics for a CI-only failure of the mouse drag below.
  const t0 = Date.now();
  const at = () => `+${Date.now() - t0}ms`;
  let dragWindow = false;
  page.on("requestfailed", (r) =>
    console.log(
      `[diag ${at()}] requestfailed ${r.method()} ${r.url()} ${r.failure()?.errorText}`,
    ),
  );
  page.on("response", (r) => {
    if (r.status() < 200 || r.status() > 299)
      console.log(
        `[diag ${at()}] response ${r.status()} ${r.request().method()} ${r.url()}`,
      );
  });
  page.on("console", (m) =>
    console.log(`[diag ${at()}] console ${m.type()} ${m.text()}`),
  );
  page.on("request", (r) => {
    if (dragWindow && r.url().includes("/api/board"))
      console.log(`[diag ${at()}] drag request ${r.method()} ${r.url()}`);
  });
  try {
    await page.goto("/board");
    await expect(
      page.getByRole("heading", { name: "Board", level: 1 }),
    ).toBeVisible();
    const inbox = lane(page, "Inbox");
    for (const title of [
      "The export button does nothing",
      "Plan the next release",
      "Cannot save my settings",
      "Login page is slow",
      "Wrong total on the invoice",
    ]) {
      await expect(card(inbox, title)).toBeVisible();
    }
    // A pull request is never a card.
    await expect(card(page, "Bump a dependency")).toHaveCount(0);

    await moveRight(page, "Login page is slow");
    // The lane row scrolls inside main, so the page itself never scrolls sideways and the row starts at the heading.
    const widths = await page.evaluate(() => ({
      scroll: document.documentElement.scrollWidth,
      client: document.documentElement.clientWidth,
    }));
    expect(widths.scroll).toBe(widths.client);
    const row = inbox.locator("xpath=../..");
    const heading = page.getByRole("heading", { name: "Board", level: 1 });
    expect((await row.boundingBox())!.x).toBe((await heading.boundingBox())!.x);

    await moveRight(page, "The export button does nothing");
    const next = lane(page, "Next");
    const [top, bottom] = await order(next);
    expect([top, bottom].sort()).toEqual(["9101", "9201"]);

    // Drag a card from the Inbox to the gap between the two cards in Next.
    const dragged = card(inbox, "Wrong total on the invoice");
    const from = (await dragged.boundingBox())!;
    const lower = (await next
      .locator(`[data-issue-id="${bottom}"]`)
      .boundingBox())!;
    await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
    console.log(
      `[diag ${at()}] from ${JSON.stringify(from)} lower ${JSON.stringify(lower)} order ${JSON.stringify([top, bottom])}`,
    );
    dragWindow = true;
    await page.mouse.down();
    await page.mouse.move(lower.x + lower.width / 2, lower.y + 4, {
      steps: 10,
    });
    console.log(
      `[diag ${at()}] before up: next ${JSON.stringify(await order(next))} inbox ${JSON.stringify(await order(inbox))}`,
    );
    const saved = savedMove(page);
    await page.mouse.up();
    await saved;
    dragWindow = false;
    await expect.poll(() => order(next)).toEqual([top, "9202", bottom]);
    await page.reload();
    await expect
      .poll(() => order(lane(page, "Next")))
      .toEqual([top, "9202", bottom]);
    await expect(page).not.toHaveURL(/issue=/);

    // Clicking a card opens its panel, and Escape closes it.
    await card(lane(page, "Inbox"), "Plan the next release").click();
    await expect(page).toHaveURL(/[?&]issue=9102/);
    await expect(
      page
        .getByRole("region", { name: "Issue alpha #2" })
        .getByRole("heading", { name: "Plan the next release" }),
    ).toBeVisible();
    await page.keyboard.press("Escape");
    await expect(page).not.toHaveURL(/issue=/);
    await shoot(page, "board");

    // The Repos and Labels filters land in the URL and survive a reload.
    await page.getByRole("button", { name: /^Repos/ }).click();
    await page
      .getByRole("group", { name: "Repos" })
      .getByRole("checkbox", { name: "alpha" })
      .check();
    await page.keyboard.press("Escape");
    await page.getByRole("button", { name: /^Labels/ }).click();
    await page
      .getByRole("group", { name: "Labels" })
      .getByRole("checkbox", { name: "bug" })
      .check();
    await page.keyboard.press("Escape");
    await expect(page).toHaveURL(/[?&]repos=501(&|$)/);
    await expect(page).toHaveURL(/[?&]labels=bug(&|$)/);
    await page.reload();
    await expect(card(page, "The export button does nothing")).toBeVisible();
    await expect(card(page, "Plan the next release")).toHaveCount(0);
    await expect(card(page, "Login page is slow")).toHaveCount(0);
    await shoot(page, "board-filtered");
  } catch (err) {
    const apiLog = join(
      process.env.E2E_OUTPUT_DIR ?? "",
      "..",
      "logs",
      "api.log",
    );
    if (existsSync(apiLog))
      console.log(
        `[diag] api log tail:\n${readFileSync(apiLog, "utf8").split(/\r?\n/).slice(-80).join("\n")}`,
      );
    throw err;
  }
});

test("a closed issue moves to Done within one poll and back when reopened", async ({
  page,
}) => {
  await page.clock.install();
  await page.goto("/board");
  await expect(
    card(lane(page, "Inbox"), "Plan the next release"),
  ).toBeVisible();

  await setIssueState("alpha", 2, "closed");
  await page.clock.fastForward(ONE_POLL);
  const closed = card(lane(page, "Done"), "Plan the next release");
  await expect(closed).toBeVisible();
  await expect(closed).toContainText("Closed");
  await expect(card(lane(page, "Inbox"), "Plan the next release")).toHaveCount(
    0,
  );

  await setIssueState("alpha", 2, "open");
  await page.clock.fastForward(ONE_POLL);
  await expect(
    card(lane(page, "Inbox"), "Plan the next release"),
  ).toBeVisible();
  await expect(card(lane(page, "Done"), "Plan the next release")).toHaveCount(
    0,
  );
});

test("while the API restarts the board keeps its cards and says it is reconnecting", async ({
  page,
  guard,
}) => {
  guard.allow(/ERR_CONNECTION_REFUSED/);
  const boardCall = /\/api\/board(\?|$)/;
  await page.clock.install();
  await page.goto("/board");
  const kept = card(lane(page, "Inbox"), "Plan the next release");
  await expect(kept).toBeVisible();
  const note = page.getByText("Reconnecting to the server...");
  await expect(note).toHaveCount(0);
  const headingTop = async () =>
    (await page
      .getByRole("heading", { name: "Board", level: 1 })
      .boundingBox())!.y;
  const laneTop = async () => (await lane(page, "Inbox").boundingBox())!.y;
  const before = [await headingTop(), await laneTop()];

  await page.route(boardCall, (route) => route.abort("connectionrefused"));
  await page.clock.fastForward(ONE_POLL);
  await expect(note).toBeVisible();
  await expect(kept).toBeVisible();
  await expect(page.getByText("Could not load the board.")).toHaveCount(0);
  expect([await headingTop(), await laneTop()]).toEqual(before);
  await shoot(page, "board-reconnecting");

  await page.unroute(boardCall);
  await page.clock.fastForward(ONE_POLL);
  await expect(note).toHaveCount(0);
  await expect(kept).toBeVisible();
});

test("a long lane scrolls inside the window, and the lane row scrolls sideways on screen", async ({
  page,
}) => {
  const now = new Date().toISOString();
  for (let n = 1; n <= 45; n++) {
    await openIssue({
      id: 9300 + n,
      repo: "gamma",
      number: n,
      title: `Long lane card ${n}`,
      body: "One of many.",
      state: "open",
      author: owner,
      labels: [],
      pullRequest: false,
      createdAt: now,
      updatedAt: now,
      closedAt: null,
    });
  }
  await page.goto("/board");
  const inbox = lane(page, "Inbox");
  await expect(card(inbox, "Long lane card 45")).toBeAttached();
  const row = inbox.locator("xpath=../..");
  const list = inbox.locator("[data-issue-id]").first().locator("xpath=..");
  const box = (l: Locator) =>
    l.evaluate((e) => ({
      scrollWidth: e.scrollWidth,
      clientWidth: e.clientWidth,
      scrollHeight: e.scrollHeight,
      clientHeight: e.clientHeight,
      scrollLeft: e.scrollLeft,
      scrollTop: e.scrollTop,
      bottom: e.getBoundingClientRect().bottom,
    }));

  // The page never scrolls on a wide screen. The row and its scrollbar end inside the window, and the long lane scrolls its own cards.
  const doc = await page.evaluate(() => ({
    height: document.documentElement.scrollHeight,
    viewport: window.innerHeight,
  }));
  expect(doc.height).toBe(doc.viewport);
  const wide = await box(row);
  expect(wide.bottom).toBeLessThanOrEqual(doc.viewport);
  expect(wide.scrollWidth).toBeGreaterThan(wide.clientWidth);
  const inner = await box(list);
  expect(inner.scrollHeight).toBeGreaterThan(inner.clientHeight);
  await expect(inbox.getByRole("heading", { name: "Inbox" })).toBeInViewport();
  await shoot(page, "board-long-lane");

  // A card held near the bottom of the long lane scrolls the lane, and near the right edge it scrolls the row.
  const first = card(inbox, "Long lane card");
  const from = (await first.first().boundingBox())!;
  const listBox = (await list.boundingBox())!;
  await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
  await page.mouse.down();
  await page.mouse.move(
    from.x + from.width / 2,
    listBox.y + listBox.height - 5,
    { steps: 10 },
  );
  await expect.poll(async () => (await box(list)).scrollTop).toBeGreaterThan(0);
  const rowBox = (await row.boundingBox())!;
  await page.mouse.move(rowBox.x + rowBox.width - 5, rowBox.y + 100, {
    steps: 10,
  });
  await expect.poll(async () => (await box(row)).scrollLeft).toBeGreaterThan(0);
  await page.keyboard.press("Escape");
  await page.mouse.up();

  // A keyboard move into the Done lane, out of view to the right, brings it into view. Escape puts the card back.
  await row.evaluate((e) => e.scrollTo({ left: 0 }));
  const picked = card(lane(page, "Next"), "Login page is slow");
  await picked.focus();
  await page.keyboard.press("Space");
  await expect(picked).toHaveAttribute("aria-pressed", "true");
  await expect(async () => {
    await page.keyboard.press("ArrowRight");
    await expect(card(lane(page, "Done"), "Login page is slow")).toBeInViewport(
      { timeout: 1000 },
    );
  }).toPass({ timeout: 10_000 });
  expect((await box(row)).scrollLeft).toBeGreaterThan(0);
  await page.keyboard.press("Escape");
  await expect(card(lane(page, "Next"), "Login page is slow")).toBeVisible();

  // On a phone each lane is capped below the window height and scrolls its own cards, so the row's scrollbar fits on screen.
  await page.setViewportSize({ width: 390, height: 844 });
  await row.evaluate((e) => e.scrollTo({ left: 0 }));
  await row.evaluate((e) => e.scrollIntoView({ block: "start" }));
  const phone = await box(row);
  expect(phone.bottom).toBeLessThanOrEqual(844);
  const phoneList = await box(list);
  expect(phoneList.scrollHeight).toBeGreaterThan(phoneList.clientHeight);
  const dir = process.env.E2E_SCREENSHOT_DIR;
  if (dir) await page.screenshot({ path: join(dir, "board-phone-390.png") });

  // The owner's new issues are in the inbox too. Triaging them leaves the later suites an empty inbox.
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto("/");
  await expect(
    page.getByRole("list", { name: "Inbox items" }).getByRole("listitem"),
  ).toHaveCount(45);
  await page.getByRole("checkbox", { name: "Select all on this page" }).check();
  await page.getByRole("button", { name: "Mark triaged" }).click();
  await expect(
    page
      .getByRole("navigation", { name: "Main" })
      .getByRole("link", { name: /^Inbox/ }),
  ).toHaveText("Inbox");
});

test.describe("on a touch screen", () => {
  test.use({ hasTouch: true });

  /** Sends one touch through Chromium's input pipeline, so the browser scrolls and fires pointer events as on a phone. */
  async function touch(page: Page) {
    const cdp = await page.context().newCDPSession(page);
    const send = (
      type: "touchStart" | "touchMove" | "touchEnd",
      x: number,
      y: number,
    ) =>
      cdp.send("Input.dispatchTouchEvent", {
        type,
        touchPoints: type === "touchEnd" ? [] : [{ x, y }],
      });
    return {
      start: (x: number, y: number) => send("touchStart", x, y),
      async moveTo(
        from: { x: number; y: number },
        to: { x: number; y: number },
        steps: number,
      ) {
        for (let i = 1; i <= steps; i++) {
          await send(
            "touchMove",
            from.x + ((to.x - from.x) * i) / steps,
            from.y + ((to.y - from.y) * i) / steps,
          );
        }
      },
      end: () => send("touchEnd", 0, 0),
    };
  }

  const center = (box: {
    x: number;
    y: number;
    width: number;
    height: number;
  }) => ({ x: box.x + box.width / 2, y: box.y + box.height / 2 });

  test("a swipe over a card scrolls the long lane and moves nothing", async ({
    page,
  }) => {
    const puts: string[] = [];
    page.on("request", (r) => {
      if (r.method() === "PUT" && r.url().includes("/api/board/cards/"))
        puts.push(r.url());
    });
    await page.goto("/board");
    const inbox = lane(page, "Inbox");
    const first = inbox.locator("[data-issue-id]").first();
    await expect(first).toHaveAttribute("aria-pressed", "false");
    const list = first.locator("xpath=..");
    expect(await list.evaluate((e) => e.scrollTop)).toBe(0);

    const from = center((await first.boundingBox())!);
    const finger = await touch(page);
    await finger.start(from.x, from.y);
    await finger.moveTo(from, { x: from.x, y: from.y - 250 }, 5);
    await finger.end();

    await expect
      .poll(() => list.evaluate((e) => e.scrollTop))
      .toBeGreaterThan(0);
    await expect(first).toHaveAttribute("aria-pressed", "false");
    await page.waitForTimeout(500);
    expect(puts).toEqual([]);
  });

  test("a held card drags to another lane", async ({ page }) => {
    await page.goto("/board");
    const inbox = lane(page, "Inbox");
    const held = inbox.locator("[data-issue-id]").first();
    const id = await held.getAttribute("data-issue-id");
    const from = center((await held.boundingBox())!);
    const to = center(
      (await lane(page, "Next")
        .locator("[data-issue-id]")
        .last()
        .boundingBox())!,
    );

    const finger = await touch(page);
    await finger.start(from.x, from.y);
    await page.waitForTimeout(300);
    await expect(held).toHaveAttribute("aria-pressed", "true");
    await finger.moveTo(from, { x: to.x, y: to.y + 20 }, 10);
    const saved = savedMove(page);
    await finger.end();
    await saved;
    await expect(
      lane(page, "Next").locator(`[data-issue-id="${id}"]`),
    ).toBeVisible();
  });
});
