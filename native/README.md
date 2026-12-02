# Leaf · Windows 原生 PDF 书库

当前版本 0.3.9。WinUI 3 通过 WebView2 承载与扩展共用的界面；PDFium 负责桌面渲染与批注，SQLite 保存书库。支持 GitHub Release / npm 安装，保留 `dotnet tool` 本地包。旧书库路径不变，文件不搬家。

新建书库默认使用共享 Notes：桌面与已登记扩展连接同一后台，逐条共享 Bookmarks、标签、书架、阅读位置和批注。批注默认自动入库、自动写回 PDF；已有书库保留原模式，按下方维护步骤升级。独立浏览器书库仍可使用。WebView2 使用 Windows 的 Evergreen Runtime。

## 开始使用

推荐使用[主说明中的 GitHub / npm 安装方式](../README.md#安装桌面版和扩展)，无需 .NET SDK。下面是保留的本地 .NET 工具安装方式：支持 Windows 10/11 x64，需要先安装 .NET 10 SDK。当前提供本地 NuGet 包，尚未发布到 NuGet.org。在项目根目录运行：

```powershell
dotnet tool install --global Leaf.Reader --version 0.3.9 --configfile ./release/tools/NuGet.Config
leaf
```

`release/tools` 中的配置只使用同目录下的本地包。把整个目录分享给另一台电脑后，在该目录运行安装命令，将 `--configfile` 改成 `./NuGet.Config` 即可。

1. 输入 `leaf` 打开原生窗口。首次安装后如果找不到命令，请重新打开终端；Windows 的「运行」也可输入 `leaf`。工具管理器负责安装目录和依赖，无需 MSI 或手动整理 DLL，也不会自动添加开始菜单快捷方式或接管 PDF 默认打开方式。
2. 在 All documents 搜索文件名、路径或标签，点击书名阅读；Open PDF 选择文件，也支持命令行直接传入 PDF 路径。
3. Settings 中设置全盘、纳入及排除的文件夹。首次点击 Enable fast indexing 申请 Windows 权限，启用后用 Refresh index 手动刷新。未授权时仍可使用已有书库和直接打开 PDF，不回退到目录扫描。
4. 书名下方直接增减标签；点击书架名移动或添加到多个书架。Filter 按标签、书架、阅读状态组合筛选。所有归类操作保留原文件位置。
5. 阅读工具共用一行，目录及正文搜索从 More 中打开。共享 Notes 自动保存，Saving… 表示正在入库，Saving PDF… 表示正在写回，Saved 才表示当前内容已写入 PDF。Saved in Leaf 表示仍有内容仅保存在书库；可查看原因或用 Save copy 导出。旧模式保留手动原件保存。
6. 侧栏 Find duplicates 直接比较实际 PDF 内容，并批量建议保留位置和较短文件名。可统一调整文件夹及命名规则，也可单独改名或保留更多副本；单独调整不会被批量规则覆盖。带笔记、书签、草稿或阅读数据的副本会保留，多份都有阅读数据时先留待处理。Review 确认所有保留、改名及回收路径后，再 Move to Recycle Bin；重名文件不会被覆盖。云端占位文件和链接文件会跳过。删除同步目录中的副本也会同步到其他设备，阅读数据不会合并到另一份副本。

7. Folders 中右键或点击文件夹的“…”选择 Ignore folder；单本 PDF 的“…”中可选 Ignore PDF。Ignored 可恢复整个文件夹或单独一本，原文件、标签和阅读进度不变。Ignore folder 只作用于当时书库中该文件夹及子文件夹的 PDF，之后新增的仍会出现并标 New。Folders 只保留共同祖先、分叉和直接含 PDF 的目录，连续的中间路径合并显示。
8. 启用快速索引后，Leaf 运行期间约每 3 秒检查新增 PDF。首次索引与已有书库不全部标新；后续新增条目显示 New，打开后清除，也可在 New 页面选择 Mark all as seen。这不会把文档标为已读。

0.2.0 已移除目录扫描、Windows Search 补扫和文件夹监听触发的重扫。阅读器保持普通权限；独立索引进程只读 MFT／USN 元数据，随阅读器退出，不安装常驻服务、不创建或修改 USN 日志。每次应用会话需要一次 Windows 授权；未授权时已有书库和直接打开 PDF 仍可使用。

元数据索引保存在书库目录的 `index` 子目录。USN 日志连续时只读取新增记录；日志重置或旧记录已被覆盖时，重新读取 MFT。非 NTFS 磁盘或日志不可用时明确报错，不回退到目录遍历。新找到的 PDF 大小暂显示「—」，打开时再读取完整文件信息；建立索引不会下载 PDF 内容。调整索引范围不会删除先前找到的图书。

## 桌面专属功能

桌面版和扩展版共用阅读与书库界面。快速索引和去重回收由 Windows 桌面宿主提供，仅在桌面版显示；扩展版保留自己的 PDF 自动打开设置。旧版 WinUI 书库与阅读页面已移除，WinUI 窗口宿主及 PDFium 保留。

| 快捷键 | 操作 |
|---|---|
| Ctrl+O | 打开 PDF |
| Ctrl+K | 返回书库并聚焦搜索 |
| Ctrl+B | 展开或收起书库侧栏 |
| H / U / P / N | 高亮 / 下划线 / 画笔 / 便笺 |
| V / Esc | 阅读与选择文字 |
| Ctrl+C | 复制选中文字 |
| Ctrl+S / Ctrl+Shift+S | 保存或导出副本（共享 Notes 自动保存） |
| Ctrl+Z / Ctrl+Shift+Z | 撤销 / 重做 |
| Ctrl+F | 正文搜索 |

## 在 BOOX 上继续阅读

将需要跨设备阅读的 PDF 放在你已经使用的同步目录中，例如 OneDrive。在电脑保存批注，等待同步完成后，在 BOOX 的 NeoReader 打开同一份最新版 PDF。回到电脑前，也需确保 BOOX 已把嵌入批注的 PDF 保存并同步回来；必要时在 BOOX 使用「嵌入批注」或导出带批注 PDF。

本版写入标准 PDF 高亮、下划线、Ink 笔迹和 Text 便笺。没有接入 BOOX 账户同步，不同步 NeoReader 的私有笔记、书架或跨设备阅读页码。已用 PDFium 和独立 PDF 解析器验证保存结果，尚未用真实 BOOX 设备验证。两端尽量避免同时编辑同一份文件；同步冲突副本不会自动合并。

## 当前边界与数据位置

- 扫描件能阅读、手写和添加便笺；没有文字层时不能文字高亮或正文搜索，当前不含 OCR。
- 加密 PDF 可输入密码阅读；加密或带数字签名的文档以只读方式打开。
- 书库、标签、书架与页码保存在 `%LocalAppData%\Leaf\Native`，PDF 批注保存在 PDF 本身。关闭应用后可备份整个书库目录。
- 工具更新和卸载保留 PDF 和书库数据。当前程序尚未签名。
- 没有云端服务或 Windows 常驻服务。关闭窗口后，后台先完成已接受的操作，空闲 30 秒后退出。OneDrive 的文件下载、同步由 OneDrive 负责。

## 更新和卸载

npm 安装的用户按[主说明](../README.md#更新和卸载)更新，并在浏览器扩展页点击 Reload。以下命令仅用于 .NET 工具安装：关闭 Leaf 后，用新版包替换本地包目录，再执行更新：

```powershell
dotnet tool update --global Leaf.Reader --configfile ./release/tools/NuGet.Config
leaf --version
dotnet tool uninstall --global Leaf.Reader
```

0.3.4 提供书库维护入口；以下命令中的目录必须是要操作的书库：

```powershell
leaf --library status --data-dir <directory>
leaf --library pause --data-dir <directory>
leaf --library resume --data-dir <directory>
leaf --library stop --data-dir <directory>
leaf --library backup --data-dir <directory>
```

暂停保留查看与导出，停止等待已接受的操作完成。恢复备份使用 `leaf --library restore --data-dir <directory> --restore <backup.db>`，要求书库已关闭，并先保留当前数据的新备份。旧快照不包含之后的编辑；恢复不是无损撤销更新。

### 共享 Notes（0.3.7）

新书库默认启用。已有书库正常关闭所有客户端后，可用 `leaf --library upgrade-notes --data-dir <directory>` 依次备份、迁移到共享 Notes 并启用自动写回。分步核对可先用 `prepare-notes`，查看书库内 `notes-migration.json`，再用 `activate-notes` 和 `enable-writeback`。旧稿迁移不触发全库 PDF 写入；无法证明位置的旧稿仍可在 Settings 的导入报告查看和导出原始数据。不要删除旧源或用旧备份覆盖后续已接受的编辑。

扩展 Settings 中选择 Shared library，连接已登记的本机后台；旧浏览器数据按 PDF 内容验证关联，Preview 后导入。Edge 和 Chrome for Testing 的开发 ID 已验证。安装版 Chrome 的开发扩展限制及尚未配置的商店 ID 不属于本版已验证渠道。

同一条批注冲突时保留正在输入的文字，可重试或放弃未保存输入。PDF 外部变化后，旧位置标为 Needs review，用户核对当前页面后可确认位置；未确认批注不会套到新页面。文件被占用、只读、硬链接或外部修改时，书库内容仍保留，可 Export copy。Retry PDF save 会重新检查原目标，不能覆盖外部版本。

Windows 发布原件时保留已核验源文件，再用不覆盖目标的方式发布结果。两步之间可能短暂缺少原路径；中断后后台从持久任务恢复。外部程序抢先创建的文件不会被覆盖。不提供跨文件系统事务或持续存在路径的原子性承诺。

### 共享书库（0.3.6 过渡模式）

先完成下方 Bookmarks 切换，再在正常关闭该测试书库所有客户端后运行：

```powershell
leaf --library prepare-library --data-dir <directory>
leaf --library activate-library --data-dir <directory>
```

核对 `library-migration.json` 后才激活。schema 7 使用 `library-unified.db`，保留 document/Bookmark ID，拆开元数据、文件位置、标签/书架关系和阅读位置。App 与已登记开发扩展共享这些实体；前台阅读租约防止后台覆盖进度。标签名称使用固定 Unicode 15.1 规则；Settings 中的 Library imports 可以查看和处理迁移冲突，保留完整原文。浏览器导入需要明确关联相同内容的 PDF，并预览、核对元数据；已有共享进度始终保留。

本阶段 Notes 和原件保存仍限一个 App legacy writer。新 PDF 的文件索引/添加仍由桌面端管理；浏览器本地捕获与 tab 功能保留在独立模式，不自动把 URL 当成共享文档身份。日常库不会自动切换。维护命令适用于当前 schema；`status` 同时检查冻结的旧分支，恢复时校验 library ID 和 schema。SQLite 备份之外仍需保留源 PDF 与 `shared-content`。自动入库/原件自动写回 Notes 属于后续 R5。

### 共享 Bookmarks（0.3.5 起，指定隔离书库）

正常关闭目标书库的 App 后，先执行 `leaf --library prepare-bookmarks --data-dir <directory>`。它创建一致备份和新库工作副本，旧库继续有效；核对目录内的 `bookmark-migration.json` 后，再执行 `leaf --library activate-bookmarks --data-dir <directory>`。激活会重新核验源库及 PDF 摘要，并将 manifest 切到 `library-shared.db`。本批仅验证隔离库，更新程序不会自动迁移日常库。

App 和已登记的扩展可逐条编辑共享书签；标签、书架、进度和 PDF 批注仍由 App 处理。扩展 Settings 中显式连接桌面书库，在 Shared library 中选择对应 PDF、预览和导入旧浏览器书签。原始导入数据保留，同页冲突可比较后选择，缺源/无可靠锚点的条目显示为待核对。已接管的旧浏览器书签停止写入。

此 profile 支持 192 MiB 以内的 PDF、总计 512 MiB 的固定内容快照及 4 MiB 以内的单个浏览器书签源；超限会说明原因并保留原数据。`status` 会报告旧源出现的分支变化，不自动合并。SQLite 备份不包含 `shared-content` 内的 PDF 快照；完整恢复需一并保留该目录与隔离 PDF。恢复必须匹配当前 schema；新写入不能靠恢复切换前的旧库保留。

卸载只移除程序。设置、标签、书架和阅读进度仍在 `%LocalAppData%\Leaf\Native`，不存放在工具安装目录中。需要时可重新安装继续使用。

## 从源码运行

需要 Windows、.NET 10 SDK 和 Windows SDK 10.0.26100 或更新版本。

在仓库根目录启动开发模式，无需打包或安装：

```powershell
npm run dev:native
```

直接读取 `src`：保存 CSS 后即时更新；修改 JavaScript 或 HTML 后自动刷新，刷新前保存批注草稿，并恢复文档、页码与书库筛选。编辑中的弹窗会等关闭后再刷新。批注草稿仍在本地，需要 Save 才会写入 PDF。

同时修改 C# 时使用 `npm run dev:native:watch`，由 `dotnet watch` 自动重新构建并重启应用；前端改动仍直接刷新。开发版默认直接使用安装版的 `%LocalAppData%\Leaf\Native` 书库，共享已有索引、标签、阅读进度和批注草稿。同一书库一次只运行一个实例；需要隔离测试时，使用 `npm run dev:native -- --data-dir <directory>` 指定独立书库。首次启动需要构建，之后修改界面无需重复构建。正式交付安装版时再生成递增版本的工具包。

```powershell
dotnet run --project native/Leaf.App/Leaf.App.csproj
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj
```

测试使用随源码提供的合成 PDF，不扫描个人文件。日常修改可以只运行相关功能组，无需启动窗口：

```powershell
npx playwright test --config=playwright.library.config.mjs review-regressions.spec.mjs
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj -- --feature chinese
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj -- --feature library
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj -- --feature review-regressions
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj -- --feature ntfs
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj -- --feature cleanup
dotnet run --project native/Leaf.Tests/Leaf.Tests.csproj -- --feature cleanup-folders
```

设计参考：[Readwise Reader](https://readwise.io/read) 的键盘阅读、[PDF Expert](https://pdfexpert.com/features/pdf-reader-mac) 的阅读体验，以及 [Zotero](https://www.zotero.org/support/pdf_reader) 的锁定批注工具和按需打开笔记面板。


打包使用 `dotnet pack`，还需要 Visual Studio C++ 工具提供的 x64 CRT DLL；也可用 `-p:CrtDirectory=路径` 指定允许分发的 CRT 目录：

```powershell
dotnet pack native/Leaf.Tool/Leaf.Tool.csproj -c Release
```

按源码版本生成 `release/tools/Leaf.Reader.<version>.nupkg`、SHA-256 校验文件和本地安装源配置。打包会自动构建、发布自包含 GUI，并将 PDFium、SQLite、WinUI、运行时和第三方许可一起打入工具包，无需先执行 `dotnet build`。`native/Leaf.Tool` 是 .NET 10 命令入口；`leaf` 启动包内的 `Leaf.exe`。已交付的同版本包不会被覆盖。

后续版本先同步更新源码中的版本声明，用 `-o 路径` 指定包输出目录。本地打包不生成 MSI，不需要 WiX，也不会自动上传包。GitHub Release 的 CI 会打包并上传桌面与扩展下载。

本目录是当前原生应用，与仓库根目录的浏览器扩展共用阅读界面。
