#!/usr/bin/env python3
"""Probably Stolen AI Bridge CLI — thin client for the in-game API.

Usage:
  python ps.py state | inventory | client | queue | ping
  python ps.py debug   (debug endpoints)
  python ps.py act <action> [json-extra]
      e.g. python ps.py act open_shutter
           python ps.py act call_next
           python ps.py act place_sell "{\"uid\": 123}"
"""
import json
import sys
import urllib.request

BASE = "http://127.0.0.1:39777"


def get(path):
    with urllib.request.urlopen(BASE + path, timeout=10) as r:
        return json.loads(r.read().decode("utf-8"))


def post(path, payload):
    data = json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(BASE + path, data=data,
                                 headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=15) as r:
        return json.loads(r.read().decode("utf-8"))


def show(obj):
    print(json.dumps(obj, ensure_ascii=False, indent=1))


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        return
    cmd = sys.argv[1]
    if cmd == "act":
        if len(sys.argv) < 3:
            print("act needs an action name")
            return
        payload = {"action": sys.argv[2]}
        if len(sys.argv) > 3:
            payload.update(json.loads(sys.argv[3]))
        show(post("/api/action", payload))
    elif cmd == "debug":
        show({"inventory": get("/api/debug/inventory"),
              "grids": get("/api/debug/grids")})
    elif cmd == "dialogue":
        show(get("/api/dialogue"))
    elif cmd == "bargain":
        show(get("/api/bargain"))
    elif cmd == "dialogue_auto":
        # advance until the conversation ends (max 40 steps)
        import time
        for _ in range(40):
            d = get("/api/dialogue")
            if d.get("isEnd") or (not d.get("active") and not d.get("text")):
                show({"done": True, "last": d})
                return
            txt = (d.get("text") or "")[:60]
            print(">>", txt)
            if d.get("isChoice"):
                choices = d.get("choices") or []
                for c in choices:
                    print("   [%d]%s %s" % (c.get("index"), c.get("text"),
                                           "" if c.get("enabled") else "(disabled)"))
                pick = next((c["index"] for c in choices if c.get("enabled")), 0)
                print("   -> pick", pick)
                post("/api/action", {"action": "dialogue_choice", "index": pick})
            else:
                post("/api/action", {"action": "dialogue_advance"})
            time.sleep(0.8)
        show({"done": False, "warning": "step limit"})
    elif cmd in ("state", "inventory", "client", "queue", "ping", "newgame"):
        show(get("/api/" + cmd))
    else:
        print("unknown command:", cmd)
        print(__doc__)


if __name__ == "__main__":
    main()
