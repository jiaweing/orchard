// Orchard final logo assets: Keycap bloom. Usage: bun make-logo.ts <outDir>
// The brand kit on the website (site/brand) is made from the same shapes by make-brand-kit.ts.
import { Resvg } from "@resvg/resvg-js";
import pngToIco from "png-to-ico";
import { writeFileSync, mkdirSync } from "node:fs";

export const INK = "#09090b", PAPER = "#fafafa";
const font = { fontFiles: ["C:/Windows/Fonts/SegUIVar.ttf"], loadSystemFonts: false, defaultFontFamily: "Segoe UI Variable" };
export const png = (s: string, w?: number) =>
	Buffer.from(new Resvg(s, { font, fitTo: w ? { mode: "width", value: w } : { mode: "original" }, shapeRendering: 2 }).render().asPng());
export const n = (v: number) => +v.toFixed(3);

// Master path in a 512 box: four circles (centres 256 +- 92, radius 124) joined, rounded-square hole (160, radius 40).
export const MASTER =
	"M256 80.86 A124 124 0 1 1 431.14 256 A124 124 0 1 1 256 431.14 A124 124 0 1 1 80.86 256 A124 124 0 1 1 256 80.86 Z M216 176 H296 A40 40 0 0 1 336 216 V296 A40 40 0 0 1 296 336 H216 A40 40 0 0 1 176 296 V216 A40 40 0 0 1 216 176 Z";

// The mark as one evenodd path, drawn in pixels: centre (cx, cy), full width m, hole width h, hole corner k.
export function mark(cx: number, cy: number, m: number, h: number, k: number, ratio = 0.4375) {
	const o = (m / 2) * ratio, r = m / 2 - o, e = Math.sqrt(r * r - o * o);
	const a = `A${n(r)} ${n(r)} 0 1 1`;
	const outer = `M${n(cx)} ${n(cy - o - e)} ${a} ${n(cx + o + e)} ${n(cy)} ${a} ${n(cx)} ${n(cy + o + e)} ${a} ${n(cx - o - e)} ${n(cy)} ${a} ${n(cx)} ${n(cy - o - e)} Z`;
	const x0 = cx - h / 2, y0 = cy - h / 2, x1 = cx + h / 2, y1 = cy + h / 2, c = `A${n(k)} ${n(k)} 0 0 1`;
	const hole = `M${n(x0 + k)} ${n(y0)} H${n(x1 - k)} ${c} ${n(x1)} ${n(y0 + k)} V${n(y1 - k)} ${c} ${n(x1 - k)} ${n(y1)} H${n(x0 + k)} ${c} ${n(x0)} ${n(y1 - k)} V${n(y0 + k)} ${c} ${n(x0 + k)} ${n(y0)} Z`;
	return `${outer} ${hole}`;
}
const wrap = (size: number, inner: string) => `<svg xmlns="http://www.w3.org/2000/svg" width="${size}" height="${size}" viewBox="0 0 ${size} ${size}">${inner}</svg>`;

// Tray glyphs: the bare mark, edge to edge, hole on whole pixels. [hole px, corner px]
const TRAY: Record<number, number[]> = { 16: [4, 0.75], 20: [6, 1.25], 24: [8, 1.75], 32: [10, 2.5] };
export const trayGlyph = (size: number, fg: string) => {
	const [h, k] = TRAY[size];
	return wrap(size, `<path fill="${fg}" fill-rule="evenodd" d="${mark(size / 2, size / 2, size, h, k)}"/>`);
};

// App icon: ink tile, paper mark. The tile is the mark with one keycap (the hole) of clear space on every side:
// on a 752 grid the mark is 432 and the hole 160, the same shape as MASTER. The tile fills its canvas, so the room
// is between the mark and the tile's edge. [mark px, hole px, corner px, tile radius px]; the sizes Windows uses
// are tuned by hand onto whole pixels, and orchard.ico (also Setup's and the uninstaller's) is made from them.
const TILE: Record<number, number[]> = {
	16: [10, 4, 0.75, 3.5],
	20: [12, 4, 1, 4.5],
	24: [14, 4, 1, 5.5],
	32: [18, 6, 1.5, 7],
	40: [24, 8, 2, 9],
	48: [28, 10, 2.5, 11],
	64: [36, 14, 3.5, 14.5],
	128: [74, 26, 6.5, 29],
	256: [148, 54, 13.5, 58],
};
export const APP_ICON_SIZES = Object.keys(TILE).map(Number);
export const tileBody = (size: number, bg = INK, fg = PAPER) => {
	const [m, h, k, rx] = TILE[size] ?? [(size * 432) / 752, (size * 160) / 752, (size * 40) / 752, size * 0.2266];
	return `<rect width="${size}" height="${size}" rx="${n(rx)}" fill="${bg}"/><path fill="${fg}" fill-rule="evenodd" d="${mark(size / 2, size / 2, m, h, k, 0.426)}"/>`;
};
export const tile = (size: number, bg = INK, fg = PAPER) => wrap(size, tileBody(size, bg, fg));

