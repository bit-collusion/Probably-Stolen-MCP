# -*- coding: utf-8 -*-
"""Controlled experiment: does aggressive markup bargaining hurt reputation
and reduce future customer traffic?

Design (same save snapshot, two groups):
  A control   : never bargain (sell_markup_pct=0, buy_discount_pct=0)
  B treatment : markup 30% on EVERY sale attempt, no success/leave gating

Per group per day we record:
  - reputation snapshot (LL/UL/Sec/BM/Rev) before the day and after sleep
  - every client served: name/id/faction/intent
  - bargain attempts and how often the client left afterwards

Usage:
  python tools/experiment_rep_traffic.py --snapshot snap_abtest.es3 --slot 33 --days 3
"""
import argparse
import json
import os
import shutil
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import agent_loop as al

SAVE_DIR = os.path.expanduser(r"~\AppData\LocalLow\Questing Goose Studio\Probably Stolen")

CONTROL = {
    "sell_markup_pct": 0,
    "buy_discount_pct": 0,
    "action_delay": 0.6,
}
TREATMENT = {
    "sell_markup_pct": 30,
    "buy_discount_pct": 0,
    "max_leave_chance": 100,   # force the attempt regardless of risk
    "min_success_chance": 0,
    "action_delay": 0.6,
}

clients_log = []
bargain_log = []


def install_probes():
    """Wrap agent_loop internals to record clients and bargain outcomes."""
    orig_serve = al.serve_client
    def serve_probe(cfg):
        try:
            c = al.get("/api/client")
            if c.get("present"):
                clients_log.append({
                    "name": c.get("name"), "id": c.get("id"),
                    "faction": c.get("faction"), "intent": c.get("intent"),
                })
        except Exception:
            pass
        return orig_serve(cfg)
    al.serve_client = serve_probe

    orig_act = al.act
    def act_probe(action, **kw):
        res = orig_act(action, **kw)
        if action == "bargain":
            entry = {"type": kw.get("type"), "percent": kw.get("percent"),
                     "ok": "error" not in res}
            time.sleep(1.2)
            try:
                entry["clientLeft"] = not al.get("/api/client").get("present")
            except Exception:
                entry["clientLeft"] = None
            bargain_log.append(entry)
        return res
    al.act = act_probe


def ensure_menu():
    st = al.get("/api/state")
    if st.get("hasRun"):
        al.act("to_menu")
        for _ in range(30):
            time.sleep(1.0)
            if not al.get("/api/state").get("hasRun"):
                return True
        return False
    return True


def restore_and_continue(snapshot, slot):
    if slot is None:
        best, best_m = None, -1
        for f in os.listdir(SAVE_DIR):
            if f.startswith("save_") and f.endswith(".es3") and "_day" not in f:
                m = os.path.getmtime(os.path.join(SAVE_DIR, f))
                if m > best_m:
                    best, best_m = f, m
        slot = int(best[5:-4])
        print("auto slot = %d" % slot, flush=True)
    dst = os.path.join(SAVE_DIR, "save_%d.es3" % slot)
    src = os.path.join(SAVE_DIR, snapshot)
    shutil.copyfile(src, dst)
    r = al.act("continue_run")
    if "error" in r:
        print("!! continue_run failed: %s" % r["error"])
        return False
    for _ in range(40):
        time.sleep(1.0)
        if al.get("/api/state").get("hasRun"):
            return True
    return False


def run_group(name, cfg_over, days):
    global clients_log, bargain_log
    clients_log = []
    bargain_log = []
    cfg = dict(al.DEFAULT_CONFIG)
    cfg.update(cfg_over)
    al.DEFAULT_CONFIG.update(cfg)
    days_out = []
    day_client_start = 0
    day_bargain_start = 0
    for day in range(1, days + 1):
        rep_before = (al.get("/api/state") or {}).get("reputation")
        ok = al.run_day(cfg, day)
        rep_after = (al.get("/api/state") or {}).get("reputation")
        day_clients = clients_log[day_client_start:]
        day_bargains = bargain_log[day_bargain_start:]
        day_client_start = len(clients_log)
        day_bargain_start = len(bargain_log)
        rec = {
            "group": name, "day": day,
            "repBefore": rep_before, "repAfter": rep_after,
            "clients": day_clients,
            "clientCount": len(day_clients),
            "factions": {},
            "bargainAttempts": len(day_bargains),
            "bargainLeaves": sum(1 for b in day_bargains if b.get("clientLeft")),
        }
        for c in day_clients:
            f = c.get("faction") or "?"
            rec["factions"][f] = rec["factions"].get(f, 0) + 1
        days_out.append(rec)
        print("EXPERIMENT_RECORD " + json.dumps(rec, ensure_ascii=False), flush=True)
        if not ok:
            break
    return days_out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--snapshot", default="snap_abtest.es3")
    ap.add_argument("--slot", type=int, default=None)
    ap.add_argument("--days", type=int, default=3)
    ap.add_argument("--timescale", type=float, default=1.0)
    args = ap.parse_args()

    install_probes()
    results = {}
    for name, cfg_over in (("A_control", CONTROL), ("B_markup30", TREATMENT)):
        print("########## group %s ##########" % name, flush=True)
        if not ensure_menu():
            print("!! cannot reach main menu, abort")
            sys.exit(1)
        time.sleep(3)
        if not restore_and_continue(args.snapshot, args.slot):
            sys.exit(1)
        time.sleep(2)
        if args.timescale != 1.0:
            al.act("dev_timescale", scale=args.timescale)
        results[name] = run_group(name, cfg_over, args.days)
    al.act("dev_timescale", scale=1.0)

    summary = {"snapshot": args.snapshot, "slot": args.slot, "days": args.days}
    for name, recs in results.items():
        summary[name] = {
            "totalClients": sum(r["clientCount"] for r in recs),
            "factions": {},
            "bargainAttempts": sum(r["bargainAttempts"] for r in recs),
            "bargainLeaves": sum(r["bargainLeaves"] for r in recs),
            "repTrajectory": [r["repAfter"] for r in recs],
        }
        for r in recs:
            for f, n in r["factions"].items():
                summary[name]["factions"][f] = summary[name]["factions"].get(f, 0) + n
    print("EXPERIMENT_SUMMARY " + json.dumps(summary, ensure_ascii=False), flush=True)
    with open("experiment_rep_traffic_last.json", "w", encoding="utf-8") as f:
        json.dump({"summary": summary, "results": results}, f, ensure_ascii=False, indent=1)


if __name__ == "__main__":
    main()
