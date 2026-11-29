# 交接报告（HANDOFF）

> 面向新会话 / 新 Harness 实例的冷启动指南。读完这份文件 + `docs/KNOWLEDGE.md` 即可接手迭代，无需重新探索环境。
> 最后更新于 2026-11-30。

## 1. 项目现状

游戏内 Mod 提供本机 HTTP+JSON API。`tools/mcp_server.py` 将其中 38 项能力封装为 stdio MCP 工具，使用 Python 标准库。

已完成的里程碑（验收标准与结果见各实验报告）：

| 里程碑 | 状态 | 产出 |
| --- | --- | --- |
| G1 情报与知识库 | ✅ | `docs/KNOWLEDGE.md`；情报端点 events/calendar/wanted/commissions；声望-客流实验 `docs/experiments/rep_traffic_2026-11-29.md` |
| G2 实验基建 | ✅ | 无头模式、timeScale 加速、存档快照 A/B；`docs/EXPERIMENT_INFRA.md`、`docs/SAVE_SNAPSHOTS.md` |
| G3 策略组 | 已拆分 | 同级 `Probably-Stolen-Strategies` 维护策略和实验。早期脚本可在仓库历史中查阅 |
| G4 历史回归 | 已验证 | 原生对话选项、当时的 35 工具及错误处理回归 |

## 2. 环境路径

- 本机仓库位于 `D:\AiGameProject\REA\Probably-Stolen-MCP`
- 同级策略工程位于 `D:\AiGameProject\REA\Probably-Stolen-Strategies`
- 本机 Steam 游戏位于 `D:\Steam\steamapps\common\Probably Stolen`
- Mod 部署位：`<游戏目录>\Mods\AIBridge\AIBridge.dll`（改 C# 后必须：构建 → 复制 DLL → 重启游戏才生效）
- 存档目录：`%USERPROFILE%\AppData\LocalLow\Questing Goose Studio\Probably Stolen\save_N.es3`
- API：`http://127.0.0.1:39777`（GET 读状态，POST `api/action` 做动作）
- MCP 回归客户端的依赖列在 `tools/requirements-mcp-test.txt`

## 3. 常用操作

```bash
# 构建（基线：0 警告 0 错误；不要管道 tail 后再 && 链，会吞退出码）
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1 -ManagedDir "D:\Steam\steamapps\common\Probably Stolen\Probably Stolen_Data\Managed"

# 无头启动（在 exe 目录下执行）
cmd //c start "" "Probably Stolen.exe" -batchmode -nographics
# 停止
powershell Stop-Process -Name 'Probably Stolen' -Force

# 回归（游戏运行中执行）
python tools/mcp_regression.py
python tools/verify_errors.py
```

## 4. 已修复的关键问题

1. 等待选项时 `IsCurrentDialogEnd()` 也可返回 true。先处理 `isChoice`，再判断对话结束。
2. 主菜单自带占位 `PlayerStore`。真实对局还要求 `MainMenuUIController.Instance == null`。
3. `ItemTracker` 跨场景保留旧对象。库存按 UID 去重并优先选择当前可达实例。
4. 旧开局入口漏写原生职业类型和 ID，导致完整可读的存档在预览中显示「存档已损坏」。现从原生目录选择职业，回归以学徒和水商预览核对。
5. 第七夜故障曾由实验脚本关闭所有自定义窗口引发，隐藏的日结窗口被一并销毁。调试动作现在只关闭指定临时面板。四条原生实验分支均跨过第七夜并核对落盘。
6. `continue_run` 支持显式槽号，加载前核对原生完整性和必要存档键。睡眠后先确认次日早晨，并校验 `savedDay`、`savedCash` 和槽号。 [存档快照](docs/SAVE_SNAPSHOTS.md)

## 5. 已验证机制

- 议价/加价伤声望：**实证 + 逆向公式双重证实**（markup 30% 一笔 → 下层区声望 −2；压价收购 −6 固定档），声望每日缓慢恢复。
- 声望 → 客流：3 天窗口内**未观察到**影响（已如实记录，权重是否引用声望标"未验证"）。
- `api/commissions` 的市场委托需要相应网络升级解锁。接口可读需求、奖励和截止时间。
- `api/state.daysElapsed` 是 StoreDate.today 常 null 的替代字段。

## 6. 策略实验交接

策略工程保留量化目标、原始日志和评分报告。第 14 天原生学徒配对里，新版现金比基线少 200。留出的水商开局里，新版现金高 583，但该局拾荒货回款 600，基线没有同样的夜间引导与回款。两种开局的新版采购转售毛利均低于基线。后续验收需要控制夜间活动并按统一规则验证终点资产的清算回款。原生总估值已包含现金。

2026-11-30 的源码构建成功，stdio 枚举 38 个工具。实盘确认了原生开局、按槽继续、跨夜保存与预览核验。Workshop 订阅环境仍待验收。 [Workshop 发布状态](workshop/PUBLISH.md)

## 7. 文档地图

- `README.md` —— 项目简介、构建安装
- `HARNESS.md` —— HTTP/MCP 接入、38 工具清单、玩法 Prompt
- `docs/KNOWLEDGE.md` —— 游戏机制知识库（来源/置信度标注）
- `docs/EXPERIMENT_INFRA.md` —— 无头模式、timeScale、dev 端点
- `docs/SAVE_SNAPSHOTS.md` —— 存档快照流程
- `docs/ROADMAP.md` —— 工程路线图
- `docs/experiments/` —— 受控实验报告
