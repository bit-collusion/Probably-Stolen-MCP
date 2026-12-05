#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Dependency-free stdio MCP adapter for the Probably Stolen AIBridge HTTP API."""

import json
import sys
import urllib.error
import urllib.request

BASE_URL = "http://127.0.0.1:39777"
SERVER_VERSION = "1.0.0"
PROTOCOL_VERSIONS = {"2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25", "2026-07-28"}

QUERIES = {
    "get_game_state": ("/api/state", "Read day, store phase, cash, rent, queue, day-loop actions and the active native ending."),
    "get_inventory": ("/api/inventory", "Read owned items with ids, values and demand tags."),
    "get_current_client": ("/api/client", "Read the current customer, intent, demand lists, budget and counter items."),
    "get_customer_queue": ("/api/queue", "Read waiting customers."),
    "get_bargain_options": ("/api/bargain", "Read availability, success chance and customer-leave chance for all bargain types."),
    "get_dialogue": ("/api/dialogue", "Read the current dialogue and any choices; rich-text tags are stripped."),
    "get_new_game_options": ("/api/newgame", "Read starting scenarios, difficulties, perks and current new-game selections."),
    "get_day_summary": ("/api/day_summary", "Read end-of-day sales, stock spending, services, rent and loan data."),
    "get_save_status": ("/api/save_status", "Read the current slot's disk integrity checks and last saved day."),
    "get_market_events": ("/api/events", "Read active market events: shortages, surpluses, faction operations and their price effects."),
    "get_event_calendar": ("/api/calendar", "Read forecast of upcoming store events plus rent/loan due dates."),
    "get_wanted_list": ("/api/wanted", "Read wanted-customer posters, capture status and today's wanted visitor."),
    "get_commissions": ("/api/commissions", "Read active faction commissions: requested items, rewards and deadlines."),
    "get_equipment": ("/api/equipment", "Read owned aquaculture equipment, tank contents and operating state."),
    "get_sale_interests": ("/api/sale_interests", "Read which owned lots each current or waiting buyer is interested in according to the game. The negotiated quote remains authoritative."),
    "get_label_editor": ("/api/label_editor", "Read the current owned item's native label categories and choices after using a labeler on it."),
    "get_security_record": ("/api/security_record", "Read the game’s evidence level, recorded crimes and projected sentence."),
}

ACTIONS = {
    "new_game": ("new_game", "Start a new run from the main menu.", {
        "scenarioId": {"type": "string", "description": "Scenario id from get_new_game_options. Defaults to apprentice."},
        "difficulty": {"type": "string", "description": "Difficulty id from get_new_game_options."},
        "traits": {"type": "array", "items": {"type": "string"}, "description": "Starting perk ids."},
        "storeName": {"type": "string"}, "playerName": {"type": "string"},
        "skipIntro": {"type": "boolean"}, "endless": {"type": "boolean"},
    }, []),
    "open_shop": ("open_shutter", "Open the shutter and generate the day's customer queue.", {}, []),
    "close_shop": ("close_shutter", "Close the shutter.", {}, []),
    "call_next_customer": ("call_next", "Call the next queued customer.", {}, []),
    "dismiss_customer": ("dismiss_client", "Dismiss the current customer when the game allows it.", {}, []),
    "clear_counter": ("clear_counter", "Return the player's counter items to inventory so customers can place goods.", {}, []),
    "select_item": ("select_item", "Move an item into the negotiation zone.", {
        "id": {"type": ["string", "integer"], "description": "Item identifier from inventory or current customer."},
        "uid": {"type": "integer", "minimum": 0, "description": "Exact stack UID from inventory or current customer. Takes precedence over id."},
    }, []),
    "unselect_item": ("unselect_item", "Return the negotiated item from the negotiation zone.", {}, []),
    "display_item": ("display_item", "Put an owned inventory stack in the showcase before opening.", {
        "uid": {"type": "integer", "minimum": 0},
    }, ["uid"]),
    "move_owned_item": ("move_owned_item", "Move an owned item to the player's inventory or a supported machine slot.", {
        "uid": {"type": "integer", "minimum": 0},
        "machineUid": {"type": "integer", "minimum": 0},
        "destination": {"type": "string", "enum": ["inventory", "tank", "water", "dispenser", "butcher"]},
    }, ["uid", "destination"]),
    "use_owned_item_on": ("use_owned_item_on", "Apply an owned item's native interaction to another owned item.", {
        "uid": {"type": "integer", "minimum": 0},
        "targetUid": {"type": "integer", "minimum": 0},
    }, ["uid", "targetUid"]),
    "set_item_label": ("set_item_label", "Choose a native label for the specified item in the open label editor.", {
        "uid": {"type": "integer", "minimum": 0},
        "category": {"type": "string"},
        "label": {"type": "string"},
    }, ["uid", "category", "label"]),
    "close_label_editor": ("close_label_editor", "Close the open label editor for the specified item.", {
        "uid": {"type": "integer", "minimum": 0},
    }, ["uid"]),
    "buy_from_table": ("buy_from_table", "Buy the currently negotiated customer item.", {}, []),
    "buy_all_from_table": ("buy_all_from_table", "Buy all currently offered customer items.", {}, []),
    "sell_from_table": ("sell_from_table", "Sell the currently negotiated player item; optionally specify its id.", {
        "id": {"type": ["string", "integer"]},
    }, []),
    "sell_all_from_table": ("sell_all_from_table", "Sell all currently offered player items.", {}, []),
    "accept_barter": ("accept_barter", "Accept the current barter offer.", {}, []),
    "place_sell": ("place_sell", "Place an item for sale using the game's current placement state.", {}, []),
    "place_buy": ("place_buy", "Place an item for purchase using the game's current placement state.", {}, []),
    "bargain": ("bargain", "Make one bargaining offer; inspect chances first because failure may make the customer leave.", {
        "type": {"type": "string", "enum": ["discount", "markup", "buying_markup", "buying_discount", "blackmail", "threaten"]},
        "percent": {"type": "integer", "description": "Offer percentage supported by get_bargain_options."},
    }, ["type", "percent"]),
    "advance_dialogue": ("dialogue_advance", "Advance the current non-choice dialogue by one step.", {}, []),
    "choose_dialogue": ("dialogue_choice", "Choose a dialogue option by its zero-based index.", {
        "index": {"type": "integer", "minimum": 0},
    }, ["index"]),
    "end_day": ("end_day", "Open the end-of-day summary after the queue is empty.", {}, []),
    "sleep": ("sleep", "Open sleep confirmation after reading the day summary.", {}, []),
    "set_nightly_service": ("set_nightly_service", "Toggle an available service while the sleep panel is open.", {
        "id": {"type": "string", "description": "Service id from get_day_summary."},
        "enabled": {"type": "boolean"},
    }, ["id", "enabled"]),
    "sleep_confirm": ("sleep_confirm", "Confirm sleep and advance to the next morning.", {}, []),
    "continue_run": ("continue_run", "From the main menu, load a save slot. Defaults to the most recent slot.", {
        "slot": {"type": "integer", "minimum": 0},
    }, []),
    "quit_to_menu": ("to_menu", "Quit the current run back to the main menu WITHOUT saving; sleep first to keep the day.", {}, []),
}


