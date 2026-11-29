# -*- coding: utf-8 -*-
"""Probably Stolen strategy agent loop (M3).

Drives a full run through the AIBridge HTTP API with a configurable
strategy: open shop, serve every client (buy/sell/bargain/dialogue),
end day, print a P&L report + strategy notes, sleep, repeat.

Usage:
  python agent_loop.py                 # run with default strategy
  python agent_loop.py --days 2        # stop after N days
  python agent_loop.py --config s.json # strategy from JSON file
  python agent_loop.py --no-new-game   # continue the current run
"""
import json
import sys
import time
import urllib.request
import urllib.error

BASE = "http://127.0.0.1:39777"

DEFAULT_CONFIG = {
    "difficulty": "normal",
    "traits": ["saving", "bad_lease"],
    "skipIntro": False,
    "endless": False,
    "days": 2,
    # --- strategy knobs ---
    # buy from customers only when price <= this * baseValue.
    # normal difficulty grants +15% retail markup on resale, so 1.0 still
    # leaves margin; <1.0 is a stricter flip strategy.
    "buy_max_ratio": 1.0,
    # never drop below this much cash (rent/loan safety)
    "budget_reserve": 300,
    # when selling, try one markup bargain at this percent (0 = never)
    "sell_markup_pct": 10,
    # when buying, try one buying_discount at this percent (0 = never)
    "buy_discount_pct": 10,
    # skip a bargain if the client's leave chance exceeds this
    "max_leave_chance": 20,
    # ... or the success chance is below this
    "min_success_chance": 45,
    # items never sold (quest/tutorial)
    "never_sell_ids": ["mentor_contract", "tutorial_book", "tutorial_page",
                       "dossier", "trashcan"],
    "action_delay": 1.2,
}

LOG = []


def log(msg):
    line = "[%s] %s" % (time.strftime("%H:%M:%S"), msg)
    print(line, flush=True)
    LOG.append(line)


def get(path):
    with urllib.request.urlopen(BASE + path, timeout=15) as r:
        return json.load(r)


def post(path, payload):
    req = urllib.request.Request(
        BASE + path, data=json.dumps(payload).encode(),
        headers={"Content-Type": "application/json"}, method="POST")
    try:
        with urllib.request.urlopen(req, timeout=20) as r:
            return json.load(r)
    except urllib.error.HTTPError as e:
        try:
            body = json.load(e)
        except Exception:
            body = {"error": str(e)}
        return body


def act(action, **kw):
    kw["action"] = action
    res = post("/api/action", kw)
    if "error" in res:
        log("  ! %s -> %s" % (action, res["error"][:120]))
    return res


def wait(seconds=None):
    time.sleep(DEFAULT_CONFIG["action_delay"] if seconds is None else seconds)


# ---------------------------------------------------------------- dialogue

def handle_dialogue():
    """Advance any active conversation; returns True if one was handled."""
    handled = False
    for _ in range(40):
        d = get("/api/dialogue")
        # choice BEFORE isEnd: a dialog waiting for a choice reports isEnd=true
        # (observed at the landlord's rent collection), exiting here would
        # strand the game on the choice screen.
        if d.get("isChoice") and d.get("choices"):
            choices = d.get("choices") or []
            for c in choices:
                log("  对话选项 [%s]%s%s" % (c.get("index"), c.get("text"),
                    "" if c.get("enabled") else " (disabled)"))
            pick = next((c["index"] for c in choices if c.get("enabled")), 0)
            log("  对话选择 -> %s" % pick)
            act("dialogue_choice", index=pick)
            wait(0.9)
            handled = True
            continue
        if d.get("isEnd") or (not d.get("active") and not d.get("text")):
            return handled
        handled = True
        txt = d.get("text")
        if txt:
            log("  对话 %s: %s" % (d.get("title") or "?", txt))
        act("dialogue_advance")
        wait(0.9)
    return handled


def bargain_offer(btype, pct):
    """Read /api/bargain: returns (can, successChance, leaveChance)."""
    br = get("/api/bargain")
    info = br.get(btype) or {}
    can = bool(info.get("can"))
    sc = (info.get("successChance") or {}).get(str(pct))
    lc = (info.get("leaveChance") or {}).get(str(pct))
    return can, sc, lc


def worth_bargain(btype, pct, cfg):
    can, sc, lc = bargain_offer(btype, pct)
    if not can or sc is None:
        return False, sc, lc
    ok = (lc is None or lc <= cfg["max_leave_chance"]) and sc >= cfg["min_success_chance"]
    return ok, sc, lc


# ---------------------------------------------------------------- clients

def item_price(it):
    for k in ("negotiatedValue", "refreshedValue", "baseValue"):
        v = it.get(k)
        if v:
            return v
    return 0


