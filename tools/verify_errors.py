#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""M5 safe regression for AIBridge HTTP error semantics (no successful actions)."""

import json
from pathlib import Path
import time
import urllib.error
import urllib.request

BASE = "http://127.0.0.1:39777"
REPORT = Path(__file__).with_name("error_regression_last.json")


def request(method, path, raw=None):
    req = urllib.request.Request(
        BASE + path,
        data=None if raw is None else raw.encode("utf-8"),
        headers={"Content-Type": "application/json"}, method=method)
    try:
        with urllib.request.urlopen(req, timeout=15) as response:
            return response.status, json.load(response)
    except urllib.error.HTTPError as exc:
        try:
            body = json.load(exc)
        except Exception:
            body = {"error": str(exc)}
        return exc.code, body


def action(raw):
    return request("POST", "/api/action", raw)


def ensure_safe_state():
    status, state = request("GET", "/api/state")
    if status != 200:
        raise RuntimeError("state endpoint failed: %s %s" % (status, state))
    if not state.get("hasRun"):
        status, body = action(json.dumps({
            "action": "new_game", "difficulty": "normal",
            "traits": ["saving", "bad_lease"], "skipIntro": True, "endless": False,
        }))
        if status != 200:
            raise RuntimeError("new_game failed: %s %s" % (status, body))
        for _ in range(40):
            time.sleep(1)
            _, state = request("GET", "/api/state")
            if state.get("hasRun"):
                break
        else:
            raise RuntimeError("new game did not load")
    _, client = request("GET", "/api/client")
    if state.get("storeState") != "MORNING" or client.get("present"):
        raise RuntimeError("safe regression requires MORNING with no client; restart the game first")
    return state


def main():
    state = ensure_safe_state()
    cases = [
        ("malformed JSON", "{", 400),
        ("unknown action", '{"action":"not_real"}', 400),
        ("select missing id", '{"action":"select_item"}', 400),
        ("select object id", '{"action":"select_item","id":{}}', 400),
        ("select negative index", '{"action":"select_item","index":-1}', 400),
        ("choice missing index", '{"action":"dialogue_choice"}', 400),
        ("choice negative index", '{"action":"dialogue_choice","index":-1}', 400),
        ("unknown bargain type", '{"action":"bargain","type":"not_real","percent":10}', 400),
        ("invalid bargain percent", '{"action":"bargain","type":"markup","percent":0}', 400),
        ("place sell missing uid", '{"action":"place_sell"}', 400),
        ("place buy negative uid", '{"action":"place_buy","uid":-1}', 400),
        ("dismiss without client", '{"action":"dismiss_client"}', 409),
        ("select without client", '{"action":"select_item","id":"galaxy_blend"}', 409),
        ("unselect without client", '{"action":"unselect_item"}', 409),
        ("buy without offer", '{"action":"buy_from_table"}', 409),
        ("buy all without offer", '{"action":"buy_all_from_table"}', 409),
        ("sell without offer", '{"action":"sell_from_table"}', 409),
        ("sell all without offer", '{"action":"sell_all_from_table"}', 409),
        ("barter without client", '{"action":"accept_barter"}', 409),
        ("advance without dialogue", '{"action":"dialogue_advance"}', 409),
        ("choice without dialogue", '{"action":"dialogue_choice","index":0}', 409),
        ("end day in morning", '{"action":"end_day"}', 409),
        ("sleep in morning", '{"action":"sleep"}', 409),
        ("sleep confirm in morning", '{"action":"sleep_confirm"}', 409),
    ]
    results = []
    failures = []
    for name, raw, expected in cases:
        status, body = action(raw)
        message = body.get("error") if isinstance(body, dict) else None
        ok = status == expected and bool(message)
        result = {"name": name, "expected": expected, "actual": status, "error": message, "ok": ok}
        results.append(result)
        print("%s %-28s expected=%d actual=%d error=%s" % ("PASS" if ok else "FAIL", name, expected, status, message), flush=True)
        if not ok:
            failures.append(result)
    status, body = request("GET", "/api/not_real")
    unknown_ok = status == 404 and bool(body.get("error"))
    results.append({"name": "unknown endpoint", "expected": 404, "actual": status, "error": body.get("error"), "ok": unknown_ok})
    if not unknown_ok:
        failures.append(results[-1])
    report = {
        "ok": not failures,
        "caseCount": len(results),
        "failures": failures,
        "internal500Audit": "BridgeServer.Respond catches unhandled exceptions and returns HTTP 500 with escaped exception details in error.",
        "observedBeforeFix": "select_item with an object id produced HTTP 500 with an InvalidCastException message; after the fix it is covered as HTTP 400.",
        "results": results,
    }
    REPORT.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print("ERROR_REGRESSION " + json.dumps({"ok": not failures, "cases": len(results), "failures": len(failures)}, ensure_ascii=False), flush=True)
    if failures:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
