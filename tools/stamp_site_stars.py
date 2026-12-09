"""Write the GitHub star count into the landing page when it is published (.github/workflows/pages.yml).

Usage: python3 tools/stamp_site_stars.py site/index.html <count>

Each GitHub link on the page (<a ... data-gh ... aria-label="Orchard on GitHub">) reads "Star" until it has a count.
With a count this writes it in, formatted as Alchemy formats it (847, 1.2k, 12.4k, 128k, 1.2m), and records it with the
time (data-stars, data-stars-at) so the page's script only asks GitHub again once that is an hour old. With anything
else (the GitHub API call failed) the page stays as it is: the links read "Star" and the browser fetches the count.
No token ever reaches the browser.
"""

import sys
import time


def one_decimal(value: float) -> str:
    """Trims to one decimal without rounding up, so 1,999 never reads as 2k."""
    text = str(int(value * 10) / 10)
    return text[:-2] if text.endswith(".0") else text


def short(n: int) -> str:
    if n < 1000:
        return str(n)
    if n < 100_000:
        return one_decimal(n / 1000) + "k"
    if n < 1_000_000:
        return f"{n // 1000}k"
    return one_decimal(n / 1_000_000) + "m"


def main() -> int:
    path, raw = sys.argv[1], (sys.argv[2] if len(sys.argv) > 2 else "").strip()
    if not raw.isdigit():
        print(f"No star count ({raw!r}); the links read \"Star\" until the browser fetches it.")
        return 0

    n = int(raw)
    with open(path, encoding="utf-8") as f:
        html = f.read()

    link = 'data-gh href="https://github.com/jiaweing/orchard" target="_blank" rel="noopener" aria-label="Orchard on GitHub"'
    count = "<span data-stars-count>Star</span>"
    if link not in html or count not in html:
        print("No star placeholders found in " + path)
        return 1

    label = f"Orchard on GitHub, {n} star" + ("" if n == 1 else "s")
    stamped = link.replace(
        'data-gh ', f'data-gh data-stars="{n}" data-stars-at="{int(time.time() * 1000)}" '
    ).replace('aria-label="Orchard on GitHub"', f'aria-label="{label}"')
    html = html.replace(link, stamped)
    if n:
        html = html.replace(count, f"<span data-stars-count>{short(n)}</span>")

    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write(html)
    print(f"Star count {n} written into {path}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
