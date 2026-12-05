# Probably-Stolen-MCP

《Probably Stolen》（深空当铺，Steam AppID 4348910）的非官方 AI 控制桥。游戏内 Mod 将核心玩法暴露为本地 HTTP+JSON API，另附一个零第三方依赖的 stdio MCP 适配器，让 AI 或其他脚本无需截图和点击即可读写状态、交易、议价并推进日循环。

- 监听地址：`http://127.0.0.1:39777/`（仅本机回环，不对外开放）
- 所有接口返回 JSON；读取用 GET，动作用 POST `api/action`，body 为 `{"action": "<name>", ...}`
- MCP 适配器暴露 46 个标准工具。任意语言也可以直接调用 HTTP API。
- 本仓库不包含游戏程序、专有 DLL 或编译后的 Mod；游戏需自行购买

> **AI 协作者注意**：接手本项目前请先读 [`HANDOFF.md`](HANDOFF.md)（冷启动交接报告：环境路径、常用命令、已修复的坑、机制结论与下一步方向），再读 `docs/KNOWLEDGE.md`（游戏机制知识库）。

## 从源码构建与安装

构建只需要 .NET SDK 和你本机游戏自带的程序集，不需要反汇编工具链。把下面的 `ManagedDir` 替换为实际路径：

```bash
dotnet build -c Release -p:ManagedDir="<游戏目录>/Probably Stolen_Data/Managed"
```

也可以设置环境变量 `PROBABLY_STOLEN_MANAGED_DIR`，然后直接运行 `dotnet build -c Release`。

Windows 上推荐使用仓库根的 `build.ps1`（自动解析 dotnet 与 ManagedDir，默认 Release）：

```powershell
.\build.ps1 -ManagedDir "E:\SteamLibrary\steamapps\common\Probably Stolen\Probably Stolen_Data\Managed"
```

> 注意：在 Git Bash / MSYS 环境里启动子进程时，名字带括号的 `ProgramFiles(x86)` 环境变量会被丢弃，导致 NuGet 还原报 `Value cannot be null. (Parameter 'path1')`。`build.ps1` 已在进程内自动补回该变量；若坚持在 Git Bash 里直接调 `dotnet build`，需先执行 `export "ProgramFiles(x86)=C:\Program Files (x86)"` 一类的前置设置。

1. 使用游戏自带的 Mod 支持，找到 `<游戏目录>/Mods/`。
2. 新建 `Mods/AIBridge/`，复制 `manifest.xml` 和 `bin/Release/netstandard2.1/AIBridge.dll`。
3. 启动游戏并启用 Mod；在主菜单或局内访问 `http://127.0.0.1:39777/api/ping`，返回 `{"ok":true}` 即就绪。
4. 按 `HARNESS.md` 配置 MCP 客户端，或直接使用 HTTP API。

> 安全提示：该服务没有身份认证，只应监听本机回环地址。不要在不可信的本机环境中运行会发起请求的进程，也不要把端口暴露到局域网或公网。

## 查询接口（GET）

| 路径 | 内容 |
|---|---|
| `api/ping` | 存活检查 |
| `api/state` | 天数、时段、现金、租金倒计时、店铺状态、原生房契现金价、剩余按揭付款合计及当前原生结局 |
| `api/inventory` | 物品记录、估值和标签。`conditionValue` 是含容器内容的原生货况估值。`retailValue` 应用游戏的零售和当前市场系数。`inPlayerInventory`、`displayed` 和 `selectableByUid` 标记物品位置与可选性。实际成交以谈判区报价为准。 |
| `api/client` | 当前顾客：需求(买入/卖出)、buyingIdList/buyingTagList、谈判中物品、玩家出价物品、心理状态 |
| `api/queue` | 排队顾客及买家的需求和预算 |
| `api/bargain` | 6 种议价方式各自的可用性、每档成功率与顾客离场概率 |
| `api/dialogue` | 当前对话：标题、文本、是否选项、选项列表(文本+是否可用)、是否等待手动推进、是否结束 |
| `api/newgame` | 原生开局、难度、特质目录及当前选择 |
| `api/day_summary` | 日结数据：现金、销售统计(salesToday/totalSales/stockSpent 等)、服务费用明细与夜间总费用、租金/贷款倒计时 |
| `api/save_status` | 当前槽位的游戏原生文件完整性检查、必要存档键和已写入的日期与现金 |
| `api/equipment` | 可读的自有设备、养殖槽内容、储水、饲料和鱼的当前状态 |
| `api/sale_interests` | 当前及候场买家对自有批次的原生兴趣，按物品 UID 返回。最终成交仍受原生报价、预算与交易状态限制 |
| `api/label_editor` | 标签编辑器正在处理的自有物品、当前标签及可选标签 |
| `api/security_record` | 游戏原生的证据等级、记录数、记录总值和预计处分 |
| `api/debug/inventory` | 背包调试信息 |
| `api/debug/grids` | 各物品栏网格状态调试 |
| `api/debug/zones` | 顾客展示区、谈判区、背包等六个区域的物品调试 |

