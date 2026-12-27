# 激情工作 · 脏话成就系统（Swear Achievement Tracker）

一款运行在 Windows 10/11 本地的打工人情绪统计与仿 Steam 成就解锁工具：后台托盘常驻、零外部依赖、隐私优先，在任意日常聊天/办公/开发窗口中打字吐槽都能实时计入并弹出不抢焦点的 Steam 风格成就横幅。

---

## 核心特性

- **Windows 全局后台捕获（Raw Input + MTA UIA 延迟补读 + 拼音/谐音兜底）**
  - 默认监听全部普通桌面应用（支持在设置中一键切换为「仅白名单模式」并可从最近应用中一键添加）。
  - 针对微信 / Electron / Chromium 等 UIA 不可读或回车清空输入框的场景，支持空格/数字选词即时软刷新（`<20ms`）与回车竞态兜底，同时严格防重算。
  - 内置中英文分级词库（Lv.1 轻度 / Lv.2 中度 / Lv.3 核弹）及 70+ 高频谐音、输入法误出字、英文变体与防误判白名单。
- **仿 Steam 暗色悬浮窗 + 内存合成解锁音效**
  - 原生 Win32 `WS_EX_NOACTIVATE` 右下角堆叠浮窗，弹窗绝不抢占当前输入焦点。
  - 纯 C# 内存合成 44.1kHz PCM 仿 Steam 4 音和弦音效，无任何外部音频文件依赖。
- **19 项成就 + 实时数据统计面板**
  - 覆盖破冰、双语、连击/时段、直白问候四大类共 19 项成就，支持「毒舌嘲讽 / 温柔反讽」台词风格切换与逐条自定义评语。
  - 提供今日/累计/激情值/段位 KPI、等级与中英分布、高频 TOP 10、24 小时情绪火力柱状图与 Lv.3 双语大满贯清单。
  - 基于本地 HTTP/1.1 + SSE（`127.0.0.1:18427`）毫秒级实时推送。
- **隐私与安全设计**
  - **100% 本地运行**：无任何云端上传，数据原子落盘于 `%LOCALAPPDATA%\SwearAchievementTracker\state.json`。
  - **默认隐私模式**：仅记录命中的词汇本身，不保存完整聊天或文档句子。
  - **永久安全硬拦截**：终端/Shell（`cmd`、`powershell`、`wt`、`ssh` 等）、密码管理器（`1Password`、`Bitwarden`、`KeePassXC` 等）、密码输入框（`IsPassword`）与本面板本身永久硬拦截，绝不捕获。
  - **本地会话鉴权**：仅监听 `127.0.0.1`，每次启动生成随机 CSPRNG 令牌并校验 `Host` / `Origin` / `X-Auth-Token`。

---

## 快速开始

### 方式一：直接运行（推荐）
1. 下载或克隆本仓库后，直接双击根目录的 `SwearTrackerHelper.exe`（无需管理员权限，无需安装 Node.js 或 Visual Studio）。
2. 双击右下角系统托盘图标，或在浏览器访问 `http://127.0.0.1:18427/` 打开实时控制台。
3. 切到微信、浏览器、文档或聊天窗口正常打字吐槽即可自动捕获并解锁成就。

### 方式二：从源码一键编译
使用 Windows 系统自带的 `.NET Framework 4.x` 编译器（`csc.exe`）：
```bat
helper\build-helper.bat
```

### 运行自动化测试
```bat
core\run-tests.bat
helper\run-helper-tests.bat
```

---

## 默认全局热键（可在面板中自定义并检测冲突）

| 功能 | 默认热键 |
| --- | --- |
| 暂停 / 恢复全局监听 | `Ctrl+Alt+P` |
| 打开本地 Web 控制台 | `Ctrl+Alt+O` |
| 触发测试弹窗（可选） | 默认未启用，可自行录制 |

---

## 目录结构

```text
swear-achievement-tracker/
├─ SwearTrackerHelper.exe    # Windows 托盘主程序（x64 .NET 4.x）
├─ index.html                # 本地 Web 控制台页面
├─ app.js                    # 前端 API / SSE 实时交互逻辑
├─ style.css                 # Steam 风格暗色主题样式
├─ sw.js / manifest.json / icon.svg
├─ core/                     # 纯 C# 匹配引擎、拼音兜底、19 项成就与规则库
│  ├─ rules.json
│  ├─ Models.cs / SwearMatcher.cs / PinyinMatcher.cs / AchievementEngine.cs
│  └─ CoreTests.cs / run-tests.bat
├─ helper/                   # Windows 托盘主程序、Raw/UIA 捕获、HTTP/SSE、浮窗与音效
│  ├─ Program.cs / HelperAppContext.cs / InputMonitor.cs / LocalHttpServer.cs
│  ├─ StateStore.cs / SteamToastForm.cs / SoundSynthesizer.cs / NativeMethods.cs
│  └─ HelperTests.cs / build-helper.bat / run-helper-tests.bat
└─ probe/                    # 阶段 1 只读 UIA / Raw Input 延迟探测工具
   └─ UiaProbe.cs / build-probe.bat
```

## License

MIT
