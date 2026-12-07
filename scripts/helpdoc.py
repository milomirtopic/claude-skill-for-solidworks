#!/usr/bin/env python3
"""Fetch one page of the online SOLIDWORKS API help and print it as plain text.

Standard library only (Python 3.6+). Nothing is installed, nothing is written to disk.

Usage
  python helpdoc.py IModelDoc2~ClearSelection2           member of an interface
  python helpdoc.py IFeatureManager~FeatureCut4 --year 2024
  python helpdoc.py IBody2                               interface overview page
  python helpdoc.py swEndConditions_e                    enum page (names ending in _e)
  python helpdoc.py Create_Trimmed_Surface_Feature_Example_VB.htm
  python helpdoc.py https://help.solidworks.com/2025/english/api/sldworksapi/....html
Options
  --year YYYY   help release to use (default 2026)
  --max N       print at most N characters of text (default 15000)
  --url-only    only print the URL that would be fetched

Why it exists: the help site renders its pages with JavaScript; the page content sits in
the page source as a JSON string (field "helpText"). This script pulls that string out,
removes the HTML markup and prints readable text, so an agent can read the official
description of a call before using it.
"""
import argparse
import html
import json
import re
import sys
import urllib.error
import urllib.request

# Releases 2024, 2025, 2026 and 2027 all answered when this script was written (tested with
# IModelDoc2~ClearSelection2). The default is 2026; use --year for an older or newer release.
DEFAULT_YEAR = 2026
BASE = "https://help.solidworks.com/{year}/english/api/"


def build_url(name, year):
    """Turn a short API name into a help URL."""
    if name.startswith("http://") or name.startswith("https://"):
        return name
    base = BASE.format(year=year)
    if name.endswith(".htm") or name.endswith(".html"):
        # example pages and programming-guide pages live under sldworksapi/
        return base + "sldworksapi/" + name
    if name.endswith("_e"):
        # enumerations live in the swconst namespace
        return (base + "swconst/SolidWorks.Interop.swconst~SolidWorks.Interop.swconst."
                + name + ".html")
    iface, _, member = name.partition("~")
    return (base + "sldworksapi/SolidWorks.Interop.sldworks~SolidWorks.Interop.sldworks."
            + iface + ("~" + member if member else "") + ".html")


def fetch(url):
    req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0 (helpdoc.py)"})
    with urllib.request.urlopen(req, timeout=60) as resp:
        return resp.read().decode("utf-8", "replace")


def extract_page_html(raw):
    """Return the HTML of the help text embedded in the page source."""
    i = raw.find('"helpText":"')
    if i >= 0:
        try:
            text, _ = json.JSONDecoder().raw_decode(raw, i + len('"helpText":'))
            if text:
                return text
        except ValueError:
            pass
    # Fallback for older page layouts: the longest JSON string literal that holds HTML.
    best = ""
    for m in re.finditer(r'"((?:[^"\\]|\\.){2000,})"', raw):
        s = m.group(1)
        if "\\u003c" in s or "<" in s:
            try:
                s2 = json.loads('"' + s + '"')
            except ValueError:
                continue
            if len(s2) > len(best):
                best = s2
    return best or raw


def html_to_text(src):
    t = re.sub(r"(?is)<(script|style).*?</\1>", " ", src)
    t = re.sub(r"(?i)<br\s*/?>|</p>|</tr>|</h\d>|</li>|</div>|</pre>", "\n", t)
    t = re.sub(r"(?i)</td>|</th>", " | ", t)
    t = re.sub(r"<[^>]+>", "", t)
    t = html.unescape(t).replace("\xa0", " ")
    t = re.sub(r"[ \t]+", " ", t)
    t = re.sub(r"\n\s*\n+", "\n", t)
    return t.strip()


def main():
    ap = argparse.ArgumentParser(description="Print a SOLIDWORKS API help page as text.")
    ap.add_argument("name", help="Interface~Member, Interface, enum_e, Example.htm or URL")
    ap.add_argument("--year", type=int, default=DEFAULT_YEAR)
    ap.add_argument("--max", type=int, default=15000)
    ap.add_argument("--url-only", action="store_true")
    a = ap.parse_args()

    url = build_url(a.name, a.year)
    print(url)
    if a.url_only:
        return 0
    try:
        raw = fetch(url)
    except urllib.error.HTTPError as e:
        print("HTTP error %s - check the spelling (case matters) or try another --year" % e.code)
        return 2
    except Exception as e:  # network down, proxy, timeout
        print("fetch failed: %s" % e)
        return 2
    text = html_to_text(extract_page_html(raw))
    # The site answers unknown pages with a generic page (status 200), so check the content.
    key = a.name.split("~")[-1].replace(".html", "").replace(".htm", "")
    is_page = a.name.startswith("http") or a.name.endswith(".htm") or a.name.endswith(".html")
    if not is_page and key and key not in text:
        print("WARNING: '%s' does not occur in the page text - the page probably does not exist "
              "under this name or year (names are case-sensitive; interfaces start with I)." % key)
        return 3
    print(text[:a.max])
    if len(text) > a.max:
        print("\n[... %d more characters, use --max]" % (len(text) - a.max))
    return 0


if __name__ == "__main__":
    sys.exit(main())
