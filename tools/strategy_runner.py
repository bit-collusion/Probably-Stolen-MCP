# -*- coding: utf-8 -*-
"""Strategy-group runner (G3).

Runs one strategy profile (JSON) over a live run or continued save and
records comparable metrics per day. Profiles are self-contained: traits,
decision parameters and declared success metrics.

Profiles may enable the `event_driven` module: every morning the runner reads
/api/events + /api/calendar and adjusts per-itemType buy ratios:
  - active SURPLUS (negative priceEffect): stockpile, buy ratio x1.3
  - forecast SHORTAGE (future event, positive priceEffect): pre-buy x1.2
  - active SHORTAGE: stop buying that type (ratio x0.5), hold for resale

Usage:
  python tools/strategy_runner.py --profile strategies/conservative_retail.json --days 3
  python tools/strategy_runner.py --profile strategies/intel_speculator.json --days 5 --snapshot snap_abtest.es3 --slot 33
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

METRICS = {"buys": 0, "sells": 0, "bargainAttempts": 0, "bargainLeaves": 0}
TYPE_RATIOS = {}   # itemType -> buy ratio multiplier (event-driven module)
EVENT_NOTES = []   # human-readable morning intel summary


# ---------------------------------------------------------------- event intel

def morning_intel():
    """Build TYPE_RATIOS from active + forecast market events."""
    TYPE_RATIOS.clear()
    EVENT_NOTES.clear()
    try:
        ev = al.get("/api/events")
        for e in ev.get("active") or []:
            for fx in e.get("priceEffects") or []:
                t = fx.get("itemType")
                v = fx.get("value")
                if not t or v is None:
                    continue
                if v < 0:
                    TYPE_RATIOS[t] = max(TYPE_RATIOS.get(t, 1.0), 1.3)
                    EVENT_NOTES.append("滞销囤货: %s (%s%%)" % (t, v))
                elif v > 0:
                    TYPE_RATIOS[t] = 0.5
                    EVENT_NOTES.append("短缺停购待涨: %s (+%s%%)" % (t, v))
    except Exception as e:
        al.log("  ! 读取市场行情失败: %s" % e)
    try:
        cal = al.get("/api/calendar")
        for e in cal.get("forecast") or []:
            for fx in e.get("priceEffects") or []:
                t = fx.get("itemType")
                v = fx.get("value")
                if t and v and v > 0 and t not in TYPE_RATIOS:
                    TYPE_RATIOS[t] = 1.2
                    EVENT_NOTES.append("预报短缺预购: %s (+%s%%, %s天后)" % (t, v, e.get("startsInDays")))
    except Exception as e:
        al.log("  ! 读取事件日历失败: %s" % e)
    for n in EVENT_NOTES:
        al.log("  情报: " + n)


# ---------------------------------------------------------------- patched seller

def serve_seller_event_driven(client, cfg, cash):
    """agent_loop.serve_seller with per-itemType buy ratio overrides."""
    al.act("clear_counter")
    al.wait(0.5)
    items = client.get("items") or []
    for _ in range(8):
        if items:
            break
        al.wait(1.0)
        items = (al.get("/api/client") or {}).get("items") or []
    al.log("  顾客出售 %d 件物品" % len(items))
    bought = 0
    for it in list(items):
        iid = it.get("id")
        base = it.get("baseValue") or 0
        if not iid or base <= 0:
            continue
        r = al.act("select_item", id=iid)
        if "error" in r:
            continue
        al.wait()
        c2 = al.get("/api/client")
        neg = c2.get("negotiatedItem") or {}
        price = al.item_price(neg) or base
        # per-type ratio from the morning intel, fallback to the profile ratio
        ratio = cfg["buy_max_ratio"]
        for t in (it.get("itemTypes") or []):
            if t in TYPE_RATIOS:
                ratio = cfg["buy_max_ratio"] * TYPE_RATIOS[t]
                break
        al.log("  议价 %s (%s): 要价 %s / 估值 %s / 上限比 %.2f" % (iid, it.get("name"), price, base, ratio))
        if cfg["buy_discount_pct"] and price > base * ratio:
            ok, sc, lc = al.worth_bargain("buying_discount", cfg["buy_discount_pct"], cfg)
            if ok:
                al.act("bargain", type="buying_discount", percent=cfg["buy_discount_pct"])
                al.wait()
                c2 = al.get("/api/client")
                if not c2.get("present"):
                    al.log("  顾客离场")
                    return bought
                neg = c2.get("negotiatedItem") or {}
                price = al.item_price(neg) or price
        if price > base * ratio:
            al.act("unselect_item")
            al.wait(0.5)
            continue
        if price > cash - cfg["budget_reserve"]:
            al.act("unselect_item")
            al.wait(0.5)
            continue
        r = al.act("buy_from_table")
        if "error" not in r:
            bought += 1
            cash -= price
            al.log("  买入 %s 花费 %s" % (iid, price))
        al.wait()
    return bought


# ---------------------------------------------------------------- probes

def install_probes(event_driven):
    if event_driven:
        al.serve_seller = serve_seller_event_driven

    orig_buy = al.act
    def act_probe(action, **kw):
        res = orig_buy(action, **kw)
        if action == "buy_from_table" and "error" not in res:
            METRICS["buys"] += 1
        elif action in ("sell_from_table", "sell_all_from_table") and "error" not in res:
            METRICS["sells"] += 1
        elif action == "bargain" and "error" not in res:
            METRICS["bargainAttempts"] += 1
            time.sleep(1.0)
            try:
                if not al.get("/api/client").get("present"):
                    METRICS["bargainLeaves"] += 1
            except Exception:
                pass
        return res
    al.act = act_probe


# ---------------------------------------------------------------- snapshots

def ensure_menu():
    if (al.get("/api/state") or {}).get("hasRun"):
        al.act("to_menu")
        for _ in range(30):
            time.sleep(1.0)
            if not (al.get("/api/state") or {}).get("hasRun"):
                return True
        return False
    return True


def latest_slot():
    """continue_run loads the NEWEST save; restoring over any other slot
    silently does nothing (found the hard way after a stray new_game)."""
    best, best_m = None, -1
    for f in os.listdir(SAVE_DIR):
        if f.startswith("save_") and f.endswith(".es3") and "_day" not in f:
            m = os.path.getmtime(os.path.join(SAVE_DIR, f))
            if m > best_m:
                best, best_m = f, m
    if not best:
        raise RuntimeError("no save slot found")
    return int(best[5:-4])


def restore_and_continue(snapshot, slot):
    if slot is None:
        slot = latest_slot()
    print("restoring %s over slot %d" % (snapshot, slot), flush=True)
    shutil.copyfile(os.path.join(SAVE_DIR, snapshot),
                    os.path.join(SAVE_DIR, "save_%d.es3" % slot))
    r = al.act("continue_run")
    if "error" in r:
        return False
    for _ in range(40):
        time.sleep(1.0)
        if (al.get("/api/state") or {}).get("hasRun"):
            return True
    return False


# ---------------------------------------------------------------- main

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--profile", required=True)
    ap.add_argument("--days", type=int, default=3)
    ap.add_argument("--snapshot")
    ap.add_argument("--slot", type=int, default=None, help="default: auto-detect newest slot")
    ap.add_argument("--timescale", type=float, default=1.0)
    ap.add_argument("--report", default=None, help="write metrics JSON here")
    args = ap.parse_args()

    with open(args.profile, encoding="utf-8") as f:
        profile = json.load(f)
    params = profile.get("params") or {}
    event_driven = bool((profile.get("modules") or {}).get("event_driven"))

    cfg = dict(al.DEFAULT_CONFIG)
    cfg.update(params)
    al.DEFAULT_CONFIG.update(cfg)
    install_probes(event_driven)

    if args.snapshot:
        if not ensure_menu():
            sys.exit("cannot reach main menu")
        time.sleep(3)
        if not restore_and_continue(args.snapshot, args.slot):
            sys.exit("continue_run failed")
        time.sleep(2)
    if args.timescale != 1.0:
        al.act("dev_timescale", scale=args.timescale)

    days_out = []
    for day in range(1, args.days + 1):
        st0 = al.get("/api/state") or {}
        m0 = dict(METRICS)
        if event_driven:
            morning_intel()
        ok = al.run_day(cfg, day)
        st1 = al.get("/api/state") or {}
        rec = {
            "day": day,
            "cashStart": st0.get("cash"), "cashEnd": st1.get("cash"),
            "repStart": st0.get("reputation"), "repEnd": st1.get("reputation"),
            "buys": METRICS["buys"] - m0["buys"],
            "sells": METRICS["sells"] - m0["sells"],
            "bargainAttempts": METRICS["bargainAttempts"] - m0["bargainAttempts"],
            "bargainLeaves": METRICS["bargainLeaves"] - m0["bargainLeaves"],
            "intel": list(EVENT_NOTES),
        }
        days_out.append(rec)
        print("STRATEGY_DAY " + json.dumps(rec, ensure_ascii=False), flush=True)
        if not ok:
            break
    al.act("dev_timescale", scale=1.0)

    out = {"profile": profile.get("name"), "days": days_out,
           "successMetrics": profile.get("success_metrics")}
    path = args.report or ("strategy_%s_last.json" % (profile.get("name") or "run"))
    if not os.path.isabs(path):
        path = os.path.join(os.path.dirname(os.path.abspath(__file__)), path)
    parent = os.path.dirname(path)
    if parent:
        os.makedirs(parent, exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=1)
    print("STRATEGY_RUN_DONE " + json.dumps({"profile": profile.get("name"), "days": len(days_out)}, ensure_ascii=False), flush=True)


if __name__ == "__main__":
    main()
