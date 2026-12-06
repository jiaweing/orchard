"""Write the GitHub star count into the landing page when it is published (.github/workflows/pages.yml).

Usage: python3 tools/stamp_site_stars.py site/index.html <count>

The page carries the count hidden (<span class="stars" data-stars hidden>). With a count this shows it; with anything
else (the GitHub API call failed) the page stays as it is, so no number is shown. No token ever reaches the browser:
the count is fetched on the build runner and baked into static HTML.
"""

import sys


def short(n: int) -> str:
    if n < 1000:
        return str(n)
    text = f"{n / 1000:.1f}".rstrip("0").rstrip(".")
    return text + "k"


def main() -> int:
    path, raw = sys.argv[1], (sys.argv[2] if len(sys.argv) > 2 else "").strip()
    if not raw.isdigit():
        print(f"No star count ({raw!r}); the count stays hidden.")
        return 0

    n = int(raw)
    with open(path, encoding="utf-8") as f:
        html = f.read()

    label = f"{n} star" + ("" if n == 1 else "s") + " on GitHub"
    shown = html.replace(
        '<span class="stars" data-stars hidden>',
        f'<span class="stars" data-stars title="{label}">',
    ).replace("<span data-stars-count></span>", f"<span data-stars-count>{short(n)}</span>")
    if shown == html:
        print("No star placeholders found in " + path)
        return 1

    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write(shown)
    print(f"Star count {n} written into {path}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
