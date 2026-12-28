# SVN 属性对比验证

在本地空仓库中添加一份合成的 Excel，不提交。文件具有两项属性，svn:mime-type 的值为 application/octet-stream，svn:needs-lock 的值为星号。使用 TortoiseSVN 1.14.9 的 diff 命令打开文件。

| 观察项 | 结果 |
|---|---|
| 外部工具调用 | 两份属性差异和一份 Excel 正文请求。未启动 TortoiseMerge |
| 稳定后 | 一个 Differ 进程，一个文件标签，属性数量为 2，Excel 正文有 27 处差异 |
| 输入 | 比较前后文件内容一致，本地仓库版本仍为 0 |
| WPF 面板 | 默认收起，展开后支持只读选择和复制，切换标签互不影响 |
| 显示条件 | 1500×860 与 720×620，浅深色，窄窗下额外检查 150% 阅读缩放 |

开发机本地的项目归档按日期和用途命名。2026-12-28-svn-properties 下的 before.jpg 是旧版桌面截图，screens 是同一样例在新版 WPF 窗口的离屏渲染，svn-test.json 和 installed-result.json 分别记录进程及安装检查。这些本机材料不随源码和安装包分发。

本次通过 TortoiseSVN 差异命令验证，未模拟提交窗口鼠标双击。没有复测 Windows 10、干净系统安装、混合显示器或不同系统 DPI。
