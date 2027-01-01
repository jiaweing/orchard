// Pulls the landing page's drawers about with a real (synthetic) finger on a
// phone-size screen, checks what they do and takes a picture of each state.
// Also checks that a desktop and an iPad still get the app's own dialog and list.
//
// Run by .github/workflows/site-drawers.yml. SITE_URL is the live site, or the
// checkout served on this machine. THEME is light or dark. Reads only.

import { appendFileSync, mkdirSync } from "node:fs";
import puppeteer from "puppeteer-core";

const SITE = (process.env.SITE_URL || "https://orchard.jiaweing.com").replace(/\/+$/, "");
const THEME = process.env.THEME || "light";
const OUT = "pictures";
mkdirSync(OUT, { recursive: true });

const pause = (ms) => new Promise((done) => setTimeout(done, ms));
const near = (a, b, by = 6) => Math.abs(a - b) <= by;
const results = [];
function check(name, ok, seen = "") {
  results.push({ name, ok: Boolean(ok), seen: String(seen) });
  console.log(`${ok ? "ok  " : "FAIL"} ${name} ${seen}`);
}

const browser = await puppeteer.launch({
  executablePath: process.env.CHROME_PATH || "/usr/bin/google-chrome",
  args: ["--no-sandbox"],
});

async function open({ width, height, touch = true, motion = true }) {
  const context = await browser.createBrowserContext();
  const page = await context.newPage();
  page.on("pageerror", (e) => check("no script error", false, e.message));
  await page.setViewport({ width, height, deviceScaleFactor: 2, isMobile: touch, hasTouch: touch });
  await page.emulateMediaFeatures([
    { name: "prefers-color-scheme", value: THEME },
    { name: "prefers-reduced-motion", value: motion ? "no-preference" : "reduce" },
  ]);
  await page.goto(`${SITE}/`, { waitUntil: "load" });
  await page.waitForSelector(".ow-host.ow-ready");
  await page.evaluate(() => document.fonts.ready.then(() => {}));
  return page;
}

const shot = (page, name) => page.screenshot({ path: `${OUT}/${name}-${THEME}.png` });
const press = async (page, selector) => {
  await page.$eval(selector, (e) => e.scrollIntoView({ block: "center", behavior: "instant" }));
  await pause(300);
  // A real tap or click: it also gives the button the focus, which a scripted click does not.
  if (page.viewport().hasTouch) await page.tap(selector);
  else await page.click(selector);
  await pause(750);
};
const state = (page) =>
  page.evaluate(() => {
    const el = document.querySelector(".dw.dw-open");
    if (!el) return null;
    const box = (e) => e && (({ top, bottom, height }) => ({ top, bottom, height }))(e.getBoundingClientRect());
    const body = el.querySelector(".dw-body");
    return {
      ...box(el),
      foot: box(el.querySelector(".dw-foot")),
      text: box(body),
      scroll: body.scrollTop,
      left: body.scrollHeight - body.clientHeight,
      vh: innerHeight,
      page: scrollY,
    };
  });

/**
 * One finger from one point to another. `ms` is how long it takes; `hold` keeps it still before it lets go.
 * The steps go out on time and do not wait for the page's answer, as a real finger does not either.
 * Returns the speed the page saw, in px per ms.
 */
async function drag(page, [x0, y0], [x1, y1], { ms = 400, hold = 150 } = {}) {
  const steps = Math.max(4, Math.round(ms / 16));
  const cdp = await page.createCDPSession();
  const send = (type, x, y) => cdp.send("Input.dispatchTouchEvent", { type, touchPoints: type === "touchEnd" ? [] : [{ x, y }] });
  await page.evaluate(() => {
    window.seen = [];
    window.look = (e) => window.seen.push([e.timeStamp, e.touches[0].clientX, e.touches[0].clientY]);
    addEventListener("touchmove", window.look, { capture: true, passive: true });
  });
  await send("touchStart", x0, y0);
  const sent = [];
  const start = performance.now();
  for (let i = 1; i <= steps; i++) {
    await pause(start + (ms * i) / steps - performance.now());
    sent.push(send("touchMove", x0 + ((x1 - x0) * i) / steps, y0 + ((y1 - y0) * i) / steps));
  }
  if (hold) await pause(hold);
  sent.push(send("touchEnd"));
  await Promise.all(sent);
  await pause(750);
  await cdp.detach();
  return page.evaluate(() => {
    removeEventListener("touchmove", window.look, { capture: true });
    const [a, z] = [window.seen[0], window.seen.at(-1)];
    return a && z !== a ? +(Math.hypot(z[1] - a[1], z[2] - a[2]) / (z[0] - a[0])).toFixed(2) : 0;
  });
}

