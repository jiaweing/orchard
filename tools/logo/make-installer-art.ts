// Orchard Setup art (installer/images): the sidebar on the Welcome and Finish pages, the small mark in the
// top corner of the other pages, and the keyboard at the foot of the Installing page. Light for a light Windows theme, dark for a dark one (WizardStyle=modern dynamic).
// Usage: bun tools/logo/make-installer-art.ts [proofDir]
// Only brand kit colours (site/brand): Ink, Paper, White and the zinc greys. The wordmark is Segoe UI Semibold
// as outlines, the same as the brand kit's.
import { Resvg } from "@resvg/resvg-js";
import opentype from "opentype.js";
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { INK, PAPER, mark, n } from "./make-logo";

const root = join(import.meta.dir, "..", "..");
const images = join(root, "installer", "images");
const proof = process.argv[2];
mkdirSync(images, { recursive: true });

const png = (svg: string, width: number) =>
	Buffer.from(new Resvg(svg, { fitTo: { mode: "width", value: width }, shapeRendering: 2 }).render().asPng());

// The mark in pixels: visible width m, centre (cx, cy). Hole and corner follow the master (160 and 40 of 432).
const bloom = (cx: number, cy: number, m: number, fill: string, h = (m * 160) / 432) =>
	`<path fill="${fill}" fill-rule="evenodd" d="${mark(cx, cy, m, h, h / 4, 0.426)}"/>`;

const face = opentype.loadSync("C:/Windows/Fonts/seguisb.ttf");
const TRACKING = -3 / 104; // the brand kit's wordmark tracking
/** "Orchard" as outlines, centred on x, cap height sitting on baseline y. */
const wordmark = (x: number, y: number, size: number, fill: string) => {
	const spacing = { kerning: true, letterSpacing: TRACKING };
	const box = face.getPath("Orchard", 0, 0, size, spacing).getBoundingBox();
	return `<path fill="${fill}" d="${face.getPath("Orchard", x - (box.x1 + box.x2) / 2, y, size, spacing).toPathData(2)}"/>`;
};

const SCHEMES = {
	light: { bg: "#f4f4f5", deck: "#e4e4e7", key: "#ffffff", hero: INK, glyph: PAPER, fg: INK },
	dark: { bg: INK, deck: "#18181b", key: "#27272a", hero: PAPER, glyph: INK, fg: PAPER },
} as const;
type Scheme = keyof typeof SCHEMES;

// Sidebar, drawn on a grid 164 wide. Its height follows the size Inno Setup asks for, so nothing is stretched.
// Top: the mark and the wordmark. Bottom: the left corner of a Magic Keyboard, the globe key in the mark's colour.
const U = 22, GAP = 4, PITCH = U + GAP, R = 5.5;
const ROWS = [
	[1, 1, 1, 1, 1, 1, 1, 1],
	[1.5, 1, 1, 1, 1, 1, 1, 1],
	[1.75, 1, 1, 1, 1, 1, 1, 1],
	[2.25, 1, 1, 1, 1, 1, 1, 1],
	[1, 1, 1, 1.25, 5],
];

