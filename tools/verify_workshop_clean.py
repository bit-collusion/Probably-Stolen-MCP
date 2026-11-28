#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Assert that the running AIBridge came from Steam Workshop, not Mods/AIBridge."""

import json
from pathlib import Path
import urllib.request

BASE = "http://127.0.0.1:39777"
REPORT = Path(__file__).with_name("workshop_clean_last.json")


def get(path):
    with urllib.request.urlopen(BASE + path, timeout=60) as response:
        return json.load(response)


def main():
    ping = get("/api/ping")
    scan = get("/api/modscan")
    text = scan.get("report") or ""
    normalized = text.replace("\\", "/").lower()
    from_workshop = "/steamapps/workshop/content/4348910/" in normalized
    local_loaded = "/mods/aibridge" in normalized and not from_workshop
    clean = bool(ping.get("ok")) and from_workshop and not local_loaded
    result = {
        "ok": clean,
        "ping": ping,
        "loadedFromWorkshop": from_workshop,
        "loadedFromLocalMods": local_loaded,
        "scanReport": text,
    }
    REPORT.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
    print("WORKSHOP_CLEAN " + json.dumps({k: v for k, v in result.items() if k != "scanReport"}, ensure_ascii=False))
    if not clean:
        print("Expected the scan path to contain steamapps/workshop/content/4348910/<publishedfileid>.")
        print("Disable or remove Mods/AIBridge, subscribe to the uploaded item, enable it, then restart the game.")
        raise SystemExit(1)


if __name__ == "__main__":
    main()
