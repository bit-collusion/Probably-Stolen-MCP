# AIBridge Harness 接入指南

本适配器把游戏内 HTTP API 封装为标准 MCP stdio 工具。游戏 Mod 本身只依赖游戏和 Mod 加载器；不截图、不点击、不依赖反汇编器、.NET SDK、MCP SDK 或本目录中的开发脚本。

## 两种接入方式

### 任意语言：直接连接 HTTP+JSON

启动游戏后访问 `http://127.0.0.1:39777/api/ping`。读取接口使用 GET，动作统一 POST 到 `/api/action`，请求体为 `{"action":"动作名", ...参数}`。接口与动作详见 `README.md`。

HTTP 服务仅监听本机回环地址，不开放局域网或公网。

### MCP 客户端：stdio 适配器

`tools/mcp_server.py` 只使用 Python 标准库，无需 `pip install`。在 MCP 客户端配置中加入：

```json
{
  "mcpServers": {
    "probably-stolen": {
      "command": "python",
      "args": ["<absolute-path-to-Probably-Stolen-MCP>/tools/mcp_server.py"]
    }
  }
}
```

将 `args` 中的路径替换为实际安装位置；如果客户端使用虚拟环境，可把 `command` 设为该环境的 Python 绝对路径。客户端会在需要时启动适配器，通过 stdio 通信；适配器再通过本机 HTTP 与游戏通信。

## 工具清单

### 状态读取

| MCP tool | 用途 |
|---|---|
| `get_game_state` | 天数、营业阶段、现金、队列、开局与难度、租赁与产权状态，以及游戏原生结局面板显示时的 `ending` |
| `get_inventory` | 物品、估值、标签及其背包、陈列和谈判台选择状态 |
| `get_current_client` | 当前顾客意图、需求、预算和柜台物品 |
| `get_customer_queue` | 排队顾客及买家的需求和预算 |
| `get_bargain_options` | 六类议价的可用性、成功率与离场率 |
| `get_dialogue` | 对话全文和选项 |
| `get_new_game_options` | 原生开局、难度、特质目录及当前选择 |
| `get_day_summary` | 日结收支、服务费用、租金与贷款 |
| `get_save_status` | 当前槽位、游戏原生文件完整性、必要存档键、已保存日期与现金 |
| `get_market_events` | 进行中的市场事件：短缺/滞销/派系行动及价格影响 |
| `get_event_calendar` | 事件预报队列与租金/贷款到期日 |
| `get_wanted_list` | 通缉海报、抓捕状态与当日通缉访客 |
| `get_commissions` | 派系委托：需求物品、奖励与期限 |
| `get_equipment` | 自有养殖设备、储水、投放物、鱼的体重与状态 |
| `get_sale_interests` | 当前和候场买家的预算、同款限制及符合原生购买条件的自有批次 UID |
| `get_label_editor` | 标签编辑器里的自有物品、可编辑字段及游戏提供的标签 |
| `get_security_record` | 原生治安记录与预计处分 |

`get_sale_interests` 返回 `current` 和按游戏队列排序的 `waiting`。每位买家的 `acceptedUids` 从柜台、背包、后仓及陈列柜等可参与谈判的自有批次中筛出。游戏允许买家通过专用规则选货，需求标签为空时也可能返回匹配批次。提交交易前请用谈判台上的原生报价核对预算。

`get_inventory` 的 `liquidVolumeMl` 以毫升计量，`waterPurity` 的满量刻度为 10000。便携净水器的 `remainingDurability` 为剩余耐久。对物品使用工具后重新读取批次，可以核对实际消耗及货况变化。

### 开局与日循环

`new_game`、`open_shop`、`close_shop`、`call_next_customer`、`dismiss_customer`、`clear_counter`、`end_day`、`sleep`、`set_nightly_service`、`sleep_confirm`、`continue_run`（主菜单继续最近存档）、`quit_to_menu`（不保存退回主菜单）。

用 `new_game` 的 `scenarioId` 选择目录中允许开局的原生职业。默认值为 `apprentice`。夜间服务在 `sleep` 打开面板后切换。确认睡眠后等到次日早晨，再调用 `get_save_status` 核对已落盘的日期、现金和开局预览。

同级的 `Probably-Stolen-Strategies` 提供经营策略、配对实验和连续租期验收。策略通过公开游戏接口读取状态和执行动作。

### 交易与议价

`select_item`、`unselect_item`、`display_item`、`buy_from_table`、`buy_all_from_table`、`sell_from_table`、`sell_all_from_table`、`accept_barter`、`place_sell`、`place_buy`、`bargain`。