def serve_seller(client, cfg, cash):
    """Customer wants to SELL us their items (we buy)."""
    # a cluttered counter blocks clients from placing their goods
    act("clear_counter")
    wait(0.5)
    items = client.get("items") or []
    # customers place their goods after the arrival animation / greeting
    for _ in range(8):
        if items:
            break
        wait(1.0)
        items = (get("/api/client") or {}).get("items") or []
    log("  顾客出售 %d 件物品" % len(items))
    bought = 0
    for it in list(items):
        iid = it.get("id")
        base = it.get("baseValue") or 0
        if not iid or base <= 0:
            log("  跳过无价值物品 %s" % it.get("name"))
            continue
        # select into negotiation zone to get the live price
        r = act("select_item", id=iid)
        if "error" in r:
            continue
        wait()
        c2 = get("/api/client")
        neg = c2.get("negotiatedItem") or {}
        price = item_price(neg) or base
        log("  议价 %s (%s): 要价 %s / 估值 %s" % (iid, it.get("name"), price, base))
        # try to haggle the ask down once
        if cfg["buy_discount_pct"] and price > base * cfg["buy_max_ratio"]:
            ok, sc, lc = worth_bargain("buying_discount", cfg["buy_discount_pct"], cfg)
            if ok:
                log("  尝试压价 %d%% (成功 %s%% 离场 %s%%)" % (cfg["buy_discount_pct"], sc, lc))
                act("bargain", type="buying_discount", percent=cfg["buy_discount_pct"])
                wait()
                c2 = get("/api/client")
                if not c2.get("present"):
                    log("  顾客离场")
                    return bought
                neg = c2.get("negotiatedItem") or {}
                price = item_price(neg) or price
                log("  压价后要价 %s" % price)
        if price > base * cfg["buy_max_ratio"]:
            log("  价格超过收购上限 (%s > %s%% x %s)，放弃" % (
                price, int(cfg["buy_max_ratio"] * 100), base))
            act("unselect_item")
            wait(0.5)
            continue
        if price > cash - cfg["budget_reserve"]:
            log("  现金保护，放弃 (%s > %s)" % (price, cash - cfg["budget_reserve"]))
            act("unselect_item")
            wait(0.5)
            continue
        r = act("buy_from_table")
        if "error" not in r:
            bought += 1
            cash -= price
            log("  买入 %s 花费 %s" % (iid, price))
        wait()
    return bought


def serve_buyer(client, cfg):
    """Customer wants to BUY from us (we sell)."""
    act("clear_counter")
    wait(0.5)
    want_ids = set(client.get("buyingIdList") or [])
    want_tags = set(client.get("buyingTagList") or [])
    inv = (get("/api/inventory") or {}).get("items") or []
    cand = []
    for it in inv:
        if not it.get("owned"):
            continue
        iid = it.get("id")
        if iid in cfg["never_sell_ids"] or (it.get("baseValue") or 0) <= 0:
            continue
        tags = set(it.get("tags") or [])
        if (want_ids and iid in want_ids) or (want_tags and tags & want_tags):
            # story buyers want variety: one unit per item id
            if any(c["id"] == iid for c in cand):
                continue
            cand.append(it)
    log("  顾客收购 ids=%s tags=%s，我方可供 %d 件" % (
        sorted(want_ids), sorted(want_tags), len(cand)))
    sold = 0
    for it in cand:
        iid = it["id"]
        r = act("select_item", id=iid)
        if "error" in r:
            continue
        wait()
        c2 = get("/api/client")
        if not c2.get("present"):
            log("  顾客离场")
            return sold
        neg = c2.get("negotiatedItem") or {}
        price = item_price(neg) or item_price(it)
        if cfg["sell_markup_pct"]:
            ok, sc, lc = worth_bargain("markup", cfg["sell_markup_pct"], cfg)
            if ok:
                log("  尝试加价 %d%% (成功 %s%% 离场 %s%%)" % (cfg["sell_markup_pct"], sc, lc))
                act("bargain", type="markup", percent=cfg["sell_markup_pct"])
                wait()
                c2 = get("/api/client")
                if not c2.get("present"):
                    log("  顾客离场")
                    return sold
        r = act("sell_from_table")
        if "error" not in r:
            sold += 1
            log("  卖出 %s (%s)" % (iid, it.get("name")))
        wait()
    return sold


def serve_client(cfg):
    """Serve the currently present client. Returns when they leave."""
    for _ in range(30):
        if handle_dialogue():
            wait()
        c = get("/api/client")
        cc = c
        if not cc.get("present"):
            return
        intent = cc.get("intent")
        log("顾客 %s(%s) intent=%s" % (cc.get("name"), cc.get("id"), intent))
        if intent == "DIALOGUE":
            handle_dialogue()
        else:
            # SELLNBUY clients do both; run each side when flagged
            if cc.get("isSelling") or intent == "SELL":
                cash = (get("/api/state") or {}).get("cash") or 0
                serve_seller(cc, cfg, cash)
            if cc.get("isBuying") or intent == "BUY":
                serve_buyer(cc, cfg)
            if not (cc.get("isSelling") or cc.get("isBuying")
                    or intent in ("SELL", "BUY", "SELLNBUY")):
                log("  未知意图，直接送客")
        # try to dismiss; if the game says not dismissable yet, loop again
        for _ in range(5):
            handle_dialogue()
            st = get("/api/state")
            if st.get("canDismissClient"):
                act("dismiss_client")
                wait()
                return
            if not get("/api/client").get("present"):
                return
            wait(1.0)
        log("  无法送客，重试服务流程")
    log("  !! serve_client 超过循环上限")


