// Orchard brand kit for the website: every logo file behind site/brand, and the "Download all" zip.
// Usage: bun tools/logo/make-brand-kit.ts
// Runs on Windows: the wordmark is Segoe UI Semibold drawn as outlines, and the app icon is the app's own orchard.ico.
import opentype from "opentype.js";
import { zipSync } from "fflate";
import { mkdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { INK, MASTER, PAPER, appIconBody, n, png, tileBody } from "./make-logo";

const root = join(import.meta.dir, "..", "..");
const site = join(root, "site", "brand");
const dir = join(site, "logos");
rmSync(dir, { recursive: true, force: true });
mkdirSync(dir, { recursive: true });

// The logo is drawn 512 high and every file carries clear space of one keycap (the 112 square in the middle of the
// mark) on every side, so a file dropped into a page never sits tight against its edges. The bare mark keeps the 40
// margin of its master inside that, so the icon files of every variant line up. Wordmark size, gap and tracking are
// the README header's (make-logo.ts), scaled up.
const LOGO = 512, PAD = 40, MARK = LOGO - 2 * PAD, KEYCAP = 112, GAP = 132, SIZE = 340, TRACKING = -3 / 104;
const H = LOGO + 2 * KEYCAP;
const PNG_WIDTHS = [512, 1024, 2048];

const face = opentype.loadSync("C:/Windows/Fonts/seguisb.ttf");
const spacing = { kerning: true, letterSpacing: TRACKING };
const box = face.getPath("Orchard", 0, 0, SIZE, spacing).getBoundingBox();
const wordWidth = box.x2 - box.x1;
/** "Orchard" as outlines: left edge at x, centred on the icon's middle line. */
const wordmark = (x: number, fill: string) =>
	`<path fill="${fill}" d="${face.getPath("Orchard", x - box.x1, H / 2 - (box.y1 + box.y2) / 2, SIZE, spacing).toPathData(2)}"/>`;
/** The 512 tile or bare mark with its top left corner at (x, KEYCAP). */
const at = (x: number, body: string) => `<g transform="translate(${x} ${KEYCAP})">${body}</g>`;
const bloom = (fill: string) => `<path fill="${fill}" fill-rule="evenodd" d="${MASTER}"/>`;
const svg = (w: number, h: number, body: string) =>
	`<svg xmlns="http://www.w3.org/2000/svg" width="${w}" height="${h}" viewBox="0 0 ${w} ${h}"><title>Orchard</title>${body}</svg>
`;

// Icon files are square. Lockups keep one keycap left of the mark's visible edge and right of the wordmark.
const tileLogoWidth = Math.ceil(KEYCAP + LOGO + GAP + wordWidth + KEYCAP);
const markLogoWidth = Math.ceil(KEYCAP + MARK + GAP + wordWidth + KEYCAP);
const logos: { name: string; folder: string; width: number; body: string }[] = [
	{ name: "orchard-icon-color", folder: "icon", width: H, body: at(KEYCAP, tileBody(LOGO, INK, PAPER)) },
	{ name: "orchard-icon-color-on-dark", folder: "icon", width: H, body: at(KEYCAP, tileBody(LOGO, PAPER, INK)) },
	{ name: "orchard-icon-black", folder: "icon", width: H, body: at(KEYCAP, bloom(INK)) },
	{ name: "orchard-icon-white", folder: "icon", width: H, body: at(KEYCAP, bloom(PAPER)) },
	{ name: "orchard-logo-color", folder: "logo", width: tileLogoWidth, body: at(KEYCAP, tileBody(LOGO, INK, PAPER)) + wordmark(KEYCAP + LOGO + GAP, INK) },
	{ name: "orchard-logo-color-on-dark", folder: "logo", width: tileLogoWidth, body: at(KEYCAP, tileBody(LOGO, PAPER, INK)) + wordmark(KEYCAP + LOGO + GAP, PAPER) },
	{ name: "orchard-logo-black", folder: "logo", width: markLogoWidth, body: at(KEYCAP - PAD, bloom(INK)) + wordmark(KEYCAP + MARK + GAP, INK) },
	{ name: "orchard-logo-white", folder: "logo", width: markLogoWidth, body: at(KEYCAP - PAD, bloom(PAPER)) + wordmark(KEYCAP + MARK + GAP, PAPER) },
];

const kit: Record<string, Uint8Array> = {};
const save = (folder: string, file: string, bytes: Uint8Array | string) => {
	const data = typeof bytes === "string" ? new TextEncoder().encode(bytes) : bytes;
	writeFileSync(join(dir, file), data);
	kit[`orchard-brand-kit/${folder}/${file}`] = data;
};

for (const { name, folder, width, body } of logos) {
	const source = svg(width, H, body);
	save(folder, `${name}.svg`, source);
	for (const w of PNG_WIDTHS) save(folder, `${name}-${w}.png`, png(source, w));
	console.log(`${name}: ${width} x ${H}; PNG ${PNG_WIDTHS.map((w) => `${w} x ${Math.round((w * H) / width)}`).join(", ")}`);
}

// The Windows app icon, 16 to 256 px, as the exe carries it. Clear space is built in and the small sizes are drawn by hand (APP in make-logo.ts).
save("app-icon", "orchard.ico", readFileSync(join(root, "src", "Orchard", "Assets", "orchard.ico")));

// For the page only: those hand-drawn sizes side by side, each at its real size.
const sizes = [64, 48, 32, 24, 16], step = 16;
let x = 0, row = "";
for (const s of sizes) {
	row += `<g transform="translate(${x} ${sizes[0] - s})">${appIconBody(s)}</g>`;
	x += s + step;
}
writeFileSync(join(site, "app-icon-sizes.svg"), svg(x - step, sizes[0], row).replace("<title>Orchard</title>", ""));

kit["orchard-brand-kit/README.txt"] = new TextEncoder().encode(
	[
		"Orchard brand kit",
		"https://orchard.jiaweing.com/brand",
		"",
		"icon/      The mark on its own. SVG, and PNG at 512, 1024 and 2048 px, transparent background.",
		"           Every file already has one keycap of clear space around the logo.",
		"logo/      The mark with the Orchard wordmark. SVG, and PNG 512, 1024 and 2048 px wide.",
		"app-icon/  orchard.ico, the Windows app icon, 16 to 256 px.",
		"",
		"color          Black tile, white mark. For light backgrounds.",
		"color-on-dark  White tile, black mark. For dark backgrounds.",
		"black          One colour, for light backgrounds.",
		"white          One colour, for dark backgrounds.",
		"",
		`Colours: Ink ${INK.toUpperCase()}, Paper ${PAPER.toUpperCase()}.`,
		"",
		"Using the logo",
		"- Keep clear space of at least one keycap (the square in the middle of the mark) on every side. The files include it.",
		"- Smallest sizes on screen: icon 16 px, icon with wordmark 20 px high. At 48 px and below, use orchard.ico.",
		"- Do not stretch, rotate or recolour it, and do not add outlines, shadows or other effects.",
		"- Do not use it in a way that suggests Orchard endorses or is part of another product.",
		"",
		"Orchard is an independent open-source project. It is not affiliated with or endorsed by Apple Inc.",
		"",
	].join("\r\n"),
);
const zip = zipSync(
	Object.fromEntries(Object.keys(kit).sort().map((k) => [k, [kit[k], { mtime: new Date(2026, 11, 9, 12) }]])),
	{ level: 9 },
);
writeFileSync(join(site, "orchard-brand-kit.zip"), zip);
console.log(`wordmark ${n(wordWidth)} wide; ${Object.keys(kit).length} files; zip ${(zip.length / 1024).toFixed(0)} KB`);
