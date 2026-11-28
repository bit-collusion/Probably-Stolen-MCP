# -*- coding: utf-8 -*-
"""Walk through one shop day dumping every counter zone per client."""
import json
import sys
import time
import urllib.request

BASE = "http://127.0.0.1:39777"


def get(path):
    with urllib.request.urlopen(BASE + path, timeout=15) as r:
        return json.load(r)


def post(payload):
    req = urllib.request.Request(
        BASE + "/api/action", data=json.dumps(payload).encode(),
        headers={"Content-Type": "application/json"}, method="POST")
    try:
        with urllib.request.urlopen(req, timeout=15) as r:
            return json.load(r)
    except Exception as e:
        return {"error": str(e)}


def compact(zones):
    return {k: [(i["id"], i["baseValue"], "own" if i["owned"] else "cli")
                for i in v] for k, v in zones.items() if isinstance(v, list)}


st = get("/api/state")
if not st.get("hasRun"):
    print(post({"action": "new_game", "difficulty": "normal",
                "traits": ["saving", "bad_lease"], "skipIntro": False}))
    for _ in range(40):
        time.sleep(1)
        if get("/api/state").get("hasRun"):
            break
print(post({"action": "open_shutter"}).get("result"))
time.sleep(3)
for n in range(8):
    print(post({"action": "call_next"}).get("result"))
    time.sleep(5)
    # advance greeting dialogue
    for _ in range(15):
        d = get("/api/dialogue")
        if d.get("isEnd") or (not d.get("active") and not d.get("text")):
            break
        post({"action": "dialogue_advance"})
        time.sleep(1)
    c = get("/api/client")
    print("== client", n, c.get("name"), c.get("intent"))
    print(json.dumps(compact(get("/api/debug/zones")), ensure_ascii=False))
    for _ in range(4):
        if get("/api/state").get("canDismissClient"):
            break
        post({"action": "dialogue_advance"})
        time.sleep(1)
    print(post({"action": "dismiss_client"}).get("result"))
    time.sleep(3)
    st = get("/api/state")
    if not st.get("canNextClient"):
        print("queue empty; remaining:", st.get("clientQueueCount"))
        break
