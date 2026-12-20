#!/usr/bin/env python3
"""Writes Nearside's feature list into the README and the website from docs/features.json.

Each target has a block between `features:start` and `features:end` comments; only that block
is replaced. Run it after changing docs/features.json:

    python3 scripts/features.py          # write
    python3 scripts/features.py --check  # fail if a block is out of date (CI)
"""

import html
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
SOURCE = ROOT / "docs" / "features.json"

# 24-pixel line icons, drawn with the text colour (stroke="currentColor").
ICONS = {
    "windows": '<rect x="3" y="5" width="12" height="10" rx="2"/><rect x="9" y="9" width="12" height="10" rx="2"/>',
    "lock": '<rect x="5" y="11" width="14" height="9" rx="2"/><path d="M8 11V8a4 4 0 0 1 8 0v3"/>',
    "grid": '<rect x="4" y="4" width="6" height="6" rx="1.5"/><rect x="14" y="4" width="6" height="6" rx="1.5"/><rect x="4" y="14" width="6" height="6" rx="1.5"/><rect x="14" y="14" width="6" height="6" rx="1.5"/>',
    "bell": '<path d="M6 16V11a6 6 0 0 1 12 0v5l1.5 2h-15z"/><path d="M10 20.5a2 2 0 0 0 4 0"/>',
    "message": '<path d="M4 6a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H10l-4 3.5V17H6a2 2 0 0 1-2-2z"/>',
    "phone": '<path d="M6.5 3.5h3l1.5 4-2 1.3a10 10 0 0 0 6.2 6.2l1.3-2 4 1.5v3a2 2 0 0 1-2.2 2A16 16 0 0 1 4.5 5.7a2 2 0 0 1 2-2.2z"/>',
    "person": '<circle cx="12" cy="8.5" r="3.5"/><path d="M5 20a7 7 0 0 1 14 0"/>',
    "headset": '<path d="M4 15v-3a8 8 0 0 1 16 0v3"/><rect x="3.5" y="14" width="4" height="6" rx="1.5"/><rect x="16.5" y="14" width="4" height="6" rx="1.5"/>',
    "clipboard": '<rect x="5" y="4.5" width="14" height="16" rx="2.5"/><rect x="9" y="3" width="6" height="3.5" rx="1.2"/>',
    "photo": '<rect x="3.5" y="5" width="17" height="14" rx="2.5"/><circle cx="9" cy="10" r="1.8"/><path d="M4 17l5-4.5 4 3.5 3-2.5 4 3.5"/>',
    "arrows": '<path d="M4 8h14l-3.5-3.5M20 16H6l3.5 3.5"/>',
    "folder": '<path d="M3.5 7a2 2 0 0 1 2-2h4l2 2h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2h-13a2 2 0 0 1-2-2z"/>',
    "play": '<circle cx="12" cy="12" r="8.5"/><path d="M10.5 8.8v6.4l5-3.2z"/>',
    "battery": '<rect x="3" y="8" width="16" height="8" rx="2"/><path d="M21 11v2"/><path d="M6 11v2M9 11v2"/>',
    "camera": '<rect x="3" y="7" width="13" height="10" rx="2"/><path d="M16 11l5-3v8l-5-3z"/>',
    "cable": '<path d="M9 3v4M15 3v4"/><rect x="7" y="7" width="10" height="6" rx="1.5"/><path d="M12 13v3a4 4 0 0 1-4 4H6"/>',
}

FULL_NOTE = "Needs Wireless debugging"


def load():
    data = json.loads(SOURCE.read_text(encoding="utf-8"))
    categories = {c["id"]: c["name"] for c in data["categories"]}
    for feature in data["features"]:
        assert feature["category"] in categories, f"{feature['id']}: unknown category"
        assert feature["setup"] in ("both", "full", "partial"), f"{feature['id']}: setup"
        assert feature["setup"] != "partial" or feature.get("simpleNote"), f"{feature['id']}: simpleNote"
        assert feature["icon"] in ICONS, f"{feature['id']}: no icon {feature['icon']}"
    return data


def readme_block(data):
    lines = []
    for feature in data["features"]:
        line = f"- **{feature['name']}.** {feature['line']}"
        if feature["setup"] == "full":
            line += " *(Needs Wireless debugging)*"
        elif feature["setup"] == "partial":
            line += f" *(Without Wireless debugging: {feature['simpleNote'][0].lower()}{feature['simpleNote'][1:].rstrip('.')}.)*"
        lines.append(line)
    lines.append("")
    lines.append("Nearside works with or without Android's Wireless debugging. Without it, Nearside needs only its")
    lines.append("phone app, and you can turn it on later without pairing again: see [Getting started](docs/getting-started.md#two-ways-to-set-up).")
    return "\n".join(lines)


def site_block(data, indent="      "):
    out = ['<svg class="sprite" aria-hidden="true"><defs>']
    used = sorted({f["icon"] for f in data["features"]})
    for name in used:
        out.append(f'  <symbol id="i-{name}" viewBox="0 0 24 24">{ICONS[name]}</symbol>')
    out.append("</defs></svg>")
    out.append('<div class="groups">')
    for category in data["categories"]:
        features = [f for f in data["features"] if f["category"] == category["id"]]
        if not features:
            continue
        out.append('  <div class="group">')
        out.append(f'    <h3>{html.escape(category["name"])}</h3>')
        out.append("    <ul>")
        for f in features:
            text = f'<span class="line">{html.escape(f["short"])}</span>'
            if f["setup"] == "partial":
                text += f'<span class="line simple">{html.escape(f["simpleNote"])}</span>'
            if f["setup"] == "full":
                text += f'<span class="needs"> ({FULL_NOTE})</span>'
            out.append(
                f'      <li data-setup="{f["setup"]}"><svg><use href="#i-{f["icon"]}"/></svg>'
                f'<div><b>{html.escape(f["name"])}</b>{text}</div></li>'
            )
        out.append("    </ul>")
        out.append("  </div>")
    out.append("</div>")
    return "\n".join(indent + line if line else line for line in out)


TARGETS = [
    (ROOT / "README.md", "<!-- features:start -->", "<!-- features:end -->", readme_block),
    (ROOT / "site" / "index.html", "<!-- features:start -->", "<!-- features:end -->", site_block),
]


def main():
    check = "--check" in sys.argv
    data = load()
    stale = []
    for path, start, end, build in TARGETS:
        text = path.read_text(encoding="utf-8")
        pattern = re.compile(re.escape(start) + r"\n(?:.*?\n)?([ \t]*)" + re.escape(end), re.S)
        match = pattern.search(text)
        if not match:
            sys.exit(f"{path.relative_to(ROOT)}: no {start} ... {end} block")
        new = f"{start}\n{build(data)}\n{match.group(1)}{end}"
        if new == match.group(0):
            continue
        stale.append(path.relative_to(ROOT))
        if not check:
            path.write_text(text[: match.start()] + new + text[match.end():], encoding="utf-8")
    if check and stale:
        sys.exit("Out of date with docs/features.json: " + ", ".join(map(str, stale))
                 + ". Run python3 scripts/features.py.")
    for path in stale:
        print(f"wrote {path}")


if __name__ == "__main__":
    main()
