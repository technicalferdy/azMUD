#!/usr/bin/env bash
# Marks the PNP (src/AzMud.Mobile/Presets/DSLMUD/DSLPNP.xml) with a new version, the date and time (UTC), so players' azMUD
# offers it. Run it after changing the PNP, then put that file on Google Drive in place of the old one (right-click the
# file there › Manage versions › Upload new version: its link stays the same).
set -euo pipefail
file="$(cd "$(dirname "$0")/.." && pwd)/src/AzMud.Mobile/Presets/DSLMUD/DSLPNP.xml"
python3 - "$file" <<'P'
import re, sys, datetime
path = sys.argv[1]
text = open(path, encoding='utf-8', newline='').read()
version = datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%d.%H%M')
mark = f'<!-- pnp-version: {version} -->'
text, n = re.subn(r'<!--\s*pnp-version:[^>]*-->', mark, text, count=1)
if not n:
    text = text.replace('<cmud>', mark + '\n<cmud>', 1)
open(path, 'w', encoding='utf-8', newline='').write(text)
print(f'PNP version {version}\nNow upload it to Google Drive (Manage versions): {path}')
P
