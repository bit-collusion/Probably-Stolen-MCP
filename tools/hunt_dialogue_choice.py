# -*- coding: utf-8 -*-
"""G4 acceptance: find a real dialogue with choices>=1 and complete a
dialogue_choice through the API. Continues the given snapshot and plays day
by day; every dialogue is inspected via /api/dialogue and the first choice
scene is recorded and answered.

Usage: python tools/hunt_dialogue_choice.py --snapshot snap_abtest.es3 --slot 33 --days 6
"""
import argparse
import json
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import agent_loop as al
from experiment_rep_traffic import ensure_menu, restore_and_continue

CHOICE_SCENES = []
SEEN_DIALOGUES = set()


def handle_dialogue_probe():
    """Like agent_loop.handle_dialogue but records choice scenes."""
    handled = False
    for _ in range(40):
        d = al.get("/api/dialogue")
        # choice BEFORE isEnd: pending choices report isEnd=true
        if d.get("isChoice") and d.get("choices"):
            handled = True
            choices = d.get("choices") or []
            if not any(s.get("_answered") for s in CHOICE_SCENES):
                scene = {
                    "title": d.get("title"), "text": d.get("text"),
                    "choices": choices,
                }
                pick = next((c["index"] for c in choices if c.get("enabled")), 0)
                r = al.act("dialogue_choice", index=pick)
                scene["picked"] = pick
                scene["choiceResult"] = r.get("result") or r.get("error")
                scene["_answered"] = "error" not in r
                CHOICE_SCENES.append(scene)
                print("CHOICE_SCENE " + json.dumps(scene, ensure_ascii=False), flush=True)
            else:
                pick = next((c["index"] for c in choices if c.get("enabled")), 0)
                al.act("dialogue_choice", index=pick)
            al.wait(0.9)
            continue
        if d.get("isEnd") or (not d.get("active") and not d.get("text")):
            return handled
        handled = True
        t = d.get("text")
        if t:
            key = (d.get("title") or "?")
            if key not in SEEN_DIALOGUES:
                SEEN_DIALOGUES.add(key)
                print("DIALOGUE_SEEN %s: %s" % (key, t[:60]), flush=True)
        al.act("dialogue_advance")
        al.wait(0.9)
    return handled


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--snapshot", default="snap_abtest.es3")
    ap.add_argument("--slot", type=int, default=33)
    ap.add_argument("--days", type=int, default=6)
    args = ap.parse_args()

    al.handle_dialogue = handle_dialogue_probe
    cfg = dict(al.DEFAULT_CONFIG)
    cfg["sell_markup_pct"] = 0
    cfg["buy_discount_pct"] = 0
    cfg["action_delay"] = 0.6
    al.DEFAULT_CONFIG.update(cfg)

    if not ensure_menu():
        sys.exit("cannot reach main menu")
    time.sleep(3)
    if not restore_and_continue(args.snapshot, args.slot):
        sys.exit("continue_run failed")
    time.sleep(2)

    for day in range(1, args.days + 1):
        if CHOICE_SCENES:
            break
        al.run_day(cfg, day)

    if CHOICE_SCENES:
        print("CHOICE_TEST_PASS " + json.dumps(CHOICE_SCENES[0], ensure_ascii=False), flush=True)
    else:
        print("CHOICE_TEST_NONE days=%d" % args.days, flush=True)


if __name__ == "__main__":
    main()