function sidebar(W: number, H: number, scheme: Scheme) {
	const c = SCHEMES[scheme];
	const Hu = (H * 164) / W;
	const s: string[] = [`<rect width="164" height="${n(Hu)}" fill="${c.bg}"/>`];

	// Keyboard deck: left and bottom edges show, it runs off the right edge and fades out at the top.
	const DX = 14, PADK = 6, bottom = Hu - 14;
	const keysH = ROWS.length * PITCH - GAP;
	const deckTop = bottom - keysH - 2 * PADK;
	s.push(`<rect x="${DX}" y="${n(deckTop)}" width="200" height="${n(bottom - deckTop)}" rx="12" fill="${c.deck}"/>`);
	ROWS.forEach((row, r) => {
		let x = DX + PADK;
		const y = deckTop + PADK + r * PITCH;
		row.forEach((w, i) => {
			const kw = w * PITCH - GAP;
			const globe = r === ROWS.length - 1 && i === 0;
			s.push(`<rect x="${n(x)}" y="${n(y)}" width="${n(kw)}" height="${U}" rx="${R}" fill="${globe ? c.hero : c.key}"/>`);
			if (globe) {
				const gx = x + kw / 2, gy = y + U / 2;
				s.push(`<g fill="none" stroke="${c.glyph}" stroke-width="1.25"><circle cx="${n(gx)}" cy="${n(gy)}" r="5.25"/><ellipse cx="${n(gx)}" cy="${n(gy)}" rx="2.2" ry="5.25"/><path d="M${n(gx - 5.25)} ${n(gy)}H${n(gx + 5.25)}"/></g>`);
			}
			x += kw + GAP;
		});
	});
	const fadeTop = deckTop - 2, fadeEnd = deckTop + PADK + 2.2 * PITCH;
	s.push(`<defs><linearGradient id="fade" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="${c.bg}"/><stop offset="0.35" stop-color="${c.bg}" stop-opacity="0.85"/><stop offset="1" stop-color="${c.bg}" stop-opacity="0"/></linearGradient></defs>`);
	s.push(`<rect y="${n(fadeTop)}" width="164" height="${n(fadeEnd - fadeTop)}" fill="url(#fade)"/>`);

	// The mark and the wordmark, centred in the space above the keyboard.
	const M = 50, WORD = 20, between = 17;
	const groupH = M + between + WORD * 0.7;
	const top = (fadeTop + PITCH * 0.6 - groupH) / 2;
	s.push(bloom(82, top + M / 2, M, c.fg));
	s.push(wordmark(82, top + M + between + WORD * 0.7, WORD, c.fg));

	return `<svg xmlns="http://www.w3.org/2000/svg" width="${W}" height="${H}" viewBox="0 0 164 ${n(Hu)}">${s.join("")}</svg>`;
}

// The keyboard on the Installing page (installer/progress-bar.iss): a whole Magic Keyboard as wide as the progress
// bar, sitting at the foot of the page and fading out towards the bar, the globe key in the mark's colour. The same
// keys as the sidebar's, one step larger. Transparent, so it sits on Setup's own page colour (white, or #2b2b2b in dark).
// Drawn on a grid 417 wide (the bar's width at 100%), keys on whole pixels there.
const KU = 24, KPITCH = KU + GAP, KR = 6, KPAD = 7, KW = 417;
const KROWS = [
	[1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1.5],
	[1.5, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1],
	[1.75, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1.75],
	[2.25, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2.25],
	[1, 1, 1, 1.25, 5, 1.25, 1, -1, -2, -1], // -1: an arrow key, half height; -2: the up and down arrows
];
const KH = KROWS.length * KPITCH - GAP + 2 * KPAD;
const KEYS = {
	light: { deck: "#e4e4e7", key: "#ffffff", hero: INK, glyph: PAPER },
	dark: { deck: "#18181b", key: "#3f3f46", hero: PAPER, glyph: INK },
} as const;

