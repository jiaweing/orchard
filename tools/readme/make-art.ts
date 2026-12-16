// Makes the README pictures, the README banner and the link preview card from real app renders.
//
// 1. On Windows: Orchard.exe --ui-preview --theme light --save-png <folder>   (again with dark)
//    and        Orchard.exe --ui-preview --theme light --flyout --save-png <file>
// 2. Put them in one folder as {light,dark}-devices.png, {light,dark}-keyboard.png and flyout-{light,dark}.png.
// 3. cd tools/readme && bun install && bunx playwright install chromium && bun make-art.ts <folder>
//
// Run it again after any visible change to the app, so the README never shows an old version.
import { copyFileSync, readFileSync } from "node:fs";
import { join, resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { chromium } from "playwright";

const renders = resolve(process.argv[2] ?? "");
if (!process.argv[2]) throw new Error("Usage: bun make-art.ts <folder with the app renders>");
const root = resolve(import.meta.dir, "../..");
const dataUrl = (file: string, type = "image/png") => `data:${type};base64,${readFileSync(file).toString("base64")}`;

const browser = await chromium.launch();

// App windows get rounded, transparent corners, so they sit well on GitHub's light and dark pages.
for (const theme of ["light", "dark"]) {
  for (const tab of ["devices", "keyboard"]) {
    const page = await browser.newPage({ viewport: { width: 864, height: 581 }, deviceScaleFactor: 2 });
    await page.setContent(
      `<body style="margin:0"><img style="display:block;width:864px;border-radius:24px" src="${dataUrl(join(renders, `${theme}-${tab}.png`))}">`,
    );
    await page.evaluate(() => document.images[0].decode());
    await page.screenshot({ path: join(root, `docs/images/${tab}-${theme}.png`), omitBackground: true });
    await page.close();
  }
  copyFileSync(join(renders, `flyout-${theme}.png`), join(root, `docs/images/flyout-${theme}.png`));
}

async function banner(theme: string, scale: number, rounded: boolean, out: string) {
  const page = await browser.newPage({ viewport: { width: 1280, height: 640 }, deviceScaleFactor: scale });
  await page.goto(pathToFileURL(join(import.meta.dir, "banner.html")).href);
  const logo = join(root, `assets/brand/orchard-mark-${theme === "dark" ? "white" : "black"}.svg`);
  await page.evaluate(
    async ({ theme, rounded, sources }) => {
      document.documentElement.dataset.theme = theme;
      if (rounded) document.documentElement.dataset.rounded = "";
      for (const [id, src] of Object.entries(sources)) (document.getElementById(id) as HTMLImageElement).src = src;
      await Promise.all([...document.images].map((image) => image.decode()));
      const fonts = await document.fonts.load('600 34px "Allo Round"');
      if (!fonts.length) throw new Error("Allo Round did not load");
    },
    {
      theme,
      rounded,
      sources: {
        logo: dataUrl(logo, "image/svg+xml"),
        window: dataUrl(join(renders, `${theme}-devices.png`)),
        panel: dataUrl(join(renders, `flyout-${theme}.png`)),
      },
    },
  );
  await page.screenshot({ path: join(root, out), omitBackground: rounded });
  await page.close();
}

await banner("light", 2, true, ".github/banner.png");
await banner("dark", 2, true, ".github/banner-dark.png");
await banner("light", 1, false, ".github/social-preview.png");
copyFileSync(join(root, ".github/social-preview.png"), join(root, "site/assets/social-preview.png"));
await browser.close();
