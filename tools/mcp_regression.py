#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""M4 acceptance: drive one full game day through the official MCP SDK."""

import asyncio
import json
import os
from pathlib import Path
import sys
import time

from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client

ROOT = Path(__file__).resolve().parent
REPORT_PATH = ROOT / "mcp_regression_last.json"
LOG = []
COUNTERS = {"bought": 0, "sold": 0, "bargains": 0, "choices": 0}


def log(message):
    line = "[%s] %s" % (time.strftime("%H:%M:%S"), message)
    print(line, flush=True)
    LOG.append(line)


async def call(session, name, arguments=None, soft=False):
    result = await session.call_tool(name, arguments or {})
    data = getattr(result, "structuredContent", None)
    if data is None:
        texts = [getattr(part, "text", "") for part in result.content]
        data = json.loads("".join(texts))
    if getattr(result, "isError", False) or data.get("error"):
        message = "%s -> %s" % (name, data.get("error") or data)
        if soft:
            log("  ! " + message)
            return data
        raise RuntimeError(message)
    return data


def price(item):
    for key in ("negotiatedValue", "refreshedValue", "baseValue"):
        value = item.get(key)
        if value:
            return value
    return 0


async def handle_dialogue(session):
    handled = False
    for _ in range(40):
        dialogue = await call(session, "get_dialogue")
        # choice BEFORE isEnd: a dialog waiting for a choice reports isEnd=true
        if dialogue.get("isChoice") and dialogue.get("choices"):
            handled = True
            choices = dialogue.get("choices") or []
            for choice in choices:
                log("  对话选项 [%s]%s%s" % (choice.get("index"), choice.get("text"),
                    "" if choice.get("enabled") else " (disabled)"))
            selected = next((c["index"] for c in choices if c.get("enabled")), 0)
            result = await call(session, "choose_dialogue", {"index": selected}, soft=True)
            if not result.get("error"):
                COUNTERS["choices"] += 1
            await asyncio.sleep(0.8)
            continue
        if dialogue.get("isEnd") or (not dialogue.get("active") and not dialogue.get("text")):
            return handled
        handled = True
        if dialogue.get("text"):
            log("  对话 %s: %s" % (dialogue.get("title") or "?", dialogue["text"]))
        await call(session, "advance_dialogue")
        await asyncio.sleep(0.8)
    raise RuntimeError("dialogue did not finish within 40 steps")


async def serve_seller(session, client):
    await call(session, "clear_counter", soft=True)
    await asyncio.sleep(0.5)
    items = []
    for _ in range(10):
        items = (await call(session, "get_current_client")).get("items") or []
        # Tutorial notes can appear before the customer's actual goods.
        if any((item.get("baseValue") or 0) > 0 for item in items):
            break
        await asyncio.sleep(1)
    log("  顾客出售 %d 件物品" % len(items))
    for item in list(items):
        item_id = item.get("id")
        base = item.get("baseValue") or 0
        if not item_id or base <= 0:
            continue
        selected = await call(session, "select_item", {"id": item_id}, soft=True)
        if selected.get("error"):
            continue
        await asyncio.sleep(0.8)
        current = await call(session, "get_current_client")
        negotiated = current.get("negotiatedItem") or {}
        asking = price(negotiated) or base
        state = await call(session, "get_game_state")
        if asking > base or asking > (state.get("cash") or 0) - 300:
            await call(session, "unselect_item", soft=True)
            continue
        bought = await call(session, "buy_from_table", soft=True)
        if not bought.get("error"):
            COUNTERS["bought"] += 1
            log("  买入 %s 花费 %s" % (item_id, asking))
        await asyncio.sleep(0.8)