### 设备与物品互动

`move_owned_item` 需要物品 UID 和目的地。可选目的地为 `inventory`、`tank`、`water`、`dispenser` 或 `butcher`。设备目的地还需传入 `machineUid`。`use_owned_item_on` 需要物品和目标两个不同的自有 UID。动作沿用原生格位和互动检查。顾客在场时，可用标签打印机编辑留在背包里的货物。

用 `use_owned_item_on` 将自有标签打印机用到目标货物上。用 `get_label_editor` 读取目标 `uid`、字段 `category` 和该字段 `choices` 中的标签 `id`。将三者作为 `uid`、`category`、`label` 传给 `set_item_label`，随后用 `close_label_editor` 关闭界面。标签使用游戏原生回调。选项的 `text` 对应游戏界面，`valueModifier` 是条件记录的内部字段。用 `get_inventory` 和谈判台报价核对实际估值，交易后用 `get_security_record` 观察游戏记下的结果。

### 对话

`advance_dialogue`、`choose_dialogue`。

所有工具返回文本 JSON；支持结构化内容的客户端也可读取 `structuredContent`。游戏拒绝操作、无顾客或参数错误会作为 MCP tool error 返回，并保留 HTTP 状态码和错误消息。

## 调用示例

读取状态：

```json
{"tool":"get_game_state","arguments":{}}
```

从主菜单开局：

```json
{
  "tool": "new_game",
  "arguments": {
    "difficulty": "normal",
    "traits": ["saving", "bad_lease"],
    "skipIntro": false,
    "endless": false
  }
}
```

买入顾客当前谈判物品：

```json
{"tool":"select_item","arguments":{"id":123}}
{"tool":"buy_from_table","arguments":{}}
```

卖出前尝试加价 10%：

```json
{"tool":"get_bargain_options","arguments":{}}
{"tool":"bargain","arguments":{"type":"markup","percent":10}}
{"tool":"sell_from_table","arguments":{}}
```

## 给 Harness 的典型玩法 Prompt

```text
你正在通过 MCP 经营 Probably Stolen 中的一家当铺。先读取 get_game_state。
如果处于主菜单，根据约定策略调用 new_game；如果已经开局，不要覆盖当前存档。

每天按以下循环操作：
1. MORNING 时先 clear_counter，再 open_shop。
2. 有对话时读取 get_dialogue；有选项则选择符合策略的 enabled 选项，否则推进至结束。
3. 有顾客时读取 get_current_client。卖家摆货可能有短暂延迟，柜台无货时先 clear_counter 并稍等。
4. 收购时核对估值、现金安全储备和收购偏好；出售时匹配 buyingIdList/buyingTagList，剧情买家可能拒绝重复 id。
5. 议价前必须读取 get_bargain_options，综合成功率、离场率和利润目标决定是否议价。
6. 顾客服务结束后，仅在 get_game_state 允许时 dismiss_customer；队列未完则 call_next_customer。
7. 队列清空后 end_day，读取 get_day_summary，向用户汇报销售、进货、费用、现金和下一日策略建议，再 sleep 与 sleep_confirm。

不要绕过游戏规则，不要在议价失败可能导致离场时假设交易仍然有效。每个动作后重新读取相关状态。
```

## 验收客户端

`tools/mcp_regression.py` 使用官方 Python MCP SDK，通过 stdio 启动上述适配器并真实完成“主菜单开局→经营一天→日结→睡觉”。它是开发验收工具，不是 Mod 或 MCP server 的运行依赖。

```bash
python -m venv .venv-mcp
.venv-mcp/Scripts/python -m pip install -r tools/requirements-mcp-test.txt
.venv-mcp/Scripts/python tools/mcp_regression.py
```

运行前必须手动将游戏返回主菜单；该验收会创建新对局，不要用它覆盖需要保留的存档。验收输出 `MCP_DAY_REPORT` 与 `MCP_VALIDATION`，详细记录写入 `tools/mcp_regression_last.json`。

2026-11-28 实测通过：官方 Python MCP SDK 以协议 `2025-11-25` 连接，从主菜单开局并完成一天经营。计数为买入 5 件、卖出 4 件、议价 2 次；日结销售额 108、进货支出 95、现金 763，随后成功进入下一天。验收报告中的 `ok=true`。2026-11-29 更新：工具数增至 35 个（G1 情报端点），真实对话选项已实测（鉴定委员会场景 choices=3，`dialogue_choice(0)` 成功），MCP 回归 35/35 通过。
