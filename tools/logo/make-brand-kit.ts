// Orchard brand kit for the website: every logo file behind site/brand, and the "Download all" zip.
// Usage: bun tools/logo/make-brand-kit.ts
// Runs on Windows: the wordmark is Segoe UI Semibold drawn as outlines, and the app icon is the app's own orchard.ico.
import opentype from "opentype.js";
import { zipSync } from "fflate";
import { mkdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { INK, MASTER, PAPER, png, tileBody } from "./make-logo";

const root = join(import.meta.dir, "..", "..");
const site = join(root, "site", "brand");
const dir = join(site, "logos");
rmSync(dir, { recursive: true, force: true });
mkdirSync(dir, { recursive: true });

// Everything sits on the mark's own grid: the mark is 432 wide and its keycap (the square hole) is 160. Clear space
// is one keycap on every side of the mark, so an icon file is 752 square. On the colour icons the tile is that clear
// space filled in: the tile runs to the edge of its file and the mark sits one keycap inside it, in the same place as
// in the one-colour files. Wordmark: Segoe UI Semibold, tracking -3 at 104 px, scaled up.
const MARK = 432, KEYCAP = 160, ICON = MARK + 2 * KEYCAP, TRACKING = -3 / 104;
const PNG_WIDTHS = [512, 1024, 2048];

const face = opentype.loadSync("C:/Windows/Fonts/seguisb.ttf");
const spacing = { kerning: true, letterSpacing: TRACKING };
/** "Orchard" as outlines at a font size: left edge at x, centred on the line y. */
const wordmark = (size: number, x: number, y: number, fill: string) => {
	const box = face.getPath("Orchard", 0, 0, size, spacing).getBoundingBox();
	return {
		width: box.x2 - box.x1,
		body: `<path fill="${fill}" d="${face.getPath("Orchard", x - box.x1, y - (box.y1 + box.y2) / 2, size, spacing).toPathData(2)}"/>`,
	};
};
/** The bare mark with its left and top edge at (x, y). MASTER keeps a 40 margin inside its 512 box. */
const bloom = (x: number, y: number, fill: string) => `<path transform="translate(${x - 40} ${y - 40})" fill="${fill}" fill-rule="evenodd" d="${MASTER}"/>`;
const svg = (w: number, h: number, body: string) =>
	`<svg xmlns="http://www.w3.org/2000/svg" width="${w}" height="${h}" viewBox="0 0 ${w} ${h}"><title>Orchard</title>${body}</svg>
`;

type Logo = { name: string; folder: string; width: number; height: number; body: string };
const logos: Logo[] = [
	{ name: "orchard-icon-color", folder: "icon", width: ICON, height: ICON, body: tileBody(ICON, INK, PAPER) },
	{ name: "orchard-icon-color-on-dark", folder: "icon", width: ICON, height: ICON, body: tileBody(ICON, PAPER, INK) },
	{ name: "orchard-icon-black", folder: "icon", width: ICON, height: ICON, body: bloom(KEYCAP, KEYCAP, INK) },
	{ name: "orchard-icon-white", folder: "icon", width: ICON, height: ICON, body: bloom(KEYCAP, KEYCAP, PAPER) },
];
// Lockups keep one keycap around the whole logo. With the tile, the tile and the wordmark are the logo; without it,
// the mark and the wordmark are.
for (const [name, bg, fg] of [["color", INK, PAPER], ["color-on-dark", PAPER, INK]] as const) {
	const word = wordmark(500, KEYCAP + ICON + 192, KEYCAP + ICON / 2, bg);
	logos.push({
		name: `orchard-logo-${name}`,
		folder: "logo",
		width: Math.ceil(KEYCAP + ICON + 192 + word.width + KEYCAP),
		height: ICON + 2 * KEYCAP,
		body: `<g transform="translate(${KEYCAP} ${KEYCAP})">${tileBody(ICON, bg, fg)}</g>${word.body}`,
	});
}
for (const [name, fill] of [["black", INK], ["white", PAPER]] as const) {
	const word = wordmark(340, KEYCAP + MARK + 132, ICON / 2, fill);
	logos.push({
		name: `orchard-logo-${name}`,
		folder: "logo",
		width: Math.ceil(KEYCAP + MARK + 132 + word.width + KEYCAP),
		height: ICON,
		body: bloom(KEYCAP, KEYCAP, fill) + word.body,
	});
}

const kit: Record<string, Uint8Array> = {};
const save = (folder: string, file: string, bytes: Uint8Array | string) => {
	const data = typeof bytes === "string" ? new TextEncoder().encode(bytes) : bytes;
	writeFileSync(join(dir, file), data);
	kit[`orchard-brand-kit/${folder}/${file}`] = data;
};

for (const { name, folder, width, height, body } of logos) {
	const source = svg(width, height, body);
	save(folder, `${name}.svg`, source);
	for (const w of PNG_WIDTHS) save(folder, `${name}-${w}.png`, png(source, w));
	console.log(`${name}: ${width} x ${height}; PNG ${PNG_WIDTHS.map((w) => `${w} x ${Math.round((w * height) / width)}`).join(", ")}`);
}

// The Windows app icon, 16 to 256 px, as the exe carries it. The small sizes are drawn by hand (TILE in make-logo.ts).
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
		"           Every file has one keycap of clear space around the mark. On the tile, that space is inside the tile.",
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
		"- Keep clear space of at least one keycap (the square in the middle of the mark) on every side of the mark. The files include it.",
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
console.log(`${Object.keys(kit).length} files; zip ${(zip.length / 1024).toFixed(0)} KB`);
