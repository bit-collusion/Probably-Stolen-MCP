# 交接报告（HANDOFF）

> 面向新会话 / 新 Harness 实例的冷启动指南。读完这份文件 + `docs/KNOWLEDGE.md` 即可接手迭代，无需重新探索环境。
> 最后更新：2026-11-29（G1–G4 目标全部验收通过，commit `38e393e`）。

## 1. 项目现状

《Probably Stolen》的非官方 AI 控制桥：游戏内 Mod（C#，仓库根 4 个 .cs 文件）暴露本地 HTTP+JSON API，外加零依赖 stdio MCP 适配器（`tools/mcp_server.py`，35 个工具）。

已完成的里程碑（验收标准与结果见各实验报告）：

| 里程碑 | 状态 | 产出 |
| --- | --- | --- |
| G1 情报与知识库 | ✅ | `docs/KNOWLEDGE.md`；情报端点 events/calendar/wanted/commissions；声望-客流实验 `docs/experiments/rep_traffic_2026-11-29.md` |
| G2 实验基建 | ✅ | 无头模式、timeScale 加速、存档快照 A/B；`docs/EXPERIMENT_INFRA.md`、`docs/SAVE_SNAPSHOTS.md` |
| G3 策略组 | ✅ | `strategies/*.json` × 3 + `tools/strategy_runner.py` + `tools/ab_compare.py`；A/B 报告 `docs/experiments/strategy_ab_2026-11-29.md` |
| G4 历史欠账 | ✅ | 真实对话选项实测通过；MCP 35 工具回归 + 错误回归 25/25 |

## 2. 环境关键路径（本机，勿重新探索）

- 仓库：`D:\AiWorkspace\Kimi\Probably-Stolen-MCP`（main，remote: github.com/bit-collusion/Probably-Stolen-MCP，git 代理已配可直接 push）
- 游戏：`E:\SteamLibrary\steamapps\common\Probably Stolen`
- Mod 部署位：`<游戏目录>\Mods\AIBridge\AIBridge.dll`（改 C# 后必须：构建 → 复制 DLL → 重启游戏才生效）
- 存档目录：`%USERPROFILE%\AppData\LocalLow\Questing Goose Studio\Probably Stolen\save_N.es3`
- API：`http://127.0.0.1:39777`（GET 读状态，POST `api/action` 做动作）
- MCP 测试 venv：`D:\AiWorkspace\Kimi\AIBridge\.venv-mcp\Scripts\python.exe`（**注意：`D:\AiWorkspace\Kimi\AIBridge\` 是仓库建立前的遗留副本，不要编辑那边的源码，只借用 venv**）

## 3. 常用操作

```bash
# 构建（基线：0 警告 0 错误；不要管道 tail 后再 && 链，会吞退出码）
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1 -ManagedDir "E:\SteamLibrary\steamapps\common\Probably Stolen\Probably Stolen_Data\Managed"

# 无头启动（在 exe 目录下执行）
cmd //c start "" "Probably Stolen.exe" -batchmode -nographics
# 停止
powershell Stop-Process -Name 'Probably Stolen' -Force

# 回归（游戏运行中执行）
D:/AiWorkspace/Kimi/AIBridge/.venv-mcp/Scripts/python.exe tools/mcp_regression.py   # 35 工具
python tools/verify_errors.py                                                      # 错误回归 25/25

# 策略组 A/B
python tools/strategy_runner.py --profile strategies/<name>.json --days 5 --snapshot snap_abtest.es3 --timescale 3 --report ab_<name>.json
python tools/ab_compare.py tools/ab_*.json
```

## 4. 逆向工具链（已全局化，DLL 路径硬编码在脚本内）

- `disasm.cmd "Type:Method"` —— 方法级 IL 反汇编（例：`disasm.cmd "PlayerStore:GetCash"`）
- `dump_sigs.cmd "TypeA,TypeB"` —— 类/字段/方法签名导出
- `find_types.py <keyword>` —— 类型搜索
- 实体位置：`D:\AiWorkspace\Kimi\toolchain\`（disasm.py、dump_sigs.py、独立 dotnet）

## 5. 已修复的关键坑（勿回退）

1. **选项对话死锁**：等待选项时 `IsCurrentDialogEnd()=true`，旧代码先判 isEnd 导致 `dialogue_choice` 永远被拒。现为 **isChoice 优先**（Mod 侧 ApiHandlers.cs + 三个 Python 脚本统一）。
2. **菜单假对局**：主菜单场景存在 dummy PlayerStore（cash 0）。`hasRun` 判定 = `IsInstanceExist() && MainMenuUIController.Instance == null`。
3. **库存计数膨胀**：ItemTracker 跨场景累积，`GetAllPlayerItems` 按 uid 去重并优先取可达实例。
4. **strategy_runner --report 相对路径**：会拼接自身目录导致报告静默丢失；已改为写入前自动建目录。
5. **continue_run 加载逻辑**：加载 mtime 最新槽位，恢复快照必须覆盖最新槽位（脚本已自动探测）。

## 6. 机制层已验证结论（详见 KNOWLEDGE.md）

- 议价/加价伤声望：**实证 + 逆向公式双重证实**（markup 30% 一笔 → 下层区声望 −2；压价收购 −6 固定档），声望每日缓慢恢复。
- 声望 → 客流：3 天窗口内**未观察到**影响（已如实记录，权重是否引用声望标"未验证"）。
- `api/commissions` 恒为空是**正常**的：需购买"市场委托"网络升级解锁。
- `api/state.daysElapsed` 是 StoreDate.today 常 null 的替代字段。

## 7. 下一步方向（G3 报告结论）

1. **收购定价参数扫描**：buy_max_ratio ∈ {0.7, 0.85, 1.0, 1.1} × 3 策略组——当前三组参数都过严，交易量低到策略特征无法表达，是最大瓶颈。
2. **A/B 口径升级**：加入"现金 + 库存估值"总资产；窗口拉长到 10+ 天以覆盖完整"囤货→行情反转→卖出"周期。
3. 议价离场率在本快照商流下为 0%，议价风险收益未暴露，可构造高压测试场景。

## 8. 文档地图

- `README.md` —— 项目简介、构建安装
- `HARNESS.md` —— HTTP/MCP 接入、35 工具清单、玩法 Prompt
- `docs/KNOWLEDGE.md` —— 游戏机制知识库（来源/置信度标注）
- `docs/EXPERIMENT_INFRA.md` —— 无头模式、timeScale、dev 端点
- `docs/SAVE_SNAPSHOTS.md` —— 存档快照流程
- `docs/ROADMAP.md` —— 工程路线图
- `docs/experiments/` —— 受控实验报告