/** A part of the run; a failure inside it is one failed check, and the rest still runs. */
async function part(name, size, run) {
  const page = await open(size);
  try {
    await run(page);
  } catch (e) {
    check(name, false, e.message);
    await shot(page, `error-${name.replaceAll(" ", "-")}`);
  }
  await page.close();
}

const PHONE = { width: 390, height: 844 };
const LONG = '[data-start="keyboard"] [data-act="globe-install"]';
const SHORT = '[data-start="keyboard"] .ow-sel[data-k="layout"]';

const parts = [
  () => part("long drawer", PHONE, async (page) => {
    await press(page, LONG);
    let s = await state(page);
    const mid = (v) => (v.text.top + v.text.bottom) / 2;
    check("opens at half", near(s.height, s.vh / 2), s.height);
    check("buttons on the screen at half", s.foot.bottom <= s.vh + 1 && s.foot.top > s.text.top, s.foot.bottom);
    await shot(page, "phone-long-half");

    await drag(page, [195, mid(s)], [195, mid(s) - 300]);
    s = await state(page);
    check("a pull up on the text makes it full", near(s.height, s.vh * 0.94), s.height);
    check("buttons on the screen at full", s.foot.bottom <= s.vh + 1, s.foot.bottom);
    await shot(page, "phone-long-full");

    await drag(page, [195, mid(s)], [195, mid(s) + 300]);
    s = await state(page);
    check("a pull down on the text brings back half", near(s.height, s.vh / 2), s.height);

    await page.touchscreen.tap(195, s.top + 15);
    await pause(750);
    s = await state(page);
    check("a tap on the handle makes it full", near(s.height, s.vh * 0.94), s.height);
    await page.touchscreen.tap(195, s.top + 15);
    await pause(750);
    s = await state(page);
    check("a second tap brings back half", near(s.height, s.vh / 2), s.height);

    await drag(page, [195, s.top + 15], [195, 60]);
    s = await state(page);
    check("the handle drags it up", near(s.height, s.vh * 0.94), s.height);
    await drag(page, [195, s.foot.top + 36], [195, s.foot.top + 36 + 30]);
    s = await state(page);
    check("a small pull springs back, and presses no button", s && near(s.height, s.vh * 0.94), s?.height);
    const speed = await drag(page, [195, 300], [195, 420], { ms: 90, hold: 0 });
    s = await state(page);
    check("a quick flick down goes to half", s && near(s.height, s.vh / 2), `${s?.height}, finger at ${speed} px/ms`);
    await drag(page, [195, mid(s)], [195, mid(s) + 260]);
    check("a pull down from half closes it", (await state(page)) === null);
    check("the focus is back on its button", await page.evaluate((q) => document.activeElement === document.querySelector(q), LONG));
  }),

  // Small phone: the text is longer than the full height, so it has to scroll there.
  () => part("scrolling", { width: 320, height: 480 }, async (page) => {
    await press(page, LONG);
    let s = await state(page);
    check("small phone: buttons on the screen at half", s.foot.bottom <= s.vh + 1 && s.text.height > 20, `${s.foot.bottom} ${s.text.height}`);
    await page.touchscreen.tap(160, s.top + 15);
    await pause(750);
    s = await state(page);
    check("small phone: text is longer than the full drawer", s.left > 20, s.left);
    await drag(page, [160, s.text.bottom - 20], [160, s.text.top + 20]);
    let after = await state(page);
    check("at full the text scrolls", after.scroll > 20 && near(after.height, s.height), after.scroll);
    await shot(page, "small-phone-scrolled");
    await drag(page, [160, s.text.top + 20], [160, s.text.top + 50]);
    after = await state(page);
    check("in the middle of the text a pull down scrolls back", near(after.height, s.height), after.height);
    await page.$eval(".dw-body", (e) => (e.scrollTop = 0));
    await drag(page, [160, s.text.top + 20], [160, s.text.top + 190]);
    after = await state(page);
    check("at the top of the text a pull down brings back half", near(after.height, 300), after.height);
  }),

  () => part("short menu", PHONE, async (page) => {
    await press(page, SHORT);
    let s = await state(page);
    check("a short menu keeps its own height", s.height < s.vh / 2 && s.left <= 1, s.height);
    check("a short menu has no taller button", (await page.$(".dw-grab")) === null);
    await shot(page, "phone-short-menu");
    await drag(page, [195, s.text.top + 60], [195, 100]);
    const up = await state(page);
    check("a pull up leaves a short menu as it is", up && near(up.height, s.height), up?.height);
    await page.keyboard.press("ArrowDown");
    check("arrow keys move in the list", await page.evaluate(() => document.activeElement.dataset.i === "1"));
    await drag(page, [195, s.text.top + 30], [195, s.text.top + 30 + 200]);
    check("a pull down closes a short menu", (await state(page)) === null);
    await press(page, SHORT);
    await page.keyboard.press("Escape");
    await pause(750);
    check("Escape closes it", (await page.$(".dw")) === null);
  }),

  () => part("short dialog", PHONE, async (page) => {
    await press(page, '[data-start="keyboard"] [data-act="globe-remove"]');
    const s = await state(page);
    check("a short dialog keeps its own height", s.height < s.vh / 2 && s.foot.bottom <= s.vh + 1, s.height);
    await shot(page, "phone-short-dialog");
  }),

  () => part("swipe", PHONE, async (page) => {
    const host = '[data-start="devices"]';
    await page.$eval(`${host} .ow-main`, (e) => e.scrollIntoView({ block: "center", behavior: "instant" }));
    await pause(300);
    const at = () => page.$eval(`${host} .ow`, (e) => e.dataset.page);
    const tabs = await page.$$eval(`${host} [data-nav]`, (all) => all.map((b) => b.dataset.nav));
    const start = tabs.indexOf(await at());
    const y = await page.$eval(`${host} .ow-main`, (e) => e.getBoundingClientRect().top + 60);
    await shot(page, "phone-swipe-before");
    await drag(page, [320, y], [120, y + 8], { ms: 160, hold: 0 });
    check("a swipe left opens the next settings page", (await at()) === tabs[start + 1], await at());
    await shot(page, "phone-swipe-after");
    await drag(page, [120, y], [320, y + 8], { ms: 160, hold: 0 });
    check("a swipe right goes back", (await at()) === tabs[start], await at());
    await drag(page, [8, y], [220, y], { ms: 160, hold: 0 });
    check("the edge of the screen stays the phone's own", (await at()) === tabs[start], await at());
    const home = await page.$eval(`${host} .ow-range`, (e) => e.closest(".ow-page").dataset.page);
    await page.$eval(`${host} [data-nav="${home}"]`, (e) => e.click());
    await page.$eval(`${host} .ow-page:not([hidden]) .ow-range`, (e) => e.scrollIntoView({ block: "center", behavior: "instant" }));
    await pause(300);
    const r = await page.$eval(`${host} .ow-page:not([hidden]) .ow-range`, (e) => (({ left, right, top, height }) => ({ left, right, y: top + height / 2 }))(e.getBoundingClientRect()));
    await drag(page, [r.right - 10, r.y], [r.left + 10, r.y], { ms: 160, hold: 0 });
    check("a slider keeps its own drag", (await at()) === home, await at());
  }),

  () => part("reduced motion", { ...PHONE, motion: false }, async (page) => {
    await press(page, LONG);
    const s = await state(page);
    await page.touchscreen.tap(195, s.top + 15);
    await pause(60);
    check("reduced motion: full at once", near((await state(page)).height, s.vh * 0.94));
  }),

  ...[
    ["desktop", { width: 1440, height: 900, touch: false }],
    ["ipad", { width: 820, height: 1180 }],
  ].flatMap(([name, size]) => [
    () => part(name, size, async (page) => {
      await press(page, LONG);
      check(`${name}: the app's own dialog, no drawer`, (await page.$(".ow-dlg")) && !(await page.$(".dw")));
      await shot(page, `${name}-dialog`);
    }),
    () => part(`${name} list`, size, async (page) => {
      await press(page, SHORT);
      check(`${name}: the app's own list, no drawer`, (await page.$(".ow-pop")) && !(await page.$(".dw")));
      await shot(page, `${name}-list`);
    }),
  ]),
];

// Three at a time: more would slow the finger down on a small runner.
await Promise.all([0, 1, 2].map(async () => {
  while (parts.length) await parts.shift()();
}));
await browser.close();

const failed = results.filter((r) => !r.ok);
if (process.env.GITHUB_STEP_SUMMARY) {
  const rows = results.map((r) => `| ${r.ok ? "ok" : "**failed**"} | ${r.name} | ${r.seen} |`);
  appendFileSync(process.env.GITHUB_STEP_SUMMARY, [`### ${THEME}, ${SITE}`, "", "| | Check | Seen |", "|---|---|---|", ...rows, ""].join("\n"));
}
console.log(`${results.length - failed.length} of ${results.length} ok`);
process.exit(failed.length ? 1 : 0);
