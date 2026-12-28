# 拾页 · Shiye

Windows 本地收藏工具。粘贴链接、帖子或一段文字，拾页会保存原文，提取配图和项目仓库，按需生成中文分析报告。

**[下载 Windows x64 便携版](https://github.com/zerobeyondlogic/Shiye/releases/latest)**　·　[按项目整理](#按项目整理)　·　[配置分析服务](#配置分析服务)　·　[查看用量](#查看用量)　·　[备份与升级](#备份与升级)　·　[从源码构建](#从源码构建)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://cdn.jsdelivr.net/gh/zerobeyondlogic/Shiye@v1.2.0/docs/images/dark.png">
  <img src="https://cdn.jsdelivr.net/gh/zerobeyondlogic/Shiye@v1.2.0/docs/images/library.png" alt="拾页收藏库，展示网页、代码仓库、文字摘录、社交帖子和论文卡片">
</picture>

*截图使用示例数据。[日间](docs/images/library.png) · [夜间](docs/images/dark.png)*

## 开始使用

1. 在 [Releases](https://github.com/zerobeyondlogic/Shiye/releases/latest) 的 **Assets** 中下载文件名以 `-win-x64.zip` 结尾的压缩包。完整解压到自己的可写目录，双击 `app\拾页.exe`。
2. 打开右上角 **… → 设置 → 分析服务**。可以用 DeepSeek、兼容 API、本机 Codex CLI，也可以选「仅保存」。无需注册拾页账号。
3. 按 `Ctrl + N`，粘贴内容，按 `Ctrl + Enter` 提交。多个独立链接可以每行放一个。拾页会先预览识别结果，再逐条处理。
4. 按 `Ctrl + K` 搜索标题、标签、原文、报告或笔记。也可以按时间线浏览，或筛选有源码、已分析、需要检查的收藏。

适用于 Windows 10/11 x64，目标系统版本为 10.0.19041 及以上。便携包内含 .NET 运行时。如窗口无法显示，请检查 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。需要下载源码时另装 [Git for Windows](https://git-scm.com/download/win)。

关闭窗口后，程序驻留在系统托盘。右键托盘图标可收藏剪贴板内容、打开目录、设置开机自启或退出。拾页只在你主动选择时读取剪贴板。

## 按项目整理

点击顶部的 **收藏夹 → 新建收藏夹**，输入项目名。打开收藏夹后，可以粘贴新链接，也可以点「添加已有收藏」搜索、勾选或全选一批资料。

<img src="https://cdn.jsdelivr.net/gh/zerobeyondlogic/Shiye@v1.2.0/docs/images/collections.png" alt="三个示例项目收藏夹，每个显示条目数和最近三条收藏">

- 卡片或详情页的 **… → 加入收藏夹** 可以同时选择多个项目。添加新收藏时也能直接选夹或新建。
- 在夹内按 `Ctrl + K` 搜索，或按标签、类型筛选。收藏夹菜单里的「复制全部链接」会复制夹内各条收藏的网址，跳过纯文字。
- 归类不复制文件，也不重新调用模型。移出收藏或删除收藏夹会保留原记录、报告和源码。移入回收站的记录会从各夹隐藏，恢复后重新显示。
- 导出的浏览器书签会按收藏夹分组。属于多个收藏夹的链接会在各组出现，JSON 导出中每条记录只出现一次。

## 一条收藏里有什么

- **原始材料**　保留输入、来源链接、可读取的正文和配图。支持网页、X、小红书分享文案、公开 PDF 链接和纯文字。视频只处理可读取的简介、公开文字和封面，不观看或转写视频。
- **分析报告**　开头一句说明用什么做了什么。正文保留关键步骤、证据、限制和待核实的说法。宣传语和感叹词留在原文里。
- **项目源码**　从原文、引用和可见回复中寻找相关项目。可对 GitHub、GitLab、Gitee、GitCode、Codeberg 和 Bitbucket 的公开仓库做浅克隆，记录提交号。拾页不编译或执行下载的代码。
- **关联收藏**　同一项目的资料可以双向跳转。对可能相关的内容，先在本地筛选，再交给所选模型比较摘要和关键词。可隐藏不合适的关联。
- **私人笔记**　和原文、报告分开存放，不作为模型输入。「补充原文」会参与分析。

同一规范化链接或相同文字重复提交时复用已有记录。给旧链接补充新文案可能触发重新分析。重复提交回收站中的内容会恢复原记录。不同短链接、镜像和改写后的文字可能被识别为不同内容。

## 配置分析服务

| 方式 | 设置方法 |
| --- | --- |
| DeepSeek | [获取 API Key](https://platform.deepseek.com/api_keys)，填入密钥。默认模型为 `deepseek-flash`，可按需改为其他支持的模型。 |
| 兼容 API | 填写支持 Chat Completions 的基础地址、模型 ID 和密钥。例如 `https://example.com/v1`，程序会补上 `/chat/completions`。本机回环服务可用 HTTP，密钥可留空。 |
| Codex | 在本机安装并登录 [Codex CLI](https://developers.openai.com/codex/cli/)。拾页需要支持结构化输出和 JSON 事件的较新版本。 |
| 仅保存 | 不调用模型，仍可抓取公开资料、下载仓库、写笔记和搜索。可在「内容处理」里单独关闭自动克隆和配图保存。 |

首次运行检测不到 Codex 时默认「仅保存」。换用 API 后，点 **测试连接**，成功后再点 **保存设置**。测试只发送简短请求，也可能计费。已保存的 API 密钥可以留空沿用。更换接口地址时需重新填写。清除当前 API 配置会切回「仅保存」。

<img src="https://cdn.jsdelivr.net/gh/zerobeyondlogic/Shiye@v1.2.0/docs/images/provider.png" width="600" alt="DeepSeek 设置，模型、密钥、可选配图和测试连接按钮">

API 需要能按要求返回 JSON。发送配图默认关闭，开启后最多附四张已下载并核对的帖子配图。请选择支持图片输入的模型。DeepSeek 的可用模型和价格见[官方文档](https://api-docs.deepseek.com/zh-cn/quick_start/pricing/)。

关闭「自动分析」后，新内容会先入库。选好服务后，可在卡片的 **… → 补充资料并分析** 中处理之前保存的内容。切换服务不会自动重跑整个收藏库。

## 查看用量

打开 **… → 用量统计**，或从设置页、首页底部进入。可查看今天、近 30 天和累计数据，按服务、模型和用途拆分。单篇报告末尾显示这条收藏历次调用的累计消耗。

<img src="https://cdn.jsdelivr.net/gh/zerobeyondlogic/Shiye@v1.2.0/docs/images/usage.png" width="440" alt="用量统计示例，含输入、输出、缓存以及服务和用途分组">

- 只统计从 v1.1.0 起由本收藏库发起的调用。其他应用和升级前的记录不计入。按本机日历日划分，近 30 天包含今天。
- 生成报告、筛选仓库、比较关联、Codex 检索讨论和测试连接分别计数。重试也会产生调用。移入回收站不会扣除已发生的用量。
- 优先使用接口的 `total_tokens`，否则将输入和输出相加。缓存命中已包含在输入中。未返回完整用量的调用会标注，缺失的数值不会估算。
- 数字来自服务返回的 `usage` 或 [Codex 完成事件](https://developers.openai.com/codex/noninteractive/)。模型定价和套餐规则不同，实际费用以服务商账单为准。

## B 站视频与项目链接

拾页会读取 B 站视频简介，并检查 UP 主公开的置顶评论。只有视频编号和评论者 UID 与视频资料匹配，才把评论列为作者来源。识别到的仓库可按设置自动下载。在「原始内容」可查看置顶评论，在「源码」可回到出处。

简介中若有链接和下一段标签连写，例如网址后直接接「GitHub 仓库」或「论文全文」，拾页会尝试按上下文拆开，保留原文。识别出的链接显示在视频详情中。评论短暂不可读时会标注读取范围，有已核对的历史记录时可继续使用。可在「设置 → 内容处理」关闭「读取 B 站置顶评论」。

## 网页受限时怎么办

普通网页返回 HTTP 403 时，拾页会用独立、不可见的 WebView2 再访问一次，最多等待 22 秒。它使用临时隐私会话，不打开浏览器窗口或标签页，也不读取你平时浏览器里的登录状态。为限制网页访问本机和第三方服务，只加载同源资源，拦截弹窗、下载和外部应用调用。图片、PDF、媒体、接口及单独适配的社交站点不触发此重试。

如果页面可读，拾页会提取渲染后的正文。Shadertoy 作品页还会读取已加载的着色器代码。页面需要登录、人机验证或依赖其他域名加载内容时，后台读取可能仍然失败。拾页会保留原链接并提示，方便补充原文。

网站可能要求登录、限制抓取或只返回部分评论。拾页会说明取得了哪些材料。X 的公开引用、回复和原图不保证完整，只有 Codex 模式提供额外的联网检索。

- 从 **设置 → 浏览器收藏按钮** 把按钮拖到书签栏。在已打开的网页选中需要的正文，点击书签，检查内容后提交。有些站点会限制书签脚本，也可以直接粘贴原文。
- 选中 **笔记与补充资料** 填写补充原文或指定公开项目地址。批量导入可使用浏览器导出的书签 HTML、TXT 或 Markdown。
- 处理多个链接时先看预览数量。任务依次执行，可在「任务队列」中查看进度、停止或重试。大仓库可能只检出部分文件，报告会标明。

## 数据与隐私

拾页使用 SQLite 和普通文件，未提供云同步或遥测。程序在本机 `127.0.0.1:17361` 提供界面和 API，供桌面窗口、浏览器和命令行使用。这个端口只监听回环地址，本机其他程序仍可能访问。请勿将它转发到公网或用于不受信任的多用户环境。

- 抓取会访问来源网站、链接和代码托管平台。X 内容可能通过公开嵌入、`www.nitter.gq` 和 `api.fxtwitter.com` 获取。可关闭「读取 X 引用与回复」和「保存封面和配图」。仅保存模式仍可能联网。
- 开启分析后，输入、页面节选、公开讨论、相关源码节选等会交给所选服务。开启关联比较后，候选旧收藏的摘要和关键词也可能发送。API 模式不会自动换用 Codex。请勿提交口令、内部链接或无权分享的资料。
- API Key 使用 [Windows DPAPI](https://learn.microsoft.com/dotnet/api/system.security.cryptography.protecteddata.protect) 按当前用户和接口地址加密保存。设置只显示是否已保存。收藏内容本身以明文保存在本机，导出文件也可能包含笔记和原文。

## 备份与升级

```text
Shiye-v1.2.0-win-x64/
├── app/拾页.exe
├── scripts/
└── 收藏库/                             首次启动时创建
    ├── .拾页/index.sqlite3              索引、设置、关联和用量
    └── 日期 标题 [编号]/
        ├── 原始内容.txt
        ├── 原文摘录.txt
        ├── 分析报告.md
        ├── 我的笔记.md
        ├── 收藏.json
        └── 源码/
```

文件按内容生成。**备份前从托盘退出，复制整个「收藏库」，包括隐藏的 `.拾页`**。SQLite 是主记录，直接修改导出的 Markdown 不会同步到应用。设置里的 HTML 和 JSON 导出适合迁移资料，不能替代完整备份。

升级时先退出旧版，将新版 `app` 和 `scripts` 文件夹放回原位置，保留原收藏库。换电脑或 Windows 账号后需重填密钥。移动程序后重新设置开机自启。卸载前关闭自启动并退出，保留需要的资料。

## 从源码构建

在 Windows x64 上使用 PowerShell 7.2+、支持 .NET 10 的 SDK、Node.js 24 和 npm。依赖版本由 npm 与 NuGet 锁文件指定。

```powershell
git clone https://github.com/zerobeyondlogic/Shiye.git
Set-Location Shiye
pwsh -File scripts/build.ps1 -RestoreTools -SelfContained
npm.cmd run qa
.\app\拾页.exe
```

构建脚本生成图标、编译前端、运行 .NET 测试并输出到 `app`。去掉 `-SelfContained` 可生成依赖本机 .NET 10 Desktop 和 ASP.NET Core 运行时的版本。`npm.cmd run qa` 使用 Chrome 或 Edge、独立的临时收藏库和模拟 API，不需要模型密钥。

- `pwsh -File scripts/release.ps1` 从新目录生成便携 ZIP 与 SHA-256 校验文件，输出到 `artifacts`。
- `pwsh -File scripts/install.ps1` 可选。设置当前用户的登录自启、托盘图标和桌面快捷方式。`scripts/uninstall.ps1` 用于退出并移除本目录对应的启动项和快捷方式，保留文件。
- `src/Shiye` 包含 Windows 托盘、WebView2、抓取、SQLite、模型适配和本机 API。`web/src` 是 React 界面。`tests/Shiye.Tests` 是后端测试。

### 命令行和助手接入

便携包也包含 `scripts/collect.mjs`，使用命令行需另装 Node.js。它只连接本机拾页，必要时会启动托盘程序。

```powershell
node scripts/collect.mjs "https://github.com/zerobeyondlogic/Shiye" --preview
node scripts/collect.mjs "用温度传感器每十分钟记录一次室温。" --wait
node scripts/collect.mjs --file "原文.txt" --collection "环境监测" --wait --show
node scripts/collect.mjs --collections
node scripts/collect.mjs --help
```

`--collection` 会复用同名收藏夹，找不到时新建。配合 `--get 收藏编号` 可把已有记录加入指定项目。`--preview` 只做预览，不创建收藏夹。

也可让支持执行本地命令的助手通过 `--stdin --wait` 提交原文。用标准输入或 UTF-8 文件传递不可信内容，避免把正文拼成命令。命令逐条返回 JSON，包括编号、重复状态、目录、报告路径和可用的用量记录。

## 许可与反馈

拾页按 [MIT](LICENSE) 许可开源。[第三方组件](THIRD_PARTY_NOTICES.md) 采用各自的许可。欢迎在 [Issues](https://github.com/zerobeyondlogic/Shiye/issues) 提交问题，请先隐去密钥、个人链接、笔记和本机路径。
