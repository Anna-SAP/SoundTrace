# SoundTrace 声音来源

在 Windows 11 通知区域悬停，即可看到正在发声的应用。启用浏览器扩展后，还能看到具体标签页的标题，并直接跳转、静音或关闭它。程序使用本地音频电平和浏览器播放状态，不录音、不上传标题，也不保存播放历史。

## 安装并运行

1. 从最新发布页的 **Assets** 下载 `SoundTrace-win-x64.zip`，在 Windows 11 x64 上完整解压。[下载最新版本](https://github.com/Anna-SAP/SoundTrace/releases/latest)
2. 双击 **Install.cmd**。安装器将文件复制到 `%LOCALAPPDATA%\SoundTrace`，启动托盘应用，并设置为当前用户登录 Windows 时自动启动。发布包内含 .NET 运行时，无需管理员权限。
3. 在任务栏右下角寻找绿色或灰蓝色波形图标。首次安装时可能在 **显示隐藏的图标（^）** 中。可在 **设置 → 个性化 → 任务栏 → 其他系统托盘图标** 中开启常显。
4. 若要看浏览器标签页，请按下节为每个常用浏览器配置文件加载一次扩展。仅用应用级识别时，安装到此即可。

程序在登录后进入通知区域。托盘右键菜单可重新打开面板、打开 Windows 音量合成器、查看扩展设置说明、开关自动启动或退出。手动启动已安装的 `app\SoundTrace.exe` 可唤出已运行的面板。

## 启用浏览器标签页识别

| 浏览器 | 加载方式 | 实际显示粒度 |
| --- | --- | --- |
| Chrome / Edge | 打开 `chrome://extensions` 或 `edge://extensions`，打开“开发者模式”，选择“加载已解压的扩展程序”，选中 **%LOCALAPPDATA%\SoundTrace\extensions\chromium** 文件夹。Chromium 内核最低 109。 | 连接成功后，每个发声且未被标签页静音的标签各一行，带浏览器名、网页标题和标签编号。 |
| Comet | 从浏览器菜单进入扩展管理，按相同步骤加载 **chromium** 文件夹。 | 版本须支持 Chromium 扩展及本机消息宿主注册。以面板出现测试标签页为准。若宿主没有连上，仍可显示 Windows 能识别的 Comet 音频会话。 |
| Firefox 桌面版 140+ | 打开 `about:debugging#/runtime/this-firefox`，选择“临时载入附加组件”，选中 **%LOCALAPPDATA%\SoundTrace\extensions\firefox\manifest.json**。 | 扩展生效时可到标签页。本包中的扩展未经 Mozilla 签名，临时加载会在 Firefox 退出后失效。重新打开后需要再次加载。正式版长期安装需使用 Mozilla 签名的 XPI。 |
| 其他应用或没有扩展的浏览器 | 无需加载扩展。 | Windows 输出设备、音频会话、可识别的应用名称及 PID。无法从一个共享会话还原网页标题。 |

在文件选择器的地址栏可直接粘贴上述含 `%LOCALAPPDATA%` 的目录。隐藏窗口、后台标签和普通前台标签使用同一识别方式。隐私/无痕窗口需要在对应浏览器的扩展设置中另外允许访问，多配置文件需分别安装。组织策略可能限制开发者模式或本机消息。面板底部显示已连接的扩展数量，静音状态下也能检查连接。刚启动或重启后，扩展会自动重试，通常至多等待约一分钟。

## 看懂面板并处理来源

- **悬停**显示实时列表且保留当前窗口焦点。可直接将鼠标移入面板，点选任意行，也可单击托盘图标后用 Tab、方向键、Enter 操作。Esc 返回或收起面板。
- **标签页**行显示浏览器报告的播放状态。同一浏览器中的多个连接会显示连接编号，每个标签页有自己的操作。选择“转到标签页”可定位窗口，“静音标签页”可立即停止该页的声音。恢复时在浏览器标签菜单中取消静音。“关闭标签页”只关闭所选页。
- **音频会话**行来自 Windows，每行显示应用、输出设备和电平。语音间隙保留约一秒，避免列表在每次停顿时跳动。“静音来源”作用于选中的会话，可从托盘右键菜单打开 Windows 音量合成器恢复对应应用的音量。
- **关闭或结束**。有主窗口的应用可以接收正常关闭请求并自行处理保存提示。结束进程会显示进程名和 PID 并要求确认。标签页行里的进程操作针对已核实的整个浏览器，可能关闭它的所有窗口。音频会话行则针对 Windows 报告的 PID，有时是独立的音频辅助进程。系统提示音、共享会话或无法核实身份的进程只提供适用操作。
- **计数**分别表示标签页数和音频会话数。例如，两个 Chrome 标签共用同一输出会话时，面板可以显示“2 个标签页 · 1 个音频会话”。会话行保留设备和整体电平，也能覆盖未装扩展的配置文件。标签页电平无法从 Windows 混合信号中可靠拆分。系统或设备总音量被调为零时，浏览器仍可能报告正在播放的标签页。
- **识别范围**为可观测的 Windows 渲染端点和会话。极短的声音可能落在采样间隔内。ASIO、独占输出、部分虚拟/远程设备或无法查询的受保护会话，可能只有有限信息或完全不出现。

## 从完整源码构建

在 Windows 11 x64 安装 **.NET 8 SDK**。用 PowerShell 进入包含本 README 和 `scripts` 文件夹的源码根目录，依次执行下面两行命令。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Build.ps1
.\dist\SoundTrace-win-x64\Install.cmd
```

构建脚本执行 Release 发布，打包主程序、Windows 桌面运行时、两个扩展、本机消息注册脚本和使用说明。首次还原需要能下载 .NET Windows 运行时包。产物为 `dist\SoundTrace-win-x64\` 和旁边同名 ZIP。

可用 `-FrameworkDependent` 构建较小的版本，对应目录为 `dist\SoundTrace-win-x64-dependent\`，目标电脑需安装 **.NET 8 Desktop Runtime x64**。仅调试系统音频界面可在源码目录运行以下命令。

```powershell
dotnet run --project .\src\SoundTrace\SoundTrace.csproj
```

浏览器会启动注册清单中的具体 EXE。完整联调请使用上述构建和安装步骤，以便托盘与宿主来自同一个安装目录。右键退出已运行的调试版本后再启动安装版。

## 自动发布

每当 `main` 更新时，GitHub Actions 会核对这次更新包含的已合并 PR。每个合并的 PR 都会单独在 Windows 上使用 `scripts/Build.ps1` 构建自包含安装包。仅包含直接推送的更新会跳过发布。补丁版本按合并顺序递增，例如 `v1.0.0 → v1.0.1`。程序和包内两个浏览器扩展使用同一版本号。CI 核对 ZIP 内容和上传后的 SHA-256，再公开 Release。最新安装包的文件名及安装步骤保持一致。[最新安装包](https://github.com/Anna-SAP/SoundTrace/releases/latest/download/SoundTrace-win-x64.zip)

维护者可在 **Actions → Publish Windows installer → Run workflow** 中选择 `main` 并填写已合并的 PR 编号，重试该版本的发布。重试使用同一个标签。手动构建指定版本时可运行 `.\scripts\Build.ps1 -Version 1.0.1`。

## 核验

1. 从发布包的 `manual-test\tone.html`（源码为 `extensions\tests\tone.html`）打开两个标签页，分别点击低音和高音。也可在两个浏览器中各开一个。浏览器如限制扩展读取本地文件标题，可为此测试允许访问文件网址，或改用两个普通网页。
2. 再打开一个播放器播放音频。悬停托盘，检查两个标签页标题和播放器会话。连接的输出设备也会出现在会话行。
3. 从面板转到一个标签，确认正确窗口被激活。静音或关闭该标签，确认另一个声音继续播放。停止播放器后，等待约一秒，其会话行应消失。
4. 在一边持续播放时退出再启动托盘应用。扩展重连后标签列表应恢复。拔插耳机或切换到另一输出设备，检查设备名称。重新登录 Windows 可核验自动启动。

扩展自动化测试需要 Node.js 18+，在源码根目录执行以下命令。

```powershell
node --test extensions/tests/extension.test.mjs
```

要在 Windows 11 上自动检查 Core Audio 会话识别，请保持默认播放设备已连接且未静音，在源码根目录执行以下命令。

```powershell
dotnet run --project tests/AudioSmoke -c Release
```

此测试启动两个低音量的发声进程和一个输出全零样本的进程，检查两种声音能独立显示、静音流不会误报，并验证暂停、恢复、单独静音及退出后的列表更新。结束时会还原被测试静音的会话并停止测试音。

### 本次交付的验证环境

- Windows x64 主程序和音频测试项目均已交叉编译，编译器报告 0 个警告、0 个错误。
- 在 Linux 版 Chrome for Testing 158 和 Firefox 161 中，使用随包扩展和本机测试宿主同时识别了两个实际发声的标签页，并完成定位、静音和关闭。Chrome 另验证了重连和过期操作拒绝。扩展的 8 项自动化测试全部通过。
- 在 Wine 10 中运行了 Windows 可执行程序，验证托盘面板、双向原生消息、按指定标签关闭和断开清理。使用 Windows 版 PowerShell 7 在隔离注册表中验证了安装、升级、保留自启偏好和卸载。
- Windows 11 真机的跨进程音频电平、物理设备切换、登录启动以及 Edge、Comet 的具体版本兼容性尚待实机验证。可按本节的步骤复现。音频测试可直接在 Windows 11 上核验底层会话检测。

## 安装位置、更新与卸载

安装版的 `app\` 存放程序，`extensions\` 存放已加载的扩展，`native\` 存放浏览器原生消息宿主清单。安装和注册限定在当前用户。请保留已安装的扩展文件夹。更新时解压新包并运行 **Install.cmd**。若浏览器仍在使用旧扩展，可在扩展管理页重新加载。

在 PowerShell 中执行以下命令即可卸载。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\SoundTrace\Uninstall.ps1"
```

然后在每个浏览器配置文件中移除 SoundTrace 扩展。卸载脚本清理本工具登记的文件、自动启动项和宿主注册。

## 源码结构

- `src/SoundTrace/Audio` 封装 Windows Core Audio 渲染端点和会话电平，监听会话创建并处理设备变化。
- `src/SoundTrace/Browser` 实现浏览器标准输入输出协议以及当前用户的本地命名管道，每个扩展连接拥有独立的标签命名空间。
- `src/SoundTrace/UI` 实现悬停面板、来源操作、键盘导航和托盘图标。
- `extensions/chromium` 与 `extensions/firefox` 使用浏览器的 audible 状态上报来源。协议包含标题、标签编号和动作校验令牌，网页网址留在浏览器内。
- `scripts` 提供构建、当前用户安装和卸载脚本。