## 动作接口（POST api/action）

### 店铺与日循环
- `new_game {"difficulty": "normal", "traits": ["saving","bad_lease"], "skipIntro": false, "endless": false}` — **主菜单状态下**零屏幕开新局。难度与特质 id 见 `api/newgame`；特质校验同游戏规则（点数 ≤3、数量 ≤4+maxSlot、互斥检查），校验失败返回 400。其他动作在对局外返回 409。
- `open_shutter` — 开门（生成当日剧情顾客队列）。**必须用这个开门**，直接改状态不会有顾客。
- `close_shutter` — 关门
- `call_next` — 叫下一位顾客
- `dismiss_client` — 送走当前顾客
- `clear_counter` — 把展示区和谈判区里的玩家自有物品收回背包，避免柜台被占满后顾客无法摆货
- `end_day` — 打开日结界面
- `sleep` / `sleep_confirm` — 睡觉并确认，进入下一天
- `set_nightly_service {"id":"INSURANCE_SERVICE","enabled":true}` — 睡眠面板打开时变更已解锁、可切换的夜间服务

收到睡眠确认后，等店铺进入次日早晨，再用 `api/save_status` 核对 `intact`、`hasSaveKeys`、`savedDay` 和 `savedCash`。保存检查沿用游戏文件格式。需要验证游戏能完整重载时，再从主菜单继续该实验档。
存档状态端点只读当前槽位与游戏索引。此读取在 Mod 清单中声明为 `files` 能力。

### 物品与交易
- `select_item {"uid": <uid>}` — 把指定一摞物品移入谈判区。也可传 `id` 按物品标识选取首个匹配项
- `display_item {"uid": <uid>}` — 开门前把指定一摞自有货物放入展示柜
- `move_owned_item` — 根据 UID 移动自有物品，以原生格位规则判断能否放进背包或指定养殖设备
- `use_owned_item_on` — 对另一件自有物品执行游戏允许的原生物品互动
- `set_item_label` / `close_label_editor` — 在原生标签界面为指定 UID 选择标签或关闭编辑器
- `unselect_item` — 把谈判区物品移回
- `buy_from_table` / `buy_all_from_table` — 按当前谈判价买入（单个/全部）
- `sell_from_table {"id": <itemId>}` / `sell_all_from_table` — 卖出
- `accept_barter` — 接受以物易物
- `place_sell` / `place_buy` — 摆放出售/收购物品

### 议价
- `bargain {"type": <类型>, "percent": <档位>}`
  - 顾客**买**你的东西（你卖）：`discount`（给折扣）、`markup`（加价）
  - 顾客**卖**给你（你买）：`buying_markup`（提高出价）、`buying_discount`（压低价格）
  - 特殊：`blackmail`（敲诈）、`threaten`（威胁）
  - 先查 `api/bargain` 看成功率和离场率；议价失败顾客可能直接离场。

### 对话
- `dialogue_advance` — 推进对话（等价于按空格）
- `dialogue_choice {"index": <n>}` — 选择第 n 个选项
- 流程：反复 GET `api/dialogue`，`isChoice=true` 时用 `dialogue_choice`，否则 `dialogue_advance`，直到 `isEnd=true`。
- 返回的 `text`/`title`/`choices[].text` 已剥离富文本标签（`<u><b>` 等）。
- 已实测：导师、伦警官等完整对话可纯 API 读完并推进；选项列表会给出每项文本和 `enabled`，但截至 M3 回归仍未遇到真实选项场景，选择动作尚未实测。
- 注意 `active` 字段以"当前对话未结束"判定；游戏内 `isConversationActiveFlag` 不可靠（对话中仍为 0）。

## 策略客户端

游戏能力与协议在本工程维护。策略、基线、配置和实验工具在同级的 `Probably-Stolen-Strategies` 工程维护，经公开 HTTP 或 MCP 接口连接游戏。