function keyboard(scheme: Scheme) {
	const c = KEYS[scheme];
	const s: string[] = [`<rect width="${KW - 1}" height="${KH}" rx="13" fill="${c.deck}"/>`];
	const half = (KU - 2) / 2;
	KROWS.forEach((row, r) => {
		let x = KPAD;
		const y = KPAD + r * KPITCH;
		row.forEach((w, i) => {
			const kw = w < 0 ? KU : w * KPITCH - GAP;
			if (w === -2) for (const dy of [0, half + 2]) s.push(`<rect x="${x}" y="${y + dy}" width="${KU}" height="${half}" rx="3.5" fill="${c.key}"/>`);
			else if (w === -1) s.push(`<rect x="${x}" y="${y + half + 2}" width="${KU}" height="${half}" rx="3.5" fill="${c.key}"/>`);
			else {
				const globe = r === KROWS.length - 1 && i === 0;
				s.push(`<rect x="${n(x)}" y="${y}" width="${n(kw)}" height="${KU}" rx="${KR}" fill="${globe ? c.hero : c.key}"/>`);
				if (globe) {
					const gx = x + kw / 2, gy = y + KU / 2;
					s.push(`<g fill="none" stroke="${c.glyph}" stroke-width="1.35"><circle cx="${n(gx)}" cy="${n(gy)}" r="5.75"/><ellipse cx="${n(gx)}" cy="${n(gy)}" rx="2.4" ry="5.75"/><path d="M${n(gx - 5.75)} ${n(gy)}H${n(gx + 5.75)}"/></g>`);
				}
			}
			x += kw + GAP;
		});
	});
	// The same fade as the sidebar's: nothing at the top edge, a hint by a third of the way, whole from the third row.
	const fadeEnd = KPAD + 2.2 * KPITCH;
	const fade = `<defs><linearGradient id="fade" gradientUnits="userSpaceOnUse" x1="0" y1="0" x2="0" y2="${n(fadeEnd)}"><stop offset="0" stop-color="#fff" stop-opacity="0"/><stop offset="0.35" stop-color="#fff" stop-opacity="0.15"/><stop offset="1" stop-color="#fff"/></linearGradient><mask id="m" maskUnits="userSpaceOnUse" x="0" y="0" width="${KW}" height="${KH}"><rect width="${KW}" height="${KH}" fill="url(#fade)"/></mask></defs>`;
	return `<svg xmlns="http://www.w3.org/2000/svg" width="${KW}" height="${KH}" viewBox="0 0 ${KW} ${KH}">${fade}<g mask="url(#m)">${s.join("")}</g></svg>`;
}
// The bar's width at each Windows scale Setup lays itself out for (100, 125, 150, 175 and 200%).
const KEY_SIZES = [417, 487, 626, 695, 834];

// Small mark in the top corner: the bare mark with one keycap of clear space, as every brand kit file has it
// (mark 432 in a 736 canvas). Snapped so the mark and its hole sit on whole pixels.
const SMALL: Record<number, [number, number]> = { 55: [33, 13], 69: [41, 15], 83: [49, 19], 110: [64, 24], 138: [80, 30] };
const small = (S: number, fill: string) => {
	const [m, h] = SMALL[S];
	return `<svg xmlns="http://www.w3.org/2000/svg" width="${S}" height="${S}" viewBox="0 0 ${S} ${S}">${bloom(S / 2, S / 2, m, fill, h)}</svg>`;
};

const SIZES = [[164, 314], [192, 386], [246, 459], [273, 556], [328, 604]];
for (const scheme of ["light", "dark"] as Scheme[]) {
	const tag = scheme === "dark" ? "dark-" : "";
	for (const [W, H] of SIZES) writeFileSync(join(images, `wizard-${tag}${W}.png`), png(sidebar(W, H, scheme), W));
	for (const S of Object.keys(SMALL).map(Number)) writeFileSync(join(images, `small-${tag}${S}.png`), png(small(S, scheme === "dark" ? PAPER : INK), S));
	for (const W of KEY_SIZES) writeFileSync(join(images, `keys-${tag}${W}.png`), png(keyboard(scheme), W));
}
console.log("installer/images: wizard, small and keys, light and dark");

if (proof) {
	mkdirSync(proof, { recursive: true });
	for (const scheme of ["light", "dark"] as Scheme[]) {
		writeFileSync(join(proof, `sidebar-${scheme}.svg`), sidebar(164, 314, scheme) + "\n");
		writeFileSync(join(proof, `sidebar-${scheme}-x3.png`), png(sidebar(328, 604, scheme), 984));
		// The Installing page's keyboard on Setup's page colour, as it is seen.
		const page = scheme === "dark" ? "#2b2b2b" : "#ffffff";
		writeFileSync(join(proof, `keys-${scheme}-x2.png`), png(keyboard(scheme).replace("<defs>", `<rect width="${KW}" height="${KH}" fill="${page}"/><defs>`), 834));
	}
}