async def serve_buyer(session, client):
    await call(session, "clear_counter", soft=True)
    await asyncio.sleep(0.5)
    wanted_ids = set(client.get("buyingIdList") or [])
    wanted_tags = set(client.get("buyingTagList") or [])
    inventory = (await call(session, "get_inventory")).get("items") or []
    candidates = []
    seen = set()
    protected = {"mentor_contract", "tutorial_book", "tutorial_page", "dossier", "trashcan"}
    for item in inventory:
        item_id = item.get("id")
        if not item.get("owned") or item_id in seen or item_id in protected or (item.get("baseValue") or 0) <= 0:
            continue
        tags = set(item.get("tags") or [])
        if (wanted_ids and item_id in wanted_ids) or (wanted_tags and tags & wanted_tags):
            seen.add(item_id)
            candidates.append(item)
    log("  顾客收购 ids=%s tags=%s，我方可供 %d 件" % (sorted(wanted_ids), sorted(wanted_tags), len(candidates)))
    for item in candidates:
        item_id = item["id"]
        selected = await call(session, "select_item", {"id": item_id}, soft=True)
        if selected.get("error"):
            continue
        await asyncio.sleep(0.8)
        current = await call(session, "get_current_client")
        if not current.get("present"):
            return
        bargain = await call(session, "get_bargain_options")
        offer = (bargain.get("markup") or {})
        success = (offer.get("successChance") or {}).get("10")
        leave = (offer.get("leaveChance") or {}).get("10")
        if offer.get("can") and success is not None and success >= 45 and (leave is None or leave <= 20):
            result = await call(session, "bargain", {"type": "markup", "percent": 10}, soft=True)
            if not result.get("error"):
                COUNTERS["bargains"] += 1
                log("  尝试加价 10%% (成功 %s%% 离场 %s%%)" % (success, leave))
            await asyncio.sleep(0.8)
            if not (await call(session, "get_current_client")).get("present"):
                return
        sold = await call(session, "sell_from_table", soft=True)
        if not sold.get("error"):
            COUNTERS["sold"] += 1
            log("  卖出 %s (%s)" % (item_id, item.get("name")))
        await asyncio.sleep(0.8)


async def serve_client(session):
    for _ in range(30):
        if await handle_dialogue(session):
            await asyncio.sleep(0.6)
        client = await call(session, "get_current_client")
        if not client.get("present"):
            return
        log("顾客 %s(%s) intent=%s" % (client.get("name"), client.get("id"), client.get("intent")))
        intent = client.get("intent")
        if intent == "DIALOGUE":
            await handle_dialogue(session)
        else:
            if client.get("isSelling") or intent == "SELL":
                await serve_seller(session, client)
            if client.get("isBuying") or intent == "BUY":
                await serve_buyer(session, client)
        for _ in range(5):
            await handle_dialogue(session)
            state = await call(session, "get_game_state")
            if state.get("canDismissClient"):
                await call(session, "dismiss_customer", soft=True)
                await asyncio.sleep(0.8)
                return
            if not (await call(session, "get_current_client")).get("present"):
                return
            await asyncio.sleep(1)
    raise RuntimeError("customer service exceeded loop limit")


