# Leaf · PDF Reader

Windows 桌面与 Edge / Chrome 扩展共用书库和阅读界面：就地管理标签、虚拟书架和组合筛选。桌面保留 C# / WinUI 宿主、PDFium 与 SQLite，扩展使用 PDF.js。0.3.8 的新建书库默认支持共享 Bookmarks、元数据、阅读位置和 Notes，批注自动入库并自动写回 PDF。扩展需连接已登记的本机后台；独立浏览器模式仍保留自己的数据。已有桌面书库通过显式升级接入，安装、连接和恢复说明见 [native/README.md](native/README.md)。

一个专注阅读的 Edge / Chrome 扩展。支持连续文字高亮、下划线、鼠标或笔手写、文字便笺、撤销与重做，以及保存标准 PDF 批注。阅读和批注在本地处理，不需要账户。手动打开文件无需网站访问权限；自动打开功能单独授权。

## 安装桌面版和扩展

Windows 10/11 x64，安装 Node.js 22.13 或更新版本与 Git 后运行：

```powershell
npm install -g --install-links github:vicancy/leaf
leaf
leaf extension
```

安装器从对应版本的 GitHub Release 下载并校验桌面程序和扩展。桌面程序包含 .NET 运行时，无需安装 .NET SDK；WebView2 使用 Windows 的 Evergreen Runtime。等待 Release 的打包流程完成后再安装。

`leaf extension` 显示本机的完整路径和安装步骤：

1. 打开 `edge://extensions` 或 `chrome://extensions`，开启 **Developer mode**。
2. 选择 **Load unpacked**，选中 `%LocalAppData%\Leaf\BrowserExtension`。安装器已解压，不需要选择 ZIP。
3. 点击 Leaf 扩展图标进入书库。需要共享桌面书库时，先启动一次桌面版，再运行 `leaf extension connect`，然后在扩展 Settings 中选择 **Shared library** 并授权。

ZIP 保存在 `%LocalAppData%\Leaf\Leaf-extension.zip`，说明保存在 `%LocalAppData%\Leaf\EXTENSION.txt`。扩展不通过商店分发。受管理的浏览器可能限制开发者扩展；原有从 `dist` 加载的扩展可能有不同 ID，迁移前保留原扩展并处理其中的独立书库数据。