# ---------------------------------------------------------------- day loop

def run_day(cfg, day_no):
    log("========== 第 %s 天 ==========" % day_no)
    st = get("/api/state")
    if st.get("storeState") == "MORNING":
        act("clear_counter")
        wait(0.5)
        act("open_shutter")
        wait(2.5)
    idle = 0
    for _ in range(400):
        st = get("/api/state")
        if not st.get("hasRun"):
            log("对局丢失，中止")
            return False
        if handle_dialogue():
            wait()
            continue
        cc = get("/api/client")
        if cc.get("present"):
            idle = 0
            serve_client(cfg)
            continue
        if st.get("canNextClient"):
            idle = 0
            act("call_next")
            wait(2.5)
            continue
        if st.get("canEndDay") and st.get("storeState") == "OPEN":
            # queue empty, nobody present -> close up
            break
        idle += 1
        if idle > 30:
            log("!! 日循环空闲超时, state=%s" % json.dumps({
                k: st.get(k) for k in ("storeState", "canNextClient",
                                       "canEndDay", "clientQueueCount")}, ensure_ascii=False))
            break
        wait(1.0)
    # ---- end of day ----
    log("日结中…")
    act("end_day")
    wait(1.5)
    summary = get("/api/day_summary")
    stats = summary.get("stats") or {}
    report = {
        "day": day_no,
        "cash": summary.get("cash"),
        "salesToday": stats.get("salesToday"),
        "totalSales": stats.get("totalSales"),
        "stockSpent": stats.get("stockSpent"),
        "customersServed": stats.get("customersServed"),
        "nightlyServiceCost": summary.get("nightlyServiceCost"),
        "rentDueInDays": summary.get("rentDueInDays"),
        "rentValue": summary.get("rentValue"),
        "loanDueInDays": summary.get("loanDueInDays"),
        "loanValue": summary.get("loanValue"),
    }
    log("日结报告: %s" % json.dumps(report, ensure_ascii=False))
    print("DAY_REPORT " + json.dumps(report, ensure_ascii=False), flush=True)
    notes = []
    sales = report.get("salesToday") or 0
    spent = report.get("stockSpent") or 0
    cash = report.get("cash") or 0
    if sales <= 0:
        notes.append("今日无销售；下一日优先补充匹配顾客需求的品类，避免继续积压现金在库存中。")
    elif spent > sales:
        notes.append("进货支出高于当日销售额；下一日应优先去库存，再扩大采购。")
    else:
        notes.append("当日销售覆盖进货支出；可维持当前收购上限与议价激进度。")
    if cash < cfg["budget_reserve"] + (report.get("rentValue") or 0):
        notes.append("现金不足以同时覆盖安全储备和下期租金；下一日降低采购预算并优先回款。")
    if (report.get("rentDueInDays") or 99) <= 2:
        notes.append("租金临近；保留至少 %s 现金，避免激进议价导致顾客离场。" % report.get("rentValue"))
    print("STRATEGY_NOTES " + json.dumps({"day": day_no, "notes": notes}, ensure_ascii=False), flush=True)
    for note in notes:
        log("策略讨论: " + note)
    act("sleep")
    wait(1.0)
    act("sleep_confirm")
    wait(2.5)
    for _ in range(20):
        st = get("/api/state")
        if st.get("storeState") == "MORNING":
            break
        wait(1.0)
    return True


def main():
    global DEFAULT_CONFIG
    args = sys.argv[1:]
    cfg = dict(DEFAULT_CONFIG)
    cfg_path = None
    new_game = True
    i = 0
    while i < len(args):
        if args[i] == "--config" and i + 1 < len(args):
            cfg_path = args[i + 1]; i += 2
        elif args[i] == "--days" and i + 1 < len(args):
            cfg["days"] = int(args[i + 1]); i += 2
        elif args[i] == "--no-new-game":
            new_game = False; i += 1
        else:
            i += 1
    if cfg_path:
        with open(cfg_path, encoding="utf-8") as f:
            cfg.update(json.load(f))
    DEFAULT_CONFIG.update(cfg)

    st = get("/api/state")
    if new_game:
        if st.get("hasRun"):
            log("已在局中，使用 --no-new-game 或先回主菜单")
            sys.exit(1)
        log("开局: difficulty=%s traits=%s" % (cfg["difficulty"], cfg["traits"]))
        r = act("new_game", difficulty=cfg["difficulty"], traits=cfg["traits"],
                skipIntro=cfg["skipIntro"], endless=cfg["endless"])
        if "error" in r:
            sys.exit(1)
        for _ in range(40):
            wait(1.0)
            if get("/api/state").get("hasRun"):
                break
    for day in range(1, cfg["days"] + 1):
        if not run_day(cfg, day):
            break
    with open("agent_loop_last.log", "w", encoding="utf-8") as f:
        f.write("\n".join(LOG))
    log("结束")


if __name__ == "__main__":
    main()
