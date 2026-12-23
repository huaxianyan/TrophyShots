# 工程细则

`AGENTS.md` 只留硬约束、技术基线与命令，这份放实现细节。改截图、续做、奖杯识别或视频宿主前先读对应小节。

## 截图规则

- 固定摆放：`<录像目录>\screenshots\<名字>.png`，**不读用户 mpv 配置**（2026-12-22 用户定；跟随时会把所有游戏的截图混进同一个目录，同名还会互相覆盖）。名字默认是录像去掉扩展名，配了命名规则时按规则变换；规则为空结果时退回原名。跑 mpv 照旧用 `--no-config`，用户的脚本与滤镜不进来。
- 截图给 mpv 自己做：启动时传 `--screenshot-template=%F` 与 `--screenshot-format=png`，每次截图 `set_property screenshot-directory <绝对目录>` + `screenshot video`，落盘后核对真实文件名；配了命名规则时 mpv 先按原名落盘，程序再用 `File.Move` 改成规则名（覆盖旧同名图）。只有自检覆盖出 `%p` / `%n` 这类运行期占位符时才会退回「目录里最新的写入」。
- `%f` = 带扩展名的文件名，`%F` = 去掉扩展名，`%%` = 字面百分号。**这两个语义是拿真实 mpv 实测的**，别照记忆改。
- 列表的「已完成」用同一份规则算目标路径。

## 截图工具（命名规则、预设槽、分辨率导出）