没有 Node.js 时，可从 [GitHub Releases](https://github.com/vicancy/leaf/releases) 下载 `Leaf-win-x64.zip`，解压整个目录后运行 `Leaf.exe`。扩展单独下载 `Leaf-extension.zip`，解压到固定目录后按上述方式加载。

## 更新和卸载

保存阅读与批注，关闭 Leaf 窗口和扩展标签页，然后重新运行安装命令：

```powershell
npm install -g --install-links github:vicancy/leaf
leaf --version
```

扩展目录和 ID 保持不变。在浏览器扩展页点击 Leaf 的 **Reload**，再打开阅读页面即可。不要删除扩展后重新添加，以免丢失浏览器中的独立书库数据。手动下载 ZIP 的用户也应在原目录更新文件，然后 Reload。

如果原来通过 `dotnet tool` 安装 Leaf，先关闭旧版，运行 `dotnet tool uninstall --global Leaf.Reader` 再安装 npm 版，避免两个 `leaf` 命令冲突；书库保留在 `%LocalAppData%\Leaf\Native`。迁移后运行一次 `leaf extension connect`。

卸载桌面版前，可用 `leaf extension disconnect` 移除本机连接，再运行 `npm uninstall -g @vicancy/leaf`。卸载保留 PDF、桌面书库和扩展文件；不再使用扩展时，在浏览器扩展页移除。

## 阅读

高亮和画笔工具会一直保持选中。`H` 高亮、`U` 下划线、`P` 手写、`N` 便笺、`V` / `Esc` 阅读、`F` 专注模式；`Ctrl+S` 保存，`Ctrl+Shift+S` 另存副本，`Ctrl+Z` 撤销。

## 自动打开 PDF

需要 Edge / Chrome 128 或更新版本。在书库左下角点击 Settings，按需开启网页或本地 PDF。

- **网页 PDF**：首次开启会请求网站访问权限，以识别 PDF 响应并读取文档。只接管独立标签页中正常打开的 GET 请求；服务器明确标记为附件下载的文件、网页内嵌文档、POST 生成的 PDF 和 blob 地址不接管。普通网页不会因为链接里出现 `.pdf` 就被接管。
- **本地 PDF**：还需在扩展详情开启「允许访问文件 URL」。PDF 在 Edge 中打开时会转到 Leaf；不会改变 Windows 的默认应用。
- **切回 Edge**：自动打开的文档在书库侧栏有 Open in browser，会在新的标签页用浏览器原来的方式打开同一地址，并保留 Leaf 中未保存的批注。若 Edge 设置为始终下载 PDF，此按钮仍遵循该设置。关闭自动打开开关会删除接管规则并撤回相应的网站/文件访问授权。
- 网站 PDF 会重新请求一次；登录保护、一次性下载链接和特殊访问限制可能导致读取失败。此时可以切回 Edge，或下载后手动打开。
- 从链接自动打开的本地文件没有原文件写入句柄，首次保存需选择位置；如需直接保存回 OneDrive 原文件，使用「打开 PDF」选取该文件。

## 与 BOOX 共用文件

使用「打开 PDF」选择 OneDrive 等本地同步文件夹中的 PDF，完成批注后保存，并等待云盘同步完成，再在 BOOX 下载或打开新版 PDF。保存包含标准 Highlight、Underline、Ink 和 Text 批注及其外观。

当前未接入 BOOX 账号，也不自动同步阅读页码。BOOX 的回传方式、批注显示与编辑能力需要按设备和固件验证。避免同时在两台设备上修改同一份文件；检测到本地文件被其他应用改动时，Leaf 会要求另存副本。拖入的文件通常没有原文件写入权限，第一次保存时需要选择位置。

## 阅读与批注

标题、页码和缩放共用一行。批注工具栏提供 Hand、Clarity、高亮、下划线、画笔、Note、颜色和撤销重做，可选择横排、竖排或紧凑布局。Notes 侧栏按需展开。共享书库不默认添加示例文件。

- 默认 `Fit width` 铺满阅读区宽度，`Fit page` 显示完整一页。`Continuous` 支持滚轮连续滚动；`Single page` 在页内滚动，到边缘后用滚轮翻页。也可用顶部页码、左右方向键翻页，或用 Page Up / Page Down 阅读。批注侧栏默认收起，可按需展开。
- 页面按需渲染，支持缩放、专注模式和本地页码记忆。
- `Ctrl` + 鼠标滚轮以鼠标位置为中心缩放 PDF，并退出适合宽度模式。手动缩放后会保持比例，直到再次选择 `Fit width` / `Fit page` 或打开另一份 PDF。
- 在工具栏选择 `Hand`（快捷键 G），按住鼠标左键即可上下、左右拖动页面。松开即停止，Esc / V 切回文字选择；抓手不会添加批注。
- `Clarity` 默认使用 `Auto · Dark & light`，根据局部背景同时增强深色和浅色笔画，适合同一页混排白底黑字与黑底白字；也可手动选择 `Dark text` 或 `Light text`。`White point` 控制多少灰度归为白色（1–255，调低会提亮更多灰色，其余保留灰阶），`Stroke weight` 调节笔画粗细，`Sharpness` 调节锐化。点击 `Original` 恢复原图，`Reset` 恢复当前 PDF 的默认增强；开关和参数按书库中的每份 PDF 分别记住，切换或重新打开时自动恢复，新文档使用默认值。设置只影响本机阅读显示，不写入 PDF。
- 文字高亮需要 PDF 自带可选文字；扫描件可用画笔，尚无 OCR。
- 点击笔记列表图标打开 `Notes`（快捷键 I）。列表支持关键词和当前页筛选，可按页码或时间排序；点击笔记会跳到原文，并在附近打开评论编辑框。
- 选择文字后点击 `Add note`，或选择 `Note`（快捷键 N）在页面拖出区域，即可添加评论。Enter 换行，Ctrl+Enter 保存并关闭；Esc 放弃尚未保存的输入。区域笔记保存位置，不生成截图。
- 共享书库中的批注自动保存到 Leaf 并写回 PDF，保存状态和失败重试入口显示在阅读器中。独立浏览器模式保留本机批注草稿，写入 PDF 仍需手动保存。输入未保存时离开页面会提醒。
- 新增批注、编辑评论和删除批注支持撤销重做；共享笔记发生版本冲突时会保留输入。已有 FreeText 的文字及批注图形暂不支持修改。
- 旧截图批注继续支持读取、显示和导出，保留图片、中文评论和原有元数据。无法直接转换的旧数据可在 Settings 的导入审核中查看和导出。
- 加密 PDF 只读。当前没有表单填写、签名和云端同步；共享阅读器支持目录和 PDF 正文搜索。
- 保存会重写 PDF；不要用这一版修改需要保留数字签名有效性的文档。
- 深色模式调整阅读器外观，PDF 纸张保持原色。

## 开发

Node.js 22.13 或更新版本。

```sh
npm install
npm run build
npm test
npm run dev
```

打开终端输出的本地地址即可预览。扩展安装不需要本地服务。构建会生成示例 PDF，并将所有运行依赖复制到 `dist`，没有远程脚本。

开发时可从浏览器扩展页加载 `dist`。`npm run build -- --release-extension` 生成使用固定扩展 ID 的发布内容。发布数字版本标签（例如 `v0.3.9`）的 GitHub Release 会触发 Windows CI，运行检查并附加桌面 ZIP、扩展 ZIP、本地 .NET 工具源 ZIP 和校验文件。标签、npm 包、扩展和 C# 项目版本必须一致；已发布的附件不覆盖。

使用 `npm run test:library -- reader-tools.spec.mjs` 运行阅读与批注的无界面功能测试。旧截图的 PDF 保存恢复兼容检查包含在 `npm test` 中。Windows 使用已安装的 Edge；其他平台先运行 `npx playwright install chromium`。测试使用独立的临时浏览器会话和合成 PDF。
