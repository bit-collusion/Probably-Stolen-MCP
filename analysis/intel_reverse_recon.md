# 情报系统逆向侦察报告（G1）

日期：2026-11-29 ｜ 工具：toolchain/find_types.py + dump_sigs.py ｜ 目标：Assembly-CSharp.dll（本机 buildid 26525552）

## 类型定位总表

| 情报系统 | 类型 | 访问路径 |
|---|---|---|
| 市场事件管理器 | `StoreEventManager` | `StoreStation.Instance.storeEventManager`（单例模式同 PlayerStore） |
| 市场事件本体 | `StoreEvent` | `StoreEventManager.GetActiveEvents()` / `futurEvents` + `futurEventsDay` |
| 事件价格效果 | `NegociationData`（itemType, value, publicDisplay, reason） | `StoreEvent.negociationDatas` |
| 事件蓝图/生成 | `StoreEventBlueprint`、`EventListNormal/Special/...` | `StoreEventManager.normalEventBlueprints` 等静态字段 |
| 通缉名单数据 | `StoreClientListWanted` | 静态：`POSTER_IDS`、`wantedClientList`、`CreateWanted1..9()` |
| 通缉状态（每局） | `PlayerStore.wantedStatus`、`wantedPersonVisitedToday/Name/Id`、`HandleWantedPersonVistedCheck()` | `PlayerStore.Instance` |
| 市场委托 | `StoreRequest` / `StoreRequestList` | `PlayerStore.Instance.storeRequests`（活动委托）；`StoreRequestList.*` 静态工厂（含 Rev* 革命军委托、MedShortage*、Meteor* 等） |
| 晨报 | `NewsPaper`（UI）| 解锁状态：`PlayerStore.isNewspaperUnlocked` / `newspaperUnlockDay` |
| 日历 | `StoreCalendar`（UI） | 未来事件见 `StoreEventManager.futurEvents` |
| 情报纸条 | `StoreEvent.CreateSlip(int)` / `CreateAndAddSlip(int)`、`HandnoteUIManager.OpenPanel(GameItem)` | 情报=创建未来事件并入队（`QueueFuturEvent`），与攻略"情报是新增事件"一致 ✅ |
| 笔记本 | `StoreNotebook` / `NotebookElement` / `IntelHelper`（各类导师便条工厂） | UI 层 |
| 展示柜 | `PlayerStore.showcaseInvJSON`、`isDisplayCaseIntroduced` | 物品栏序列化 JSON |
| 派系声望 | `PlayerStore.storeReputations` | 现有 `api/state` 已输出 |

## 关键机制与代码印证

- **情报 = 预排事件**：`StoreEventManager.QueueFuturEvent(StoreEvent, int day, bool)` + `HandleFuturEvent()`，`futurEvents`/`futurEventsDay` 存储。Wiki 称"买情报会新增事件并显示在日历上"——代码结构一致。
- **事件字段完备**：`identifier`、`newsName`、`displayName`、`newsDescription`、`startDay`、`duration`/`totalDuration`、`currentDay`、`IsKnown`（情报预告可见）、`isFactionOperation` + `sourceFaction`、`IsSurplus()/IsShortage()`、`GetEventPriceEffect()`。`api/events` 可直接序列化这些字段。
- **事件生成概率**：`HandleNewEventNormale()` + `PickRandomEventByType(EventType)` + `StoreEventBlueprint.odd`；`DAY_UNTIL_NORMAL_EVENT_SPAWN` 静态常量（攻略称第 6 天起，待读值验证）。
- **通缉犯**：9 个 `CreateWantedN()` 工厂；`WantedElement.identifier` + `cross`（划掉=已抓获）；`WantedUIManager.OnArrested(string)`。`StoreClientListWanted` 含常量：`BAILEY_WHOLESALE`、`BUTCHER_RETURN_WHOLESALE`、`ARTHUR_SPARED_REVOLUTION_REP`（=15，印证攻略"放走亚瑟革命军+15"）、`LI_FORMULA_NOTE_VALUE` 等，与 Wiki 数值可对账。
- **委托**：`StoreRequest` 字段含 `factionId`、`requiredItem/requiredItemCount`、`creditReward`、`reputationReward`、`duration`、`sourceEventId`（事件委托直接挂事件 id）。`CanFillRequest()/FillRequest()` 已存在 → 未来可加"交付委托"动作端点。

## 端点实现建议（按成本排序）

1. `api/events`：遍历 `StoreStation.Instance.storeEventManager.GetActiveEvents()`，输出 identifier/displayName/剩余天数/negociationDatas/IsSurplus/IsShortage/isFactionOperation。**纯只读，成本最低。**
2. `api/calendar`：`futurEvents` + `futurEventsDay`（情报预报）+ 交租/贷款倒计时（已有）。**只读，成本低。**
3. `api/wanted`：`StoreClientListWanted.POSTER_IDS` + `PlayerStore.wantedStatus` 合并输出赏金/抓获状态。**只读，成本低。**
4. `api/commissions`：`PlayerStore.Instance.storeRequests` 序列化。**只读，成本低。**
5. 扩展 `api/client`：当前顾客比对通缉名单（伪装身份字段需先定位 StoreClient 的通缉标记——`wantedClientList` 比对或 StoreClient 字段，待查）。
6. `api/display`（展示柜读写）：`showcaseInvJSON` + 摆/撤动作——成本最高，G3 策略组才需要。

## 待验证

- `DAY_UNTIL_NORMAL_EVENT_SPAWN` 的实际值（攻略说第 6 天）。
- `wantedStatus` 的数据结构（数组/字典、状态枚举含义）。
- StoreClient 上标识通缉犯的字段（用于 api/client 扩展）。
- 议价动作 → 声望扣减的精确公式（Knowledge §5 遗留项）：找议价成功后的声望结算代码。