def tool_definitions():
    tools = []
    for name, (_, description) in QUERIES.items():
        tools.append({
            "name": name,
            "description": description,
            "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
        })
    for name, (_, description, properties, required) in ACTIONS.items():
        tools.append({
            "name": name,
            "description": description,
            "inputSchema": {
                "type": "object", "properties": properties,
                "required": required, "additionalProperties": False,
            },
        })
    return tools


def http_json(path, payload=None):
    request = urllib.request.Request(
        BASE_URL + path,
        data=None if payload is None else json.dumps(payload).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="GET" if payload is None else "POST",
    )
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            return json.load(response)
    except urllib.error.HTTPError as exc:
        try:
            body = json.load(exc)
        except Exception:
            body = {"error": str(exc)}
        if isinstance(body, dict):
            body.setdefault("error", str(exc))
            body["httpStatus"] = exc.code
            return body
        return {"error": str(exc), "httpStatus": exc.code, "response": body}


def execute_tool(name, arguments):
    if name in QUERIES:
        return http_json(QUERIES[name][0])
    if name in ACTIONS:
        action = ACTIONS[name][0]
        payload = dict(arguments)
        payload["action"] = action
        return http_json("/api/action", payload)
    raise ValueError("Unknown tool: " + name)


def result_for_tool(name, arguments):
    try:
        result = execute_tool(name, arguments)
        is_error = isinstance(result, dict) and bool(result.get("error"))
    except Exception as exc:
        result = {"error": str(exc)}
        is_error = True
    response = {
        "content": [{"type": "text", "text": json.dumps(result, ensure_ascii=False)}],
        "isError": is_error,
    }
    if isinstance(result, dict):
        response["structuredContent"] = result
    return response


def send(message):
    sys.stdout.write(json.dumps(message, ensure_ascii=False, separators=(",", ":")) + "\n")
    sys.stdout.flush()


def handle(request):
    method = request.get("method")
    request_id = request.get("id")
    if method and method.startswith("notifications/"):
        return None
    if method == "initialize":
        requested = (request.get("params") or {}).get("protocolVersion")
        version = requested if requested in PROTOCOL_VERSIONS else "2025-06-18"
        return {"jsonrpc": "2.0", "id": request_id, "result": {
            "protocolVersion": version,
            "capabilities": {"tools": {"listChanged": False}},
            "serverInfo": {"name": "probably-stolen-ai-bridge", "version": SERVER_VERSION},
            "instructions": "Use the read tools before acting. Bargaining and dismissing customers depend on live game state.",
        }}
    if method == "ping":
        return {"jsonrpc": "2.0", "id": request_id, "result": {}}
    if method == "tools/list":
        return {"jsonrpc": "2.0", "id": request_id, "result": {"tools": tool_definitions()}}
    if method == "tools/call":
        params = request.get("params") or {}
        name = params.get("name") or ""
        arguments = params.get("arguments") or {}
        if not isinstance(arguments, dict):
            return {"jsonrpc": "2.0", "id": request_id, "error": {"code": -32602, "message": "arguments must be an object"}}
        return {"jsonrpc": "2.0", "id": request_id, "result": result_for_tool(name, arguments)}
    return {"jsonrpc": "2.0", "id": request_id, "error": {"code": -32601, "message": "Method not found: " + str(method)}}


def main():
    for line in sys.stdin:
        if not line.strip():
            continue
        try:
            request = json.loads(line)
            response = handle(request)
        except Exception as exc:
            response = {"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": str(exc)}}
        if response is not None:
            send(response)


if __name__ == "__main__":
    main()
