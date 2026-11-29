# 存档快照与恢复流程（实验基建）

> 用途：受控实验（声望-客流、策略组 A/B）要求从同一状态反复重开对局。
> 本文档是 G2「存档快照 A/B」验收的操作规范，已实测通过：同一快照恢复 3 次后
> `api/state` 现金 / 日期 / 库存数完全一致（cash 600、MORNING、inv 31）。

## 存档文件布局

目录：`%USERPROFILE%\AppData\LocalLow\Questing Goose Studio\Probably Stolen\`

| 文件 | 作用 |
| --- | --- |
| `save_N.es3` | 槽位 N 的当前存档（ES3 格式，JSON） |
| `saves_index.es3` | 槽位索引（SaveFiles.Index），注册每个槽位的预览信息 |
| `save_N_dayM_YYYYMMDD-HHMMSS.es3` | 历史快照（SaveFiles.RotateIntoHistory 自动轮换） |

- 槽位号 ≈ `runNumber - 1`（run 34 → `save_33.es3`）。也可用「最近修改的
  `save_N.es3`」判断当前槽位。
- `SaveFiles.Slot(int)` 生成文件名，`SaveFiles.AbsolutePath` 拼到
  `Application.persistentDataPath`。
- 游戏在睡觉时自动保存（`sleep_confirm` → `OnEndDayButtonClick`）。
- 读取存档时槽位文件也会被 touch（mtime 更新不代表内容变化）。

## 快照制作与恢复

```bash
SAVEDIR="$USERPROFILE/AppData/LocalLow/Questing Goose Studio/Probably Stolen"

# 1. 制作快照（在对局内、刚睡醒的 MORNING 状态最干净）
cp "$SAVEDIR/save_33.es3" "$SAVEDIR/snap_myexperiment.es3"

# 2. 进行实验操作（skip_days / agent_loop / 手动）

# 3. 回主菜单（不保存）
curl -X POST http://127.0.0.1:39777/api/action -d '{"action":"to_menu"}'

# 4. 用快照覆盖回槽位文件（saves_index.es3 不需要动）
cp "$SAVEDIR/snap_myexperiment.es3" "$SAVEDIR/save_33.es3"

# 5. 继续游戏
curl -X POST http://127.0.0.1:39777/api/action -d '{"action":"continue_run"}'
```

## continue_run 的实现路径

游戏主菜单「继续」按钮的真实流程（IL 逆向确认）：

```
MainMenuUIController.OnContinueClick
  -> ES3 检查失败时弹确认面板（此时不能强穿，否则会开新档）
  -> NewGamePerksUI.Open（特质界面，继续存档也会经过）
OnPerkFinishedClick -> CloseNewGameMenu + StartNewGameClick
  -> StartBlackscreenSequence -> 场景加载 -> 读档
```

Mod 的 `continue_run` 动作复刻该路径：`OnContinueClick()` 后检查
`NewGamePerksUI.IsOpen`，未打开说明被确认面板拦截，直接报错返回；
打开了才调 `OnPerkFinishedClick()`。

## 已知坑（实测发现）

1. **菜单场景有 dummy PlayerStore**：`EmporiumMenu` 场景自带一个
   PlayerStore 实例（cash 0、runNumber 0、attractiveness 250）。
   `PlayerStore.IsInstanceExist()` 在主菜单也返回 true。
   **判定真实对局必须用** `IsInstanceExist() && MainMenuUIController.Instance == null`
   （`api/state` 的 `hasRun` 即如此计算，`scene` 字段输出活动场景名）。
2. **ItemTracker 跨场景累积**：Mod 的 GameItem 注册表在每次读档后累积旧实例，
   同一物品（uid 稳定）会出现 N 份。`api/inventory` 已按 uid 去重并优先选取
   仍挂在当前库存图上的活实例；计数因此与读档次数无关。
3. **runNumber 不回滚**：它是全局计数（存于索引/设置），恢复快照后
   runNumber 继续递增，现金/日期/库存等档内字段才随快照回滚。
   对拍时请用现金、日期、库存数，不要用 runNumber。
4. **to_menu 不保存**：回主菜单前若想保留进度，先 `end_day` + `sleep` +
   `sleep_confirm`。
5. **continue_run 加载的是"最新"槽位**：快照必须覆盖到当前最新槽位
   （mtime 最新的 `save_N.es3`），否则静默加载别的档。
   `strategy_runner.py` / `experiment_rep_traffic.py` 的 `--slot` 缺省即自动探测。
   插曲：一次 stray `new_game` 新建了槽位，导致后续"恢复快照"实际玩的是新档——
   实验前务必确认槽位。