- 入口：主窗口左侧「截图工具…」弹 `Views/ScreenshotToolsWindow`，ViewModel 是 `ScreenshotToolsViewModel`，规则行为 `NameRuleRowViewModel`。
- 规则语义（对应 RaNamer 三条）：`RemoveTail` 从 1 起算的起始位置到末尾删掉（`keep = position - 1`，位置超过长度不变）；`RemoveChars` 删字符集合里的每一个字符（Value 是字符集合，空格不算空白要保留）；`Replace` 全部字面替换。空的/非法的位置规则不参与且不落盘。
- 规则按录像目录存 `%LOCALAPPDATA%\TrophyShots\naming-rules.json`（目录键忽略大小写）；预设固定 5 个槽、存 `%LOCALAPPDATA%\TrophyShots\naming-presets.json`，跨目录共享；自检用 `--data-dir` 隔离（不传时自检默认用临时目录，不碰用户配置）。
- 「应用到已有截图」只处理 `screenshots` 顶层 PNG，目标已存在则跳过并计数，不覆盖；改名后刷新列表的已完成状态。
- 分辨率导出：预设 PSV `960×544`、PS3 `1920×1080` 与自定义宽高（1到16384）；用 ffmpeg `scale=W:H:flags=lanczos`，输出到 `screenshots\<W>x<H>\`（同名覆盖该子目录旧产物），**不替换截图原图**。为 0 张时不建目录。

## 断点续做与非常帧率

- `.state.json` 记「上次的文件 + 位置」，打开/定位/截图/切换/退出都写；只在记录就是当前文件且位置在片内时才跳回去（`Core/ResumePolicy`），片尾附近不续。
- **别用 `r_frame_rate != avg_frame_rate` 判 VFR**：mkv 里真变帧率文件也会两者都报 60/60（2026-11-10 实测）。现在是采样开头 5 秒的包时间戳（`ffprobe -read_intervals %+5`），排序后看相邻间隔相对中位数的偏离，容差 `max(2.5ms, 25%)` —— 时间基 1/1000 时 1/60 会在 0.016/0.017 跳，容差去掉就会把 CFR 全判成 VFR。
- 判为 VFR 后逐帧按 `1/fps` 秒定位，界面提示「非常帧率：按时间步进」。
- mpv 退出与 IPC 断开都会触发自动重启并回到原位置；退出流程里要压住这个重启（`_shuttingDown` / `_disposing`）。

## 奖杯片段识别

- 判据是**平台固定文案**（`得奖杯`/`トロフィー`/`Trophy`），不按游戏做模板；角落裁剪右上角 `x≥48%W, y≤20%H`。中文不能匹配整词：OCR 会把「奖」认成异体 奬/奨/浆，「杯」认成 盂/否/歪，还会漏掉中间一个字，所以找「得 + 奖类（可缺）+ 杯类」骨架，缺奖字的 `得杯` 只在紧跟在 `獲/赢/贏/獵/猎` 后面才算；`赢` 本身也会认成 贏/羸/嬴，所以判据不含它。日文/英文按 `トロフィー` / `Trophy` 子串。用 Windows 自带 `Windows.Media.Ocr`，引擎按 `zh-Hans-CN → ja → en-US` 顺序试、命中即停；已覆盖中文（影之刃0、恶魔城、共鸣、秋之回忆）、日文（FF14），以及带玩家 ID 与带成就名的两种横幅布局。
- 先扫片尾 30 秒关键帧（0.5s）+ 最后 10 秒 2fps 逐帧（1.3s，堵住结尾落在最后一个 GOP 里的漏洞），命中即收；没命中才全片关键帧粗扫（开 `-hwaccel auto`）→ 命中点 ±5s 按 5fps 精定位；两级都没命中才退到片尾 60 秒 2fps 兜底。GPU 只用在关键帧粗扫（93 帧 7.8s → 3.5s），逐帧抽样开硬解码反而更慢（每帧要回读显存）；mpv 播放侧固定 `--hwdec=auto-safe`，实测 `d3d11va`、丢帧 0。取帧时间用 ffmpeg `showinfo` 的 `pts_time`（`-v info` + 带 seek 时加 `-copyts`），**不要**用关键帧序号对齐 ffprobe 时间表，会错位。
- 切段：标题由 `Normalize` 去空格/标点后取「得奖杯」之前，**保留拉丁字符**（纯英文奖杯名不能变空）；`SameTrophy` 用归一化编辑相似度 ≥0.72（两帧都空才算同一枚，只有一边空不算；字符集 Jaccard 会被公共前缀 NextRelation 抬虚高）；命中按 `gap ≤1.0s 且 SameTrophy` 成组 → `<1.5s` 的短组只在距邻组 `≤0.6s` 时才并入（滑入/滑出的半截文字），离得远的是另一枚奖杯的稀疏关键帧命中，不并 → `MergeDuplicates` 时间重叠或同标题且间隔 ≤1s → **`KeepLastTrophy` 只保留最后一段**（用户 2026-11-10 定：多条也只跳最后那个；2026-12-22 去掉「间隔 ≤1.5s 的前段并进来」的回并——连跳时会把起点拖到第一枚之前）。
- 缓存 `%LOCALAPPDATA%\TrophyShots\trophies.json`，键 = 路径 + 大小 + 修改时间，带 `DetectorVersion`（改算法就升号，旧缓存自动失效）。**不写录像目录。**
- 性能：5 分钟 141 Mbps 素材 ≈3 秒/条；`恶魔城` 27 条 48 秒、`影之刃0` 36 条 1 分 49 秒，均 100% 识别。

### 视觉兜底（顶部横条小模型）

- 目的：OCR 全空时补一层不依赖文案/语言的判断，覆盖 PS3/PSV/老 PS4（左上黑条、白框小条等样式）与后续平台。**OCR 有结果就不跑视觉**。
- 输入：每帧顶部 25% 横条 `crop=iw:ih*0.25:0:0,scale=960:136:flags=bilinear`，RGB 按 ImageNet mean/std 归一化；MobileNetV3-small（1.52M 参数）二分类，sigmoid ≥ 0.75 记命中。模型 `src/TrophyShots.Player/Models/trophy_visual.onnx`（6.09MB，内嵌资源 `TrophyShots.Player.trophy_visual.onnx`），`Microsoft.ML.OnnxRuntime` 1.22.0，CPU 单张约 2.3 ms。
- 流程：`DetectVisualAsync`（公开的纯视觉入口）→ 全片关键帧粗扫 → 没命中再片尾 60 秒 2fps → 最后一个候选 ±5 秒 5fps 精定位 → `BuildVisualSegments`（相邻命中 ≤1 秒合成段）→ `KeepLastTrophy`。`IsSupported` 现在是 OCR 语言包或视觉模型任一可用。
- 数据：正 = 截图顶条与 MO6/MO7 录像奖杯段；负 = 同图底条、录像随机帧、跨游戏视频负帧（用上一版模型过滤掉置信度 ≥0.3 的窗口）、近黑合成，以及从 MO6/MO7 全片 4 秒关键帧里挖出的菜单/场景硬负样本（要求新旧模型均 <0.9 且至少一个 ≥0.25，排除真横幅——多枚奖杯的中段横幅置信度约 1.0 不能丢进负样本；按视频归入训练/验证，训练 176 帧 ×4、验证 27 帧不参与训练）；截图/录像只读（`\\Siren\奖杯`、`\\Siren\video\*` 与 `E:\Video`），各目录下的 `Source` 不用于训练。MO6 的 61 条与 MO7 的 35 条按视频切分验证集（MO6 留 10、MO7 留 7），训练时 MO6 整组 ×2、MO7 ×3。`MONSTER OF THE DEEP` 是 960×720 的 PSVR 居中图标、顶部无横幅，从数据剔除。
- 验证：2026-12-22 用 MO6 61 条（2560×1440）重训 v4；2026-12-23 加入 MO7 PSV 35 条（本机 `E:\Video\MO7 PSV`）重训 v5（10154 张训练样本，4 轮 + 低学习率微调 + 硬负样本微调）。纯视觉实跑发现 MO7 开局 Option 菜单误报 12 秒，挖硬负样本重训后消失；v5 留出验证：MO6 10 条召回 100%（73/73）、1 帧误报（`CLEAR LIST` 菜单 0.980），MO7 7 条召回 100%（40/40）、0 误报（含 27 帧菜单硬负例共 70 负帧最高分 0.600），822 项截图 100%（负帧最高 0.179），120 帧视频负样本 0 误报（最高 0.659），恶魔城未见视频 100%、0 误报；ONNX 与 PyTorch logit 最大差 0.000065。换样式要补样片重训；蓝色菜单标题（CLEAR LIST / ALBUM）容易误报，需要补菜单负样本。
- 缓存：加视觉兜底时 `DetectorVersion` 16 → 17，MO6 重训后 17 → 18，2026-12-22 修连跳切段后 18 → 19，加入 MO7 重训 v5 后 19 → 20。

## 目录选择

- 默认用系统文件夹对话框。`--picker builtin` 切到自带的 Avalonia 选择器（`Views/DirectoryPickerWindow`）。
- 本机 MacType 的 GDI hook 会让系统文件夹对话框把进程崩在 `gdi32full.dll`（BEX64 / `c0000409`）。判断方式是看进程里有没有 `MacType64.dll`，但**注入是随对话框一起进来的，点按钮前查不到**，所以不能拿它做预判；只能靠 MacType 的排除列表或 `--picker builtin`。

## 已踩过的坑

- **Avalonia 的 `NativeControlHost` 要求 `app.manifest` 里有 `<compatibility>` 的 `supportedOS`**，否则创建子窗口时直接抛异常。DPI 声明也写在同一份清单里。
- `NativeControlHost.CreateNativeControlCore` 的 parent 是 Avalonia 自己的 wrapper 窗口；宿主子窗口的尺寸要乘 `TopLevel.RenderScaling` 换算成设备像素，否则高缩放下视频只占一角。
- **点视频区会丢按键**：mpv 的嵌入窗口是 disabled + `WS_EX_NOACTIVATE`，焦点落进我们的宿主窗口。`VideoHostWindow` 在 `WM_SETFOCUS` 里把焦点弹回 `GetAncestor(GA_ROOT)`。
- **交给 mpv 的路径必须绝对**：mpv 的工作目录是它自己所在目录，相对路径会写到 mpv 目录下并失败。
- **连发 `frame-back-step` 会丢请求**（10 条只退 1 帧）。每步等 `time-pos` 真的变了再发；批量回退将来若要提速，用一次精确 seek 代替循环。
- **首帧之前 `width` / `estimated-frame-number` 是 `unavailable`**（读到就是 null），读取前先等首帧。另外 `estimated-frame-number` 是时间推算的估算值，判断「是不是同一帧」要用 mpv 截图哈希比对。
- 判「画面真的画出来了」用 `PrintWindow(PW_RENDERFULLCONTENT)`；GDI 抓屏读不到 D3D 内容。真实夜间素材非黑比例只有几个百分点，阈值按 0.5% 量级取。
- **Avalonia 的 `NativeControlHost` 在可见性/布局变化时会重建宿主窗口**，mpv 会继续往已销毁的旧窗口画，表现为「有声音没画面」。必须在重建时把播放器重挂到新句柄；排查时把 mpv 的 `warn`/`error` 日志经 `request_log_messages` 转发进应用日志。
- 列表缩略图用 ffmpeg 在片头 10% 截一帧、176 宽、缓存到 `%LOCALAPPDATA%\TrophyShots\thumbnails`（键含大小与修改时间），并发 3。
- `.NET 10` 的 `dotnet new sln` 生成 `TrophyShots.slnx`，后续命令都用这个名字。

## 自检模式

实现：`src/TrophyShots.App/Services/SelfTestRunner.cs`。

`basic`（列表/缩略图/步进/截图/汇总/键盘/焦点）、`empty`（空状态不是黑屏）、`playback`（播放中画面与丢帧）、`trophies`（奖杯识别与跳转）、`tools`（命名规则套用与批量改名、预设槽保存载入、分辨率导出与工具窗口展示）、`resume-a` + `resume-b`（续做两段）、`vfr`、`broken`、`restart`、`probe`（真实素材只读）、`hold`。

调用方式与素材生成命令见 `AGENTS.md` 的「常用命令」。
