"""Write the commit the site is published from into the pages when it is published (.github/workflows/pages.yml).

Usage: python3 tools/stamp_site_build.py <commit sha> site/assets/trace.js site/404.html

trace.js holds `var BUILD = 'dev';` and the 404 page `<span class="tr-code" data-build>dev</span>`; both become the
first 7 characters of the commit, so an error id someone reports can be matched to the code that was live. Without a
commit (not a hex sha) the files keep "dev", which the page shows without a link.
"""

import re
import sys


def main() -> int:
    raw = (sys.argv[1] if len(sys.argv) > 1 else "").strip()
    if not re.fullmatch(r"[0-9a-f]{7,40}", raw):
        print(f"No commit ({raw!r}); the pages keep 'dev'.")
        return 0
    short = raw[:7]
    for path in sys.argv[2:]:
        with open(path, encoding="utf-8") as f:
            text = f.read()
        text, n = re.subn(r"(var BUILD = ')[^']*(';)", rf"\g<1>{short}\g<2>", text)
        text, m = re.subn(r"(data-build>)[^<]*(<)", rf"\g<1>{short}\g<2>", text)
        if n + m == 0:
            print(f"Expected a build placeholder in {path}, found none")
            return 1
        with open(path, "w", encoding="utf-8", newline="") as f:
            f.write(text)
        print(f"Build {short} written into {path} ({n + m} place(s))")
    return 0


if __name__ == "__main__":
    sys.exit(main())
