"""Write the version of the latest Orchard release into the landing page when it is published (.github/workflows/pages.yml).

Usage: python3 tools/stamp_site_version.py site/index.html <tag>

The hero pill reads "Version <span data-version>X.Y.Z</span>" and the app demo shows the same number on its About page and
under its sidebar, so the page always names the version that its Download buttons fetch. With a tag that is not a version
(the GitHub API call failed) the page keeps the version written in the file.
"""

import re
import sys


def main() -> int:
    path, raw = sys.argv[1], (sys.argv[2] if len(sys.argv) > 2 else "").strip()
    m = re.fullmatch(r"v?(\d+\.\d+\.\d+)", raw)
    if not m:
        print(f"No release version ({raw!r}); the page keeps the version written in it.")
        return 0

    with open(path, encoding="utf-8") as f:
        html = f.read()
    html, n = re.subn(r"<span data-version>[^<]*</span>", f"<span data-version>{m.group(1)}</span>", html)
    if n != 1:
        print(f"Expected one version placeholder in {path}, found {n}")
        return 1

    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write(html)
    print(f"Version {m.group(1)} written into {path}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
