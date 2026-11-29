# -*- coding: utf-8 -*-
"""A/B comparison report for strategy runs (G3).

Reads strategy_*.json outputs produced by strategy_runner.py and prints a
Markdown comparison table: avg daily cash delta, reputation trajectory,
trade counts, bargain attempts/leaves.

Usage: python tools/ab_compare.py strategy_conservative_retail_last.json strategy_intel_speculator_last.json [...]
"""
import json
import sys


def summarize(path):
    with open(path, encoding="utf-8") as f:
        d = json.load(f)
    days = d.get("days") or []
    n = len(days) or 1
    cash_deltas = [(r.get("cashEnd") or 0) - (r.get("cashStart") or 0) for r in days]
    rep_traj = []
    for r in days:
        rep = r.get("repEnd") or {}
        rep_traj.append({k: v for k, v in rep.items() if v})
    attempts = sum(r.get("bargainAttempts") or 0 for r in days)
    leaves = sum(r.get("bargainLeaves") or 0 for r in days)
    return {
        "profile": d.get("profile"),
        "days": len(days),
        "cashStart": (days[0].get("cashStart") if days else None),
        "cashEnd": (days[-1].get("cashEnd") if days else None),
        "avgDailyCashDelta": round(sum(cash_deltas) / n, 1),
        "buys": sum(r.get("buys") or 0 for r in days),
        "sells": sum(r.get("sells") or 0 for r in days),
        "bargainAttempts": attempts,
        "bargainLeaves": leaves,
        "bargainLeaveRate": ("%d%%" % round(100.0 * leaves / attempts)) if attempts else "n/a",
        "repTrajectory": rep_traj,
        "intelDays": sum(1 for r in days if r.get("intel")),
    }


def main():
    if len(sys.argv) < 2:
        sys.exit("usage: ab_compare.py strategy_*.json [...]")
    rows = [summarize(p) for p in sys.argv[1:]]
    print("| 策略组 | 天数 | 现金起 | 现金止 | 日均现金增减 | 买入 | 卖出 | 议价尝试 | 议价离场率 | 情报利用天数 |")
    print("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |")
    for r in rows:
        print("| %s | %d | %s | %s | %s | %d | %d | %d | %s | %d |" % (
            r["profile"], r["days"], r["cashStart"], r["cashEnd"],
            r["avgDailyCashDelta"], r["buys"], r["sells"],
            r["bargainAttempts"], r["bargainLeaveRate"], r["intelDays"]))
    print("\n声望轨迹（非零项）：")
    for r in rows:
        print("- %s: %s" % (r["profile"], json.dumps(r["repTrajectory"], ensure_ascii=False)))


if __name__ == "__main__":
    main()
