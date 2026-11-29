# AIBridge 工程目标：Probably Stolen 自主经营 AI 与通用 Harness Mod

## 总目标

把《Probably Stolen》(Steam 4348910) 的 AI Bridge Mod 从"核心玩法 API 已通"推进到两个阶段成果：

1. **策略自主经营**：用户与 AI 约定本局策略后，AI 能自主完成开局（难度/特质/店名）、每日买卖与议价决策、日循环推进，并在每天关店后基于日结数据与用户讨论策略调整。
2. **通用 Harness Mod**：Mod 作为独立、可订阅（Steam Workshop）、语言无关的 HTTP+JSON 服务发布，任何 AI Harness（含 MCP 客户端）无需本机工具链即可接入游玩。

## 现状基线（全部实测通过）

- 交易：买/卖单个与全部、以物易物（实测成交）。
- 议价：6 种议价动作 + 每种的成功率/离场率查询（实测成功与离场）。
- 对话：全文读取（去富文本标签）、推进、选项数组（选项真实场景未实测）。
- 日循环：开门→叫客→送客→日结→睡觉→下一天，租金/贷款/声望/日期可读。
- 顾客：需求方向、buyingIdList/buyingTagList、预算、谈判物品。
- 工具包括 `tools/ps.py`、`tools/mcp_server.py`、错误回归和 MCP 回归。策略编排已迁往同级 `Probably-Stolen-Strategies`。
- Workshop 模板、发布脚本与干净环境验收脚本位于 `workshop/` 和 `tools/`；尚未执行 Steam 上传。

## 里程碑与验收标准

### M1 开局设置 API 化 — ✅ 已完成
- 逆向新游戏设置 UI（难度选择、特质选择、店名/玩家名、跳过开场、无尽模式）。
- 新增动作：`new_game {difficulty, traits[], storeName, playerName, skipIntro, endless}`（可拆分）。
- 新增查询：`api/newgame` 返回可选难度列表、特质列表（id、名称、正负、点数、互斥）、当前选择。
- **验收**：零屏幕开新局，指定的难度与特质在 `api/state` 和后续游戏中生效。

### M2 日结数据 API 化 — ✅ 已完成
- 新增查询：`api/day_summary` 返回当天收支明细（买入/卖出/夜间费用/租金等）、日结界面可读字段。
- **验收**：`end_day` 后能读出完整日结 JSON，数值与界面一致。

### M3 策略编排层与整局回归 — ✅ 已完成（2026-11-28）
- 历史 `agent_loop.py`（现位于同级策略工程的 `legacy/tools`）支持设置收购偏好、利润率目标、议价激进度和预算上限，驱动状态读取、决策、执行与日结。
- **验收**：约定一个具体策略后，AI 从开局自主经营至少 2 个完整游戏日；每天关店后输出日结摘要与策略讨论要点；回归脚本覆盖 开局→开门→对话→交易→议价→日结→睡觉 全链路。
- **实测**：默认策略从主菜单新开一局，连续经营 2 天并进入第 3 天早晨。第 1 天 `salesToday=96`、`stockSpent=95`、现金 `751`；第 2 天 `salesToday=0`（无匹配库存的买家）、累计 `stockSpent=245`、现金 `596`。两天均输出 `DAY_REPORT` 与 `STRATEGY_NOTES`。
- **回归修复**：清柜台避免卖家无法摆货；搜索谈判区物品并给买家候选按 id 去重，第二位星际客可正常连续购买不同商品。
- **未覆盖**：回归中未出现真实对话选项，`dialogue_choice` 仍标为未实测。

### M4 MCP 封装与通用接入文档 — ✅ 已完成（2026-11-28）
- 薄 MCP server（stdio），把现有 HTTP API 包成标准 tools；不引入新逆向。
- 面向 harness 的接入文档：工具清单、调用示例、典型玩法 prompt。
- **验收**：用一个通用 MCP 客户端完成"开局→经营 1 天"全流程。
- **实现**：`tools/mcp_server.py` 仅使用 Python 标准库，初始暴露 29 个标准工具（G1 后增至 35 个）；`HARNESS.md` 覆盖 HTTP/MCP 两种接入、配置、工具、示例与玩法 Prompt。
- **实测**：官方 Python MCP SDK（协议 `2025-11-25`）从主菜单开局并经营完整 1 天，买入 5 件、卖出 4 件、议价 2 次；`salesToday=108`、`stockSpent=95`、现金 `763`，随后睡觉进入下一天。`tools/mcp_regression_last.json` 记录 `ok=true`。
- **未覆盖**：真实对话选项仍未出现，MCP 验收计数 `choices=0`。

### M5 Workshop 发布与健壮性 — 部分完成，尚未上传
- ✅ 游戏内 `mod-scan ai_bridge` 同一扫描入口确认无 hard flag：147 个方法仅检测 `network`，清单完整覆盖，无未声明能力。清除了两处 computed reflection；报告为 `analysis/modscan_ai_bridge.txt`。
- ⏳ Steam 上传尚未执行。`tools/upload_workshop.ps1`、`tools/verify_workshop_clean.py` 和 `workshop/PUBLISH.md` 已就绪；上传需用户通过官方 steamcmd 交互输入凭据。
- ✅ 错误码一致性：`tools/verify_errors.py` 25/25 通过，参数错误 400、不可操作 409，错误均带消息；全局内部异常为 500 带详情。修复了无顾客买入空引用和早晨意外跳过一天等边界问题。M5 修改后未再次执行完整经营回归。
- **发布前置条件**：扫描报告提示含网络能力的 Workshop Mod 需要开发者信任列表验证；当前为 `trust list: None`。
- **验收**：从 Workshop 订阅安装的干净环境（无本机工具链）能 ping 通 API 并完成一天经营。

## 约束与注意事项

- 新增动作优先复用游戏自身管理器方法（如 `StoreShutterButton.OpenShutter`），不要绕过事件逻辑直接改状态。
- 所有对话/物品文本输出前剥离富文本标签。
- 每完成一个里程碑更新 README 与 Workshop 描述，保持发布物料与构建同步。

## 已知风险

- 游戏版本更新可能改变字段/方法签名，需要重新定位对应类型与方法。
- 多天运营可能出现未覆盖事件（电话、报警、声望事件）→ 按需补端点。
- 对话选项数组已经过代码审查但未经真实选项场景实测 → M3 回归时优先验证。
