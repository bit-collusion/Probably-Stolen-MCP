# Workshop 发布与干净环境验收

> 当前状态：尚未上传 Steam Workshop，也未完成订阅环境验收。以下步骤供后续发布使用。

## 1. 准备发布包

源码仓不包含 `AIBridge.dll`。在仓库根目录构建并复制到 Workshop 内容目录：

```powershell
dotnet build -c Release -p:ManagedDir="<游戏目录>\Probably Stolen_Data\Managed"
Copy-Item "bin\Release\netstandard2.1\AIBridge.dll" "workshop\content\AIBridge.dll"
Copy-Item "manifest.xml" "workshop\content\manifest.xml"
```

发布前请自行准备 `workshop/content/preview.png` 预览图；该本地图片不纳入源码仓。`workshop/ai_bridge.vdf` 是版本控制内的模板，`publishedfileid=0`、`visibility=2`（私有）；上传脚本会生成包含本机绝对路径的 `workshop/ai_bridge.local.vdf`，该文件已被 `.gitignore` 排除。

## 2. 用户执行上传

安装官方 SteamCMD，并确保 `steamcmd.exe` 位于 PATH，或通过 `-SteamCmd` 指定其路径。在 PowerShell 中运行：

```powershell
powershell -ExecutionPolicy Bypass -File ".\tools\upload_workshop.ps1" -SteamCmd "<steamcmd目录>\steamcmd.exe"
```

脚本只询问 Steam 用户名。密码和 Steam Guard 验证码由官方 steamcmd 交互式询问，脚本不读取、不保存它们。脚本会先检查 DLL 和 manifest 哈希，避免上传旧构建。

上传成功后：

1. 检查 steamcmd 输出没有错误。
2. 检查 `workshop/ai_bridge.local.vdf` 已写入非零 `publishedfileid`。
3. 打开该 Workshop 页面，确认标题、描述、预览图和私有可见性。
4. 代码或 manifest 若再变化，必须重新构建、复扫并再次上传；不要把旧指纹交给开发者验证。

## 3. 开发者网络能力验证

扫描器提示：含 `network` 能力的 Workshop Mod 自 2026-12-10 起必须进入开发者信任列表，订阅环境才会加载。当前报告为 `trust list: None`。

需要向游戏开发者申请验证，提供：

- Mod：AI Bridge / `ai_bridge`
- Steam AppID：`4348910`
- Workshop publishedfileid：上传后填写
- 当前扫描指纹：见 `analysis/modscan_ai_bridge.txt`
- 用途：仅监听 `127.0.0.1:39777`，提供本地 HTTP+JSON 游戏控制，不开放外部网络

在开发者验证完成前，本机 `Mods/AIBridge` 可以运行，但这不等于 Workshop 订阅环境验收通过。

## 4. 干净订阅环境验收

1. 退出游戏。
2. 将本地 `Mods/AIBridge` 移到 Mods 目录之外备份，避免本地副本与订阅副本同时加载；不要删除项目源文件。
3. 用上传账号订阅该 Workshop 项目，等待 Steam 下载完成。
4. 启动游戏，在 Mods 界面启用订阅副本。若信任验证未通过，记录游戏提示，不要绕过安全机制。
5. 运行：

```bash
python tools/verify_workshop_clean.py
```

只有扫描路径包含 `steamapps/workshop/content/4348910/<publishedfileid>` 且 `WORKSHOP_CLEAN` 为 `ok=true`，才证明运行的是 Workshop 副本而不是本地开发副本。

6. 将游戏返回主菜单，再运行官方 MCP 客户端完整一天验收。注意：该测试会创建新对局。

```bash
python -m venv .venv-mcp
.venv-mcp/Scripts/python -m pip install -r tools/requirements-mcp-test.txt
.venv-mcp/Scripts/python tools/mcp_regression.py
```

验收客户端和 SDK 是外部 Harness 测试工具，不属于 Mod 运行依赖。最终通过标准是：干净订阅副本 ping 正常、来源断言通过、`MCP_VALIDATION ok=true`，并成功经营一天后睡觉。