if (import.meta.main) {
	const out = process.argv[2] ?? "final";
	mkdirSync(out, { recursive: true });
	// 1. SVG masters
	writeFileSync(`${out}/orchard-mark.svg`, `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512"><path fill="currentColor" fill-rule="evenodd" d="${MASTER}"/></svg>\n`);
	writeFileSync(`${out}/orchard-mark-black.svg`, `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512"><path fill="${INK}" fill-rule="evenodd" d="${MASTER}"/></svg>\n`);
	writeFileSync(`${out}/orchard-mark-white.svg`, `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512"><path fill="${PAPER}" fill-rule="evenodd" d="${MASTER}"/></svg>\n`);
	writeFileSync(`${out}/orchard-icon.svg`, tile(512) + "\n");
	writeFileSync(`${out}/orchard-icon-512.png`, png(tile(512)));
	writeFileSync(`${out}/orchard-icon-1024.png`, png(tile(512), 1024));

	// 2. Tray icons. "light" = for a light taskbar (ink glyph), "dark" = for a dark taskbar (paper glyph).
	mkdirSync(`${out}/tray`, { recursive: true });
	for (const [name, fg] of [["light", INK], ["dark", PAPER]] as const) {
		const bufs: Buffer[] = [];
		for (const s of [16, 20, 24, 32]) {
			const b = png(trayGlyph(s, fg));
			writeFileSync(`${out}/tray/tray-${name}-${s}.png`, b);
			writeFileSync(`${out}/tray/tray-${name}-${s}.svg`, trayGlyph(s, fg) + "\n");
			bufs.push(b);
		}
		writeFileSync(`${out}/tray-${name}.ico`, await pngToIco(bufs));
	}

	// 3. Exe icon, 16 to 256 (copy to src/Orchard/Assets/orchard.ico)
	writeFileSync(`${out}/orchard.ico`, await pngToIco(APP_ICON_SIZES.map((s) => png(tile(s)))));

	// 4. Proof sheet: every tray size and every ico size, enlarged with hard pixels, on light and dark.
	const uri = (b: Buffer) => `data:image/png;base64,${b.toString("base64")}`;
	let body = "", y = 30;
	for (const [bar, fg] of [["#f3f3f3", INK], ["#202020", PAPER]]) {
		body += `<rect x="20" y="${y}" width="1160" height="230" rx="20" fill="${bar}"/>`;
		let x = 50;
		for (const s of [16, 20, 24, 32]) {
			const z = 6;
			body += `<image x="${x}" y="${y + 115 - (s * z) / 2}" width="${s * z}" height="${s * z}" image-rendering="optimizeSpeed" href="${uri(png(trayGlyph(s, fg)))}"/>`;
			x += s * z + 30;
		}
		for (const s of [16, 20, 24, 32]) {
			body += `<image x="${x}" y="${y + 115 - s / 2}" width="${s}" height="${s}" href="${uri(png(trayGlyph(s, fg)))}"/>`;
			x += s + 22;
		}
		y += 250;
	}
	for (const bar of ["#f3f3f3", "#202020"]) {
		body += `<rect x="20" y="${y}" width="1160" height="300" rx="20" fill="${bar}"/>`;
		let x = 50;
		for (const s of [16, 20, 24, 32, 40, 48]) {
			const z = 4;
			body += `<image x="${x}" y="${y + 110 - (s * z) / 2}" width="${s * z}" height="${s * z}" image-rendering="optimizeSpeed" href="${uri(png(tile(s)))}"/>`;
			x += s * z + 24;
		}
		x = 50;
		for (const s of [16, 20, 24, 32, 40, 48, 64]) {
			body += `<image x="${x}" y="${y + 250 - s / 2}" width="${s}" height="${s}" href="${uri(png(tile(s)))}"/>`;
			x += s + 20;
		}
		body += `<image x="${880}" y="${y + 22}" width="256" height="256" href="${uri(png(tile(256)))}"/>`;
		y += 320;
	}
	writeFileSync(`${out}/proof-sizes.png`, png(`<svg xmlns="http://www.w3.org/2000/svg" width="1200" height="${y + 10}" viewBox="0 0 1200 ${y + 10}"><rect width="1200" height="${y + 10}" fill="#ffffff"/>${body}</svg>`));
	console.log("done", out);
}
