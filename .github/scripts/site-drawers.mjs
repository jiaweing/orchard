// Pulls the landing page's drawers and the demo's settings pages about with a real (synthetic) finger on a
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
  page.on("console", (m) => m.text().startsWith("tap:") && console.log(m.text()));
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
 * `held` runs while the finger is still down. Returns the speed the page saw, in px per ms.
 */
async function drag(page, [x0, y0], [x1, y1], { ms = 400, hold = 150, held, steps = Math.max(4, Math.round(ms / 16)) } = {}) {
  const cdp = await page.createCDPSession();
  const send = (type, x, y) => cdp.send("Input.dispatchTouchEvent", { type, touchPoints: type === "touchEnd" ? [] : [{ x, y }] });
  await page.evaluate(() => {
    window.seen = [];
    addEventListener("touchend", (e) => { window.lifted = e.timeStamp; }, { capture: true, once: true, passive: true });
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
  if (held) await held();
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

/** A busy machine can keep the finger still before it lets go, which is no flick to the page either. */
const stalled = (page) => page.evaluate(() => !window.seen.length || window.lifted - window.seen.at(-1)[0] > 80);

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

/** The demo window on top of the page, with its first settings page open, and what can be read from it. */
async function slides(page) {
  const host = '[data-start="devices"]';
  const tabs = await page.$$eval(`${host} [data-nav]`, (all) => all.map((b) => b.dataset.nav));
  await page.$eval(`${host} [data-nav="${tabs[0]}"]`, (e) => e.click());
  await page.$eval(`${host} .ow-nav`, (e) => window.scrollTo({ top: e.getBoundingClientRect().top + scrollY - 90, behavior: "instant" }));
  await pause(600);
  const look = () => page.$eval(host, (root) => {
    const main = root.querySelector(".ow-main"), nav = root.querySelector(".ow-nav"), zero = main.getBoundingClientRect().left;
    const box = (e) => (({ left, top, width }) => ({ left, top, width }))(e.getBoundingClientRect());
    const open = [...root.querySelectorAll(".ow-page:not([hidden])")];
    const left = [main, main.firstElementChild, nav.firstElementChild, ...root.querySelectorAll(".ow-page")]
      .map((e) => e.getAttribute("style")).filter(Boolean);
    if ("sliding" in nav.dataset) left.push("data-sliding");
    if (open.length !== 1) left.push(`${open.length} pages`);
    if (root.querySelector("[inert]")) left.push("inert");
    return {
      width: main.clientWidth,
      pages: Object.fromEntries(open.map((e) => [e.dataset.page, e.getBoundingClientRect().left - zero])),
      tabs: Object.fromEntries([...nav.querySelectorAll("[data-nav]")].map((b) => [b.dataset.nav, box(b)])),
      mark: box(nav.firstElementChild),
      left,
      rest: left.length === 0,
    };
  });
  const y = await page.$eval(`${host} .ow-main`, (e) => e.getBoundingClientRect().top + 60);
  return { look, name: () => page.$eval(`${host} .ow`, (e) => e.dataset.page), tabs, y };
}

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

  // The settings pages slide: the page and the mark on its tab follow the finger.
  () => part("slide", PHONE, async (page) => {
    const { look, name, tabs, y } = await slides(page);
    const clean = async (after) => {
      const s = await look();
      check(`nothing is left behind after ${after}`, s.rest, JSON.stringify(s.left));
    };
    const first = tabs[0], second = tabs[1], last = tabs.at(-1);

    let s = await look();
    const width = s.width;
    await shot(page, "slide-rest");
    await drag(page, [330, y], [330 - 8 - width * 0.45, y + 6], { ms: 900, held: async () => {
      s = await look();
      check("a slow drag: the page follows the finger", near(s.pages[first], -width * 0.45, 12), JSON.stringify(s.pages));
      check("a slow drag: the next page is right beside it", near(s.pages[second] - s.pages[first], width, 2), JSON.stringify(s.pages));
      const part = -s.pages[first] / width, want = s.tabs[first].left + (s.tabs[second].left - s.tabs[first].left) * part;
      check("a slow drag: the mark is as far between its tabs", near(s.mark.left, want, 2), `${s.mark.left}, should be ${want}`);
      await shot(page, "slide-halfway");
    } });
    check("let go too early it springs back", (await name()) === first, await name());
    await clean("a drag let go too early");

    await drag(page, [340, y], [340 - 8 - width * 0.6, y], { ms: 900 });
    check("a slow drag past the middle opens the next page", (await name()) === second, await name());
    await clean("a slow drag");
    await drag(page, [120, y], [220, y + 6], { ms: 90, hold: 0 });
    check("a flick goes back", (await name()) === first, await name());
    await clean("a flick");

    await drag(page, [300, y], [180, y], { ms: 60, hold: 0, steps: 1 });
    check("a flick that arrives as one move counts", (await name()) === second, await name());
    await drag(page, [180, y], [300, y], { ms: 60, hold: 0, steps: 1 });
    check("and so does the one back", (await name()) === first, await name());
    await clean("one-move flicks");

    await drag(page, [100, y], [300, y], { ms: 500, held: async () => {
      s = await look();
      check("the first page gives way a little", s.pages[first] > 30 && s.pages[first] < 70 && Object.keys(s.pages).length === 1, JSON.stringify(s.pages));
      check("the mark is pressed against the start", near(s.mark.left, s.tabs[first].left, 1) && s.mark.width < s.tabs[first].width - 4, JSON.stringify(s.mark));
      await shot(page, "slide-start");
    } });
    check("the first page comes back", (await name()) === first, await name());

    // A tap across two tabs, seen while it slides. The list wraps, so this one also goes to another line.
    const tapped = async (id) => {
      const way = page.evaluate(() => new Promise((done) => {
        const host = document.querySelector('[data-start="devices"]'), seen = [];
        // Ends also when no click comes or the browser draws nothing, and then says which.
        let clicks = 0;
        setTimeout(() => { if (!clicks || !seen.done) console.log(`tap: ${clicks} clicks, ${seen.length} frames, ${document.visibilityState}`); done(seen); }, 4000);
        host.querySelector(".ow-nav").addEventListener("click", () => {
          const from = performance.now();
          clicks += 1;
          (function next() {
            const mark = host.querySelector(".ow-nav > i").getBoundingClientRect();
            seen.push({ x: new DOMMatrix(getComputedStyle(host.querySelector(".ow-track")).transform).e, mark: mark.left, top: mark.top, pages: host.querySelectorAll(".ow-page:not([hidden])").length });
            if (performance.now() - from < 600) requestAnimationFrame(next); else { seen.done = true; done(seen); }
          })();
        }, { once: true });
      }));
      await page.tap(`[data-start="devices"] [data-nav="${id}"]`);
      return way;
    };
    const way = (await tapped(tabs[2])).filter((f) => f.pages === 2);
    const falls = way.every((f, i) => !i || f.x <= way[i - 1].x + 0.5);
    check("a tap across two tabs slides the same way", way.length > 4 && way[0].x > width * 0.3 && falls, `${way.length} frames from ${way[0]?.x}`);
    check("the mark slides with it", new Set(way.map((f) => Math.round(f.mark))).size > 3, way.length);
    check("the tap opened its page", (await name()) === tabs[2], await name());
    await clean("a tap");

    // From a scrolled page: the new one starts on top.
    await drag(page, [195, y + 300], [200, y + 40], { ms: 400 });
    const scrolled = await page.$eval('[data-start="devices"] .ow-page:not([hidden])', (e) => e.scrollTop);
    check("up and down the page still scrolls", scrolled > 100 && (await name()) === tabs[2], scrolled);
    await drag(page, [320, y], [180, y], { ms: 120, hold: 0 });
    const fresh = await page.$eval('[data-start="devices"] .ow-page:not([hidden])', (e) => e.scrollTop);
    check("from a scrolled page the next one starts on top", fresh === 0 && (await name()) === tabs[3], `${await name()} at ${fresh}`);

    // A tap soon after a flick, a few times over, and one that comes while the pages still move.
    for (const id of [tabs[1], last, tabs[2]]) {
      await tapped(id);
      check(`a tap after a slide opens ${id}`, (await name()) === id, await name());
      await drag(page, [180, y], [320, y], { ms: 120, hold: 0 });
    }
    await page.tap(`[data-start="devices"] [data-nav="${first}"]`);
    await pause(80);
    await page.tap(`[data-start="devices"] [data-nav="${last}"]`);
    await pause(600);
    check("a tap while the pages move takes over", (await name()) === last, await name());
    await clean("a tap while the pages move");
    await drag(page, [300, y], [100, y], { ms: 500, held: async () => {
      s = await look();
      check("the last page gives way a little", s.pages[last] < -30 && s.pages[last] > -70, JSON.stringify(s.pages));
      await shot(page, "slide-end");
    } });
    check("the last page comes back", (await name()) === last, await name());
    await clean("the end");
  }),

  () => part("slide without motion", { ...PHONE, motion: false }, async (page) => {
    const { look, name, tabs, y } = await slides(page);
    await drag(page, [320, y], [180, y], { ms: 300, held: async () => {
      const s = await look();
      check("reduced motion: nothing moves", s.rest && s.pages[tabs[0]] === 0, JSON.stringify(s.left));
    } });
    let speed = await drag(page, [320, y], [180, y], { ms: 120, hold: 0 });
    for (let more = 2; more && (await stalled(page)); more--) speed = await drag(page, [320, y], [180, y], { ms: 120, hold: 0 });
    check("reduced motion: a flick still opens the next page", (await name()) === tabs[1], `${await name()}, finger at ${speed} px/ms`);
  }),

  () => part("slide on a desktop", { width: 1440, height: 900, touch: false }, async (page) => {
    const { look, name, tabs } = await slides(page);
    await page.click(`[data-start="devices"] [data-nav="${tabs[3]}"]`);
    const s = await look();
    check("desktop: a click opens the page at once", s.rest && (await name()) === tabs[3], JSON.stringify(s.left));
    await pause(300);
    await shot(page, "slide-desktop");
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
