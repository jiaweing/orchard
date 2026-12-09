// Orchard brand kit for the website: every logo file behind site/brand, and the "Download all" zip.
// Usage: bun tools/logo/make-brand-kit.ts
// Runs on Windows: the wordmark is Segoe UI Semibold drawn as outlines, and the app icon is the app's own orchard.ico.
import opentype from "opentype.js";
import { zipSync } from "fflate";
import { mkdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { INK, MASTER, PAPER, n, png, tileBody } from "./make-logo";

const root = join(import.meta.dir, "..", "..");
const site = join(root, "site", "brand");
const dir = join(site, "logos");
rmSync(dir, { recursive: true, force: true });
mkdirSync(dir, { recursive: true });

// Every file is 512 high. The bare mark keeps the 40 margin of its master; the tile runs edge to edge.
// Wordmark size, gap and tracking are the README header's (make-logo.ts), scaled up.
const H = 512, PAD = 40, MARK = H - 2 * PAD, GAP = 132, SIZE = 340, TRACKING = -3 / 104;
const PNG_WIDTHS = [512, 1024, 2048];

const face = opentype.loadSync("C:/Windows/Fonts/seguisb.ttf");
const spacing = { kerning: true, letterSpacing: TRACKING };
const box = face.getPath("Orchard", 0, 0, SIZE, spacing).getBoundingBox();
const wordWidth = box.x2 - box.x1;
/** "Orchard" as outlines: left edge at x, centred on the icon's middle line. */
const wordmark = (x: number, fill: string) =>
	`<path fill="${fill}" d="${face.getPath("Orchard", x - box.x1, H / 2 - (box.y1 + box.y2) / 2, SIZE, spacing).toPathData(2)}"/>`;
const bloom = (fill: string) => `<path fill="${fill}" fill-rule="evenodd" d="${MASTER}"/>`;
const svg = (w: number, h: number, body: string) =>
	`<svg xmlns="http://www.w3.org/2000/svg" width="${w}" height="${h}" viewBox="0 0 ${w} ${h}"><title>Orchard</title>${body}</svg>\n`;

const tileLogoWidth = Math.ceil(H + GAP + wordWidth);
const markLogoWidth = Math.ceil(PAD + MARK + GAP + wordWidth + PAD);
const logos: { name: string; folder: string; width: number; body: string }[] = [
	{ name: "orchard-icon-color", folder: "icon", width: H, body: tileBody(H, INK, PAPER) },
	{ name: "orchard-icon-color-on-dark", folder: "icon", width: H, body: tileBody(H, PAPER, INK) },
	{ name: "orchard-icon-black", folder: "icon", width: H, body: bloom(INK) },
	{ name: "orchard-icon-white", folder: "icon", width: H, body: bloom(PAPER) },
	{ name: "orchard-logo-color", folder: "logo", width: tileLogoWidth, body: tileBody(H, INK, PAPER) + wordmark(H + GAP, INK) },
	{ name: "orchard-logo-color-on-dark", folder: "logo", width: tileLogoWidth, body: tileBody(H, PAPER, INK) + wordmark(H + GAP, PAPER) },
	{ name: "orchard-logo-black", folder: "logo", width: markLogoWidth, body: bloom(INK) + wordmark(PAD + MARK + GAP, INK) },
	{ name: "orchard-logo-white", folder: "logo", width: markLogoWidth, body: bloom(PAPER) + wordmark(PAD + MARK + GAP, PAPER) },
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

// The Windows app icon, 16 to 256 px, as the exe carries it. Its small sizes are drawn by hand (TILE in make-logo.ts).
save("app-icon", "orchard.ico", readFileSync(join(root, "src", "Orchard", "Assets", "orchard.ico")));

// For the page only: those hand-drawn sizes side by side, each at its real size.
const sizes = [64, 48, 32, 24, 16], step = 16;
let x = 0, row = "";
for (const s of sizes) {
	row += `<g transform="translate(${x} ${sizes[0] - s})">${tileBody(s)}</g>`;
	x += s + step;
}
writeFileSync(join(site, "app-icon-sizes.svg"), svg(x - step, sizes[0], row).replace("<title>Orchard</title>", ""));

kit["orchard-brand-kit/README.txt"] = new TextEncoder().encode(
	[
		"Orchard brand kit",
		"https://orchard.jiaweing.com/brand",
		"",
		"icon/      The mark on its own. SVG, and PNG at 512, 1024 and 2048 px, transparent background.",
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
		"- Keep clear space of at least one keycap (the square in the middle of the mark) on every side.",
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