此前随桥接仓库维护的策略脚本、配置和 A/B 数据可在拆分前的提交中查阅。 [历史版本](https://github.com/bit-collusion/Probably-Stolen-MCP/tree/e4da9e4d962229f4e9eb32938ff26093ffe0dbe1)

## MCP 与 Harness 接入（M4，已验收）

`tools/mcp_server.py` 是仅使用 Python 标准库的 stdio MCP 薄封装，把现有 HTTP API 暴露为 46 个标准工具。客户端配置、工具清单、调用示例和典型玩法 Prompt 见 `HARNESS.md`。其他语言也可跳过 MCP，直接连接语言无关的 HTTP+JSON API。

2026-11-28 使用官方 Python MCP SDK 完成真实验收：协议 `2025-11-25`，通过 stdio 调用适配器，从主菜单开局并经营完整 1 天，买入 5 件、卖出 4 件、执行 2 次加价议价；日结 `salesToday=108`、`stockSpent=95`、现金 `763`，随后睡觉进入下一天。结果保存在 `tools/mcp_regression_last.json`。本轮真实对话选项仍未出现（`choices=0`）。

验收环境仅需为测试客户端安装 `tools/requirements-mcp-test.txt`；游戏 Mod 和 MCP server 均不依赖该 SDK。

## 健壮性与发布检查（M5 部分完成）

- `python tools/verify_errors.py` 已在真实对局完成 25 项错误回归，全部通过：参数/JSON 错误为 400，无顾客、无对话或营业阶段不允许为 409，未知资源为 404；所有错误均带 `error` 消息。未处理异常由 `BridgeServer.Respond` 统一返回 500 和异常详情。运行后报告写入 `tools/error_regression_last.json`。
- 修复了错误参数类型导致 500、无顾客时买入方法空引用、早晨可意外跳过一天、全部交易和以物易物缺少状态检查等问题。上述 M5 边界修复后完成了错误回归，但没有再次执行完整经营回归。
- `api/modscan` 调用游戏内 `mod-scan ai_bridge` 的同一实现 `ModSecurityDebug.Scan`。2026-11-28 复扫 147 个方法，结果仅检测到 `network`，清单完整覆盖，无 hard flag、无未声明能力；报告见 `analysis/modscan_ai_bridge.txt`。
- 对话选项已改为强类型读取，不再使用会被拒绝的 computed reflection。
- **尚未执行 Steam Workshop 上传或干净订阅环境验收。** 游戏提示含 `network` 能力的 Workshop Mod 自 2026-12-10 起必须进入开发者信任列表才能在订阅环境加载；当前 `trust list: None`。
- `tools/upload_workshop.ps1` 会先核对包哈希，再由官方 steamcmd 交互询问密码和 Steam Guard；`tools/verify_workshop_clean.py` 会断言运行副本来自 Workshop 而非本地 Mods。完整步骤见 `workshop/PUBLISH.md`。

## CLI 工具

`tools/ps.py` 是对 API 的命令行封装：

```
python tools/ps.py state|inventory|client|queue|bargain|dialogue|dialogue_auto|debug
python tools/ps.py act <action> ['{"id":123}']
```

`dialogue_auto` 会自动推进整段对话并打印文本。

## 已知机制（逆向结论）

- 前 13 天只有剧情顾客（游戏设定）。
- 开门后 `StoreShutterButton.OpenShutter()` 内部先生成顾客队列再播动画。
- 议价失败顾客会真实离场（概率见 `api/bargain` 的 leaveChance）。
- 每局第一次对话会弹"对话与打字机设置"模态框，需手动关一次（UI 模态，API 无法关闭）。
- 无顾客时调用 `dismiss_client` 返回 409（旧版本会 500，已修复）。
- 开店流程速查：`open_shutter` → 反复 `call_next` →（交易/对话）→ `dismiss_client` → 队列清空后 `end_day` → `sleep` + `sleep_confirm`。
- 主菜单状态下不要调用任何读取 `PlayerStore.Instance` 的接口——它会**懒创建**店铺对象并在主菜单 NRE；`new_game` 已做豁免，特质查找走 `StartingPerkList.AllPerkDefinitionsWithMods()`（主菜单安全），不要用 `StartingPerk.GetPerkById`（内部碰 PlayerStore）。
- 柜台区域语义（EmporiumEntry）：`frontInvinvElement`=顾客展示区（`api/client` 的 items 读这里），`backInvinvElement`=谈判区（select_item 移入，playerCounterItems 读这里），`invElement`=玩家背包。
- 顾客意图有复合类型 `SELLNBUY`（既卖又买），用 isSelling/isBuying 标志分别处理；顾客摆货有入场延迟，读 items 前要等待。
