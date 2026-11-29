# -*- coding: utf-8 -*-
"""Skip days quickly: open shutter, dismiss every queued client (advancing any
dialogue), end day, sleep. For intel-endpoint verification and calendar
fast-forward. NOT a strategy runner: no trades are made.

Usage: python tools/skip_days.py --days 3
"""
import json
import sys
import time
import urllib.request

BASE = "http://127.0.0.1:39777"


def get(path):
    with urllib.request.urlopen(BASE + path, timeout=15) as r:
        return json.load(r)


def act(name, **kw):
    body = json.dumps({"action": name, **kw}).encode()
    req = urllib.request.Request(BASE + "/api/action", data=body,
                                 headers={"Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=20) as r:
            return json.load(r)
    except urllib.error.HTTPError as e:
        try:
            return json.loads(e.read())
        except Exception:
            return {"error": "http %d" % e.code}


def advance_dialogue():
    for _ in range(60):
        d = get("/api/dialogue")
        if not d.get("active"):
            return
        if d.get("isChoice") and d.get("choices"):
            act("dialogue_choice", index=0)
        else:
            act("dialogue_advance")
        time.sleep(0.3)


def skip_one_day():
    st = get("/api/state")
    if st.get("storeState") == "MORNING":
        act("clear_counter")
        act("open_shutter")
        time.sleep(1.0)
    for _ in range(40):
        st = get("/api/state")
        if st.get("dialogueActive"):
            advance_dialogue()
            continue
        if st.get("clientPresent"):
            if st.get("canDismissClient"):
                r = act("dismiss_client")
                if "error" in r:
                    print("  dismiss: %s" % r["error"], flush=True)
                    time.sleep(1.5)
                time.sleep(0.5)
            else:
                # client mid-interaction; wait briefly
                time.sleep(1.0)
            continue
        if st.get("clientQueueCount", 0) > 0 and st.get("canNextClient"):
            r = act("call_next")
            if "error" in r:
                print("  call_next: %s" % r["error"], flush=True)
                time.sleep(1.5)
            time.sleep(0.8)
            continue
        break
    r = act("end_day")
    if "error" in r:
        return r
    time.sleep(1.0)
    act("sleep")
    time.sleep(0.8)
    return act("sleep_confirm")


def main():
    days = 1
    if "--days" in sys.argv:
        days = int(sys.argv[sys.argv.index("--days") + 1])
    for i in range(days):
        st = get("/api/state")
        print("before: state=%s cash=%s queue=%s" %
              (st.get("storeState"), st.get("cash"), st.get("clientQueueCount")), flush=True)
        r = skip_one_day()
        print("  -> %s" % json.dumps(r, ensure_ascii=False)[:150], flush=True)
        time.sleep(1.5)
    st = get("/api/state")
    print("after: state=%s cash=%s" % (st.get("storeState"), st.get("cash")), flush=True)


if __name__ == "__main__":
    main()