async def regression(session):
    tools = await session.list_tools()
    log("官方 MCP SDK 已连接，工具数=%d" % len(tools.tools))
    required = {"new_game", "open_shop", "buy_from_table", "sell_from_table", "bargain", "end_day",
                "sleep_confirm", "get_save_status", "quit_to_menu", "continue_run"}
    missing = required - {tool.name for tool in tools.tools}
    if missing:
        raise RuntimeError("missing MCP tools: " + str(sorted(missing)))

    await call(session, "new_game", {
        "difficulty": "normal", "traits": ["saving", "bad_lease"],
        "skipIntro": False, "endless": False,
    })
    for _ in range(40):
        await asyncio.sleep(1)
        if (await call(session, "get_game_state")).get("hasRun"):
            break
    else:
        raise RuntimeError("new game did not start")
    log("开局完成")

    await call(session, "clear_counter")
    await call(session, "open_shop")
    await asyncio.sleep(2.5)
    idle = 0
    for _ in range(400):
        state = await call(session, "get_game_state")
        if not state.get("hasRun"):
            raise RuntimeError("run disappeared")
        if await handle_dialogue(session):
            await asyncio.sleep(0.6)
            continue
        client = await call(session, "get_current_client")
        if client.get("present"):
            idle = 0
            await serve_client(session)
            continue
        if state.get("canNextClient"):
            idle = 0
            await call(session, "call_next_customer")
            await asyncio.sleep(2.5)
            continue
        if state.get("canEndDay") and state.get("storeState") == "OPEN":
            break
        idle += 1
        if idle > 30:
            raise RuntimeError("day loop idle timeout")
        await asyncio.sleep(1)
    else:
        raise RuntimeError("day loop exceeded 400 steps")

    await call(session, "end_day")
    await asyncio.sleep(1.5)
    summary = await call(session, "get_day_summary")
    print("MCP_DAY_REPORT " + json.dumps(summary, ensure_ascii=False), flush=True)
    await call(session, "sleep")
    await asyncio.sleep(1)
    await call(session, "sleep_confirm")
    await asyncio.sleep(2.5)
    for _ in range(20):
        state = await call(session, "get_game_state")
        if state.get("storeState") == "MORNING":
            break
        await asyncio.sleep(1)
    else:
        raise RuntimeError("sleep did not reach next morning")

    saved = await call(session, "get_save_status")
    if (saved.get("runNumber") != state.get("runNumber")
            or saved.get("intact") is not True or saved.get("hasSaveKeys") is not True
            or saved.get("savedDay") != 2 or saved.get("savedCash") != state.get("cash")):
        raise RuntimeError("first night did not produce the expected save: " + repr(saved))

    stats = summary.get("stats") or {}
    if COUNTERS["bought"] < 1 or COUNTERS["sold"] < 1 or COUNTERS["bargains"] < 1:
        raise RuntimeError("day completed but trade/bargain coverage was insufficient: " + str(COUNTERS))
    if (stats.get("customersServed") or 0) < 1:
        raise RuntimeError("day summary reports no customers")

    await call(session, "quit_to_menu")
    for _ in range(30):
        state = await call(session, "get_game_state")
        if state.get("scene") == "EmporiumMenu" and not state.get("hasRun"):
            break
        await asyncio.sleep(1)
    else:
        raise RuntimeError("could not return to the main menu to reload the test save")
    await call(session, "continue_run", {"slot": saved["slot"]})
    for _ in range(40):
        state = await call(session, "get_game_state")
        if state.get("hasRun") and state.get("storeState") == "MORNING":
            break
        await asyncio.sleep(1)
    else:
        raise RuntimeError("the saved run could not be reloaded")
    loaded = await call(session, "get_save_status")
    if (loaded.get("slot") != saved["slot"] or loaded.get("savedDay") != saved["savedDay"]
            or loaded.get("intact") is not True or loaded.get("hasSaveKeys") is not True
            or state.get("cash") != saved["savedCash"]):
        raise RuntimeError("reloaded state does not match the test save: " + repr(loaded))
    return {
        "ok": True,
        "sdk": "official Python MCP SDK",
        "protocolVersion": "2026-07-28",
        "toolCount": len(tools.tools),
        "saveReloaded": loaded,
        "counters": COUNTERS,
        "daySummary": summary,
        "nextState": state,
        "log": LOG,
    }


async def main():
    parameters = StdioServerParameters(
        command=sys.executable,
        args=[str(ROOT / "mcp_server.py")],
        env=dict(os.environ, PYTHONUTF8="1"),
    )
    report = {"ok": False}
    try:
        async with stdio_client(parameters) as (read, write):
            async with ClientSession(read, write) as session:
                initialized = await session.initialize()
                log("MCP protocol=%s" % initialized.protocol_version)
                report = await regression(session)
                report["protocolVersion"] = initialized.protocol_version
    except Exception as exc:
        report = {"ok": False, "error": str(exc), "counters": COUNTERS, "log": LOG}
        raise
    finally:
        REPORT_PATH.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
        print("MCP_VALIDATION " + json.dumps({k: v for k, v in report.items() if k not in ("log", "daySummary", "nextState")}, ensure_ascii=False), flush=True)


if __name__ == "__main__":
    asyncio.run(main())
