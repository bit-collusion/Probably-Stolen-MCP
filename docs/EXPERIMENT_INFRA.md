# 实验基建：无头模式与时间加速

> G2 验收记录，均已实测通过。

## 无头模式（-batchmode -nographics）

直接启动 exe 并附加 Unity 批处理参数（Steam 需在运行中）：

```bash
cd "E:\SteamLibrary\steamapps\common\Probably Stolen"
cmd //c start "" "Probably Stolen.exe" -batchmode -nographics
```

实测结论：

- Mod HTTP API 正常就绪（约 10 秒），`api/ping` 可用。
- `continue_run` 读档正常，完整一天经营（开门→清队列→日结→睡觉存档）
  API 全链路无错误。
- 无窗口、无渲染，适合策略组长时间自动迭代。

## 时间加速

```
POST /api/action {"action":"dev_timescale","scale":4}
```

- 范围 0.1–10，直接设置 `Time.timeScale`。
- 实测 4 倍速连续经营 3 天无异常（每日状态推进与现金变化一致）。
- 实验结束记得恢复 `scale:1`（本端点不进 Workshop 发布版）。

## 经营回归

在同级 `Probably-Stolen-Strategies/legacy` 中运行历史经营回归。

```bash
python tools/agent_loop.py --days 2 --no-new-game
```

- `--no-new-game` 在当前对局继续（无头模式下同样可用）。
- 验收基线：≥ 2 天、`DAY_REPORT` 每天正常输出、无未处理异常。
- 2026-11-29 实测：2 天通过，交易/议价/对话/日结正常
  （day1 cash 586 sales 20，day2 cash 536 sales 0 stockSpent 59）。
