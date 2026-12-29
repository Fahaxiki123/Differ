# 当前项目状态

更新日期：2026-12-29。下方历史记录保留各自版本及当时的验证范围。

## Differ 0.23.2 正式版（2026-12-29）

[Windows x64 安装包](https://github.com/Fahaxiki123/Differ/releases/download/v0.23.2/Differ-0.23.2-win-x64-Setup.exe) · [校验值](https://github.com/Fahaxiki123/Differ/releases/download/v0.23.2/Differ-0.23.2-win-x64-Setup.exe.sha256) · [发布说明](https://github.com/Fahaxiki123/Differ/releases/tag/v0.23.2) · [源码标签](https://github.com/Fahaxiki123/Differ/tree/v0.23.2)

- 三方合并重新显示共同基础时，恢复因窗格变宽被归零的水平偏移。用户主动改变位置时保留新位置。冲突选择、结果编辑和保存规则不变。
- 退出时独立处理尚未清理的会话快照，避免线程池繁忙时迟迟未开始清理，仍保留原等待上限。
- 相比 0.23.1 新增 7 项自动回归，覆盖隐藏和恢复基础栏、窄窗输入、减少动态效果及文件占用时的快照清理。
- 本机和云端均使用 [完整桌面验证](BUILDING.md#完整桌面验证)。原位升级保留现有 TortoiseSVN 绑定和个人设置。

## Differ 0.23.1 正式版（2026-12-29）

[Windows x64 安装包](https://github.com/Fahaxiki123/Differ/releases/download/v0.23.1/Differ-0.23.1-win-x64-Setup.exe) · [校验值](https://github.com/Fahaxiki123/Differ/releases/download/v0.23.1/Differ-0.23.1-win-x64-Setup.exe.sha256) · [发布说明](https://github.com/Fahaxiki123/Differ/releases/tag/v0.23.1) · [源码标签](https://github.com/Fahaxiki123/Differ/tree/v0.23.1)

- 默认 CSV、Word 表格及二进制的大序列对齐使用双侧唯一锚点的最长递增子序列，配对后复核相等项。Excel 及配置有效关键列的 CSV 把调序汇总为结构事件，仅标出移出稳定序列的记录。
- 增加整本工作簿读取预算、快照预检与复制取消，二进制行延迟格式化，释放已取消任务的令牌登记。升级安装前复核 SHA-256，保留用户确认与原地升级机制。暂不签名。
- 新增 Windows 自动验证及 NuGet 锁文件，依赖审计与构建步骤见 [构建说明](BUILDING.md)。原位升级默认保留现有 SVN 绑定和个人设置。

本地 Release 构建、格式检查和工作区清理均通过。11 个测试项目合计 864 项通过，0 失败、0 跳过，包含桌面窗口和截图专项。与 0.23.0 归档比较新增 54 项，原有项目用例保留。另有 37 项维护脚本检查通过。前几轮出现过切表耗时超限、换色和隐藏标签恢复后撤销的间歇失败。保留原门槛，修正了编辑器换色时语法着色的准备时机，并验证页面及滚动状态就绪后再测交互。未验证全新系统安装、卸载及多显示器系统 DPI 切换。

## Differ 0.23.0（2026-12-28）

[Windows x64 安装包](https://github.com/Fahaxiki123/Differ/releases/download/v0.23.0/Differ-0.23.0-win-x64-Setup.exe) · [校验值](https://github.com/Fahaxiki123/Differ/releases/download/v0.23.0/Differ-0.23.0-win-x64-Setup.exe.sha256) · [版本说明](https://github.com/Fahaxiki123/Differ/releases/tag/v0.23.0) · [源码标签](https://github.com/Fahaxiki123/Differ/tree/v0.23.0)

- SVN 文件和属性差异共用一个文件标签。点击右下角的“SVN 属性”查看两侧值。没有正文或无法核实归属时提供独立只读查看。升级后需要显式绑定属性差异，见[安装与恢复说明](INSTALLATION.md)和开发规范第 9.8 节。
- 原位升级验证覆盖配置备份从第 2 版迁移到第 3 版，保留现有合并工具。使用 TortoiseSVN 1.14.9 的 diff 命令比较未提交的新增 Excel 样例，两条属性与 27 处正文差异在同一个文件标签内显示，未启动 TortoiseMerge。
- [运行验证记录](SVN-PROPERTIES-0.23.0.md)列出了合成测试数据、图像和日志的本地归档位置以及验证范围。上次运行中有 WebView2 换色及编辑器视图保持测试间歇失败，独立复测通过。完整发布验证见版本说明。

## 0.22.1 发布记录

- **0.22.1** 于 2026-12-21 发布。[Windows x64 安装包](https://github.com/Fahaxiki123/Differ/releases/download/v0.22.1/Differ-0.22.1-win-x64-Setup.exe) · [SHA-256](https://github.com/Fahaxiki123/Differ/releases/download/v0.22.1/Differ-0.22.1-win-x64-Setup.exe.sha256) · [版本说明](https://github.com/Fahaxiki123/Differ/releases/tag/v0.22.1) · [对应源码](https://github.com/Fahaxiki123/Differ/tree/v0.22.1)。
- 默认分支 `main` 与开发分支 `codex/ui-system-phase1` 同步包含 0.22.1 全部改动；复现发布包请检出 `v0.22.1`。
- 0.22.1 修复 Word 表格右栏误用 BASE 内容的问题。首次加载和复用时，文字、高亮、背景与提示按左右栏分别刷新。新增 6 条回归测试，覆盖浅深主题、增删空位、侧别切换和行复用。
- 历史稳定版 0.22.0（2026-12-07）记录：大 Word / 大 Excel 解析与上下拖动性能优化、Word 语义空白/标题兼容去噪、Excel 空白残留单元格与空白列误报修复、全部双栏视图统一 16 DIP 差异导航轨、`WindowChrome` 最大化四边溢出修复，以及基于公开 GitHub Releases（含 SHA-256 校验与 NSIS 原生 `/WAITPID` & `/RELAUNCH` 原地静默升级）的软件内检查更新能力。工作区 Release 非 WebView2 全量测试 703/703 通过、0 失败；10 组依赖 WebView2 宿主环境的测试类未在自动化沙箱内运行。
- 历史稳定版 0.21.20（2026-11-19）记录：Word 选字或显示首行／悬挂缩进段落时，普通字随亮暗主题换色；红绿差异词仍使用各自的颜色，保留原换色动画。三条回归用例在修复前均失败、修复后均通过。工作区 Release 全量复跑 716 通过、0 失败、2 条前台专项未启用。
- 本机从 0.21.19 原地升级到 0.21.20 后，安装目录、TortoiseSVN 绑定与偏好不变。用户已从 SVN 入口打开 Word 差异，确认选字、亮暗切换正常。安装包固定输出在 `artifacts/installers/Differ-Setup.exe`；本机升级核验和界面对照记录在 `D:\项目归档\Differ\2026-11-19-word-foreground`。

- 日常 SVN 使用本机现有安装。当前仓库的分支同步只更新源码，安装与 Diff/Merge 绑定独立保留。
- 证据：UI 修复为 `D:\项目归档\Differ\2026-11-13-caption-finish`，安装包发布为 `D:\项目归档\Differ\2026-11-13-release-0.21.18`。历史整理材料在 `D:\项目归档\Differ\2026-11-12-consolidation`，精确查找/另存记录在 `2026-11-12-find-save`；旧样板源码和历史安装包保留，不从历史启动器运行。

## 0.21.19 Preview 发布范围（历史记录）

0.21.19 将 680 ms 主题过渡扩展至 Word、Excel/CSV、原生只读文本、十六进制及三方合并视图。该版本 Release 记录为 713 项自动回归通过、0 失败、2 跳过；安装包核验覆盖 593 个运行文件。当时未覆盖 Windows 10、干净机、完整安装升级卸载、混合 DPI 和长期稳定性。实机记录见 `D:\项目归档\Differ\2026-11-16-all-views-theme\GUI-VALIDATION.md`，Excel 滑块回归记录见 `D:\项目归档\Differ\2026-11-16-excel-theme`。

## 0.21.18 UI 基线与后续边界（历史记录）

公共标题栏文件标签、独立工具栏、文本编辑操作栏、Excel 紧凑对照栏、双侧拖动绘制、16 DIP 导航轨和主题雾光已在主工程实现。当前不是空壳，但也未完成全部页面的视觉迁移和用户验收。

核查前存在三处版本断层：Git HEAD 停在 0.21.0 对应的 `2a684c02`；工作区代码已到 0.21.16；最新可运行预览和 QA 记录只到 0.21.15。开始核查时有 64 个已跟踪文件修改及 11 个未跟踪新文件。核查当时保留这些修改并保存恢复补丁和未跟踪文件副本，没有重置或覆盖。完成0.21.18验证及用户初步试用后，按用户授权将累积改动提交到GitHub开发分支。

当前能力与后续边界：

| 项目 | 当前情况 | 下一步 |
|---|---|---|
| 主题切换与窗口按钮 | 全宽WPF底板、完整捕获/取消手势、编辑器就绪门禁和安全替换已完成；713项回归及本机前台双向主题、按钮、贴靠、系统菜单和未保存关闭保护通过 | 固定开发版已更新；跨渲染器仍有小幅相位差和中途短时低对比，边界见[本轮记录](UI-0.21.18.md) |
| 精确查找定位 | 0.21.17 已合回；6项真实WebView2专项通过；前台已核对BASE独有命中、长行、重复Enter、Shift+Enter、输入焦点和仅差异过滤 | 保留每逻辑行一次的原计数规则；查找改后截图已记录 |
| 另存后的目标提示 | 0.21.17 已合回；前台另存、再次保存、F5来源恢复和720窄窗已通过，输入与结果哈希已核对；本轮关闭取消/保存保护、真实150%阅读缩放和长行查找亦已通过 | 保持现有来源与保存安全边界；其他系统环境单独验收 |
| 默认依赖审计 | 既有传递依赖的NU1902/NU1903在TreatWarningsAsErrors下阻断冷构建 | 本轮仅在验证进程保留审计并按警告处理，未改变依赖版本或工程设置 |
| 语法色渐变 | 0.21.18改用稳定token类的颜色桥；3项真实WebView2专项、最终全量及前台自然播放通过，旧色残留消除 | 已交付固定开发版；保留既定连续反相过程中短时低对比的说明 |
| 其他页面视觉迁移 | Word、三方合并、启动/规则/导出等未全部迁移；Excel 后续已有样板 | 用户认可核心样板后，按页面继续，不按旧 PHASE1 状态表一概认定未做 |
| 启动页细节 | 本次实机看到安装按钮文字对比不足；程序路径提示仍拼接 Differ.App.exe，与隔离预览文件名不同 | 随启动页迁移修正样式和显示路径；底层注册表存储已有预览写保护，本次未执行安装绑定 |
| 大表交互性能 | 历史记录首次访问工作表约 560–592 ms，拖动结束接回原生网格仍有延迟 | 保留原测量边界复测，不将首帧约 16 ms 宣称为持续 60 FPS |
| 完整实机验收 | 高系统 DPI、Windows 10、干净机、中文 IME、长期稳定性等仍有未验证项 | 按条件分别补测；应用内字号缩放不代替系统 DPI |

旧样板独有源码保存在 `history\Differ-installed-UIReview\recovered`，其中 `Differ.App.ViewModels\DiffWindowViewModel.cs` 和 `Editor\editor.js` 是上述查找及目标提示的参考。不要用反编译旧工程整体覆盖主仓库。

## 0.21.18 验证与交付记录（历史）

安装包发布已完成：正式 Release 构建和格式通过，本轮常规回归 711 通过、0 失败、2 项显式前台/取证测试未启用；不是 713 项全部运行。非执行校验覆盖 598 个归档条目和 592 个运行文件，文件大小/SHA-256、源码身份与离线依赖通过。正式程序只执行只读 `--integration-status` 并返回预期未绑定状态；未运行安装器或卸载程序。远端 Preview 为 Draft=false，四件附件验证通过。发布后 `final-protection.json` 确认现用安装全部 592 个文件、全局及高级绑定、卸载项和开发预览未变；清理 23 个目标后 Check 为 Clean=true、Targets=0、Unclassified=0。详见 [安装包发布记录](RELEASE-0.21.18.md)。

0.21.18 最终源码的 `verification-accepted` 已完成：11份TRX共713/713通过、0失败、0跳过（App345项），build/format/Apply/Check均退出0；覆盖最新浏览器调色板与语法色桥。更新脚本18项隔离回归也已通过。720×620、1500×860双向主题，真实150%阅读缩放、长行查找和窗口行为已前台复核。固定入口已更新0.21.18，`preview-update-accepted\preview-state.json`为Finalized，旧0.21.17/0.21.16运行副本及next均不存在。发布后再次清理22个构建输出目标（约206.66 MiB），最终Check为Clean=true、Targets=0、Unclassified=0。完整证据见 [交付记录](UI-0.21.18.md)。此前710项阶段结果保留为历史，不与最终数字混用。

2026-11-13，用户手动删除了本轮证据下的 `clock-calibration\webview-profile` 和 `%LocalAppData%\Differ.UIPhase1\Profiles\E39204975617D8F5B6FF863B`。代理随后确认两路径均不存在，唯一0.21.18开发预览的完整文件清单与源码身份一致，现用0.17.1 SVN安装主程序校验值和Diff/Merge绑定未变；证据为 `manual-cache-cleanup-confirmation.json`。再次Apply/Check均Clean=true、Targets=0、Unclassified=0，见 `manual-cache-workspace-apply.json`、`manual-cache-workspace-check.json`。此前自动删除曾被审批以 `blocked by policy` 拒绝，`cleanup-remaining.json` 和重试记录仅保留当时失败事实，不再代表当前残留。

## 0.21.17 验证（历史）

690/690自动测试通过、0跳过，来自11份TRX。新增测试文件规范化CRLF后全量格式复核通过；测试后没有改生产代码。构建使用仅本次进程的 `WarningsNotAsErrors=NU1902;NU1903`，保留既有依赖审计告警，不能称为默认无告警构建。证据：`D:\项目归档\Differ\2026-11-12-find-save`，详情见 [0.21.17](UI-0.21.17.md)。

前台曾因用户Esc和输入接口拒绝访问中断；用户恢复普通桌面后，查找、另存、再次保存、F5来源恢复与720窄窗已续测。中断时的记录保留，不再将桌面中断描述为当前阻塞。0.21.17预览及0.21.16回退副本已在0.21.18最终验收后按安全发布流程清理。

## 前次目录整理验证（0.21.16）

首次 Release 构建通过，678 项测试中 677 通过、1 失败。失败测试把手动 200 ms 帧与真实墙钟混用，反向切换时的额外计时让颜色容差偶发超限。只修正 `ThemeRuntimeTests.ReversingAnAnimatedThemeStartsFromItsVisibleColor`：使用生产窗口相同的 `PrepareToggle` 与外部帧驱动，比较完整颜色严格相等，保留过期帧保护断言。生产 UI 代码未改。

最终 Release 构建为 0 警告、0 错误；**678/678 测试通过、0 跳过**；格式检查及清理 Apply/Check 均通过。初次失败记录与最终通过记录分别保留在归档的 `verification` 和 `verification-final`，不能用后者抹去前者。

已从当前源码重新发布唯一 0.21.16 隔离开发预览，随包 editor.js 与当前源码 SHA-256 一致。前台启动检查实际执行了“比较两个文件”选入合成样例、显示双栏、F8 定位到 1/1、点击工具栏换为深色以及正常关闭。画面见归档 `smoke-light.png`、`smoke-dark.png`。本次未重新完成编辑保存、Office、多标签、长内容、窄窗、缩放、系统 DPI 或动画逐帧连续性整套视觉验收；没有把工程测试或这次启动检查当作用户验收通过。

## 整理边界与恢复

9 个 `D:\Differ-*` 根目录及安装目录内旧 `UIReview` 的有价值材料统一归档。历史版本安装 EXE、校验值、说明、打包输入、截图、日志、样例和独有源码保留。只清除已分类的运行副本、干净发布构建副本和真实 C# 项目下的 bin/obj。

TitleTabs 材料中的 `node_modules` 为指向 WindowsApps 的目录联接，只移除联接本身，不进入或修改目标。所有保留文件按迁移前后 SHA-256 核验。清单为 `operations.json`、`preserved-files-sha256.csv` 和 `consolidation-summary.json`。

整理已完成：D 盘根目录的相关文件夹由 11 个收敛为 `Diff` 和现用安装 `Differ` 两个。旧产物清理 **4,811,776,372 字节（约 4.48 GiB）**；归档 **9,881 个文件，约 1.02 GiB**，全部迁移前后哈希一致。另重新生成一份约 0.20 GiB 的当前预览；移动归档本身不计为释放空间。工程验证与发布产生的 bin/obj 已再次清理，最终 Check 为 Clean=true、Targets=0、Unclassified=0，见归档 `final-clean-check.json`。558 个已跟踪源码/测试文件与 11 个原未跟踪文件的清理前后哈希一致；安装本体及 Diff/Merge 绑定不变，本次 Differ/testhost 进程无残留，见 `final-integrity.json`。

`source-recovery` 保存整理前的 Git 基线提交、二进制差异补丁、未跟踪源码及集成配置读数。整理完成时，改动保留在当时的 `D:\Diff`。恢复资料仅供故障恢复。
