# Capslate for Windows

Capslate 的 Windows 版：按一下快捷键，框选屏幕上任意区域，马上得到译文。常驻在任务栏右下角的托盘里。

文字识别用 PaddleOCR（随程序自带，离线、免费），一个模型同时认英文、日文、中文、西班牙文、葡萄牙文、法文、德文等，不用选语言。翻译可以同时调用多个翻译源对照着看。界面是 Windows 11 的毛玻璃（Acrylic）风格。C# + WPF 编写，单个 exe，不用另装 .NET。

## 功能

| 功能 | 默认快捷键 |
|---|---|
| 截图翻译：框选区域 → 识别文字 → 翻译 | Alt+W |
| 静默截图识字：只把识别出的文字写进剪贴板，托盘图标闪一下表示成功 | Alt+Shift+W |
| 划词翻译：选中任意软件里的文字直接翻译 | Alt+E |
| 输入翻译：打开窗口手动输入 | Alt+A |
| 截图识字（弹窗）：识别后显示原文并复制到剪贴板 | 无，可自己设 |
| 粘贴图片识别翻译：识别剪贴板里的图片（或复制的图片文件）并翻译 | 无，可自己设 |

- 剪贴板监听：开启后复制文字即自动翻译
- 多个翻译源同时出结果：OpenAI 兼容接口（默认 DeepSeek，提示词可自定义）、谷歌翻译（免费，无需 key）、DeepL（可申请免费 key）
- 英文译文可一键复制为驼峰（`helloWorld`）或蛇形（`hello_world`）
- OCR 断行合并：把截图里被拆成多行的同一段文字合回去再翻译
- 翻译记录、自定义快捷键、明亮/暗黑主题、字号、窗口位置（跟随鼠标或上次位置）、开机自动启动
- 支持多显示器和高分屏缩放
- Windows 11 上窗口是毛玻璃效果（系统 Acrylic 材质，跟随深浅色）；Windows 10 或关了「透明效果」时自动换成纯色

Mac 版用 ⌘，Windows 版默认换成 Alt，因为 Ctrl+W、Ctrl+E 在浏览器等软件里有常用功能。快捷键都可以在设置里改。

## 下载

在仓库的 Actions 页面打开 **windows** 工作流最近一次成功的运行，页面下方 Artifacts 里下载 **Capslate-windows-x64**，解压得到 `Capslate.exe`。

## 安装和首次使用

1. 把 `Capslate.exe` 放到一个固定的文件夹（比如 `D:\Apps\Capslate\`），双击运行。不需要安装程序，也不需要管理员权限。
2. **首次运行会被 SmartScreen 拦一下**：exe 没有数字签名，会提示「Windows 已保护你的电脑」。点「更多信息」→「仍要运行」。
3. 程序在托盘里运行（右下角，可能藏在 ^ 里）。左键点托盘图标打开翻译窗口，右键看全部功能和设置。
4. **填翻译源的 key**：设置 → 翻译源。谷歌翻译开箱即用（需要能访问谷歌，会走系统代理）；DeepSeek / OpenAI 兼容接口和 DeepL 填自己的 API key 后点「保存密钥」，再点「测试」。
5. 识字不用装任何语言包：PaddleOCR 模型在 exe 里，第一次截图时解压到 `%LOCALAPPDATA%\Capslate\ocr`（约 30 MB），之后离线使用。
6. 想开机自动启动：设置 → 通用 → 开机自动启动。如果之后挪了 exe 的位置，再打开一次程序就会自动更新启动项。

## 数据存在哪

设置、翻译记录在 `%APPDATA%\Capslate\`；API key 用 Windows 的数据保护（DPAPI）加密后存在同一文件夹的 `keys.dat`，只有当前 Windows 用户能解开，不会上传。卸载时删掉 exe 和这个文件夹即可。

## 已知限制

- 划词翻译先用系统的 UI 自动化接口读选中文字，读不到时模拟一次 Ctrl+C 再恢复剪贴板。以管理员身份运行的程序（以及部分游戏、远程桌面）不允许普通程序读取或发送按键，这时请手动复制后用剪贴板监听。
- 截图时整个屏幕先被冻结成一张图，再在上面框选；不支持跨两个显示器框选一块区域。
- 识字用的模型：文字检测 PP-OCRv5 mobile det（4.6 MB），文字识别 PP-OCRv6 small 多语模型（20 MB，英日中西葡法德意等拉丁字母语言），在 CPU 上跑（ONNX Runtime），不需要显卡或 NPU。韩文、俄文、阿拉伯文等不在这个模型里，可以在设置 → 通用 → 识字方式里改用 Windows 自带识字（要先在 Windows 里装好对应语言）。
- PaddleOCR 万一在某台电脑上加载失败，会自动改用 Windows 自带识字，并在设置里显示原因。
- exe 约 110 MB（大部分是 .NET 运行时、ONNX Runtime 和识字模型）。

## 从源码编译

需要 .NET 10 SDK。先把多语识别模型放到 `windows/Capslate/Models/PP-OCRv6_rec_small.onnx`（从 PyPI 上 `rapidocr==3.10.0` 的包里取，SHA256 见 `.github/workflows/windows.yml`；没有它会退回只认拉丁字母的 PP-OCRv5 latin 模型），然后：

```powershell
dotnet publish windows/Capslate/Capslate.csproj -c Release -r win-x64 -o out
```

运行核心逻辑的测试（任何系统都可以）：`dotnet test windows/Capslate.Tests`

## 代码结构

| 位置 | 内容 |
|---|---|
| `Capslate/Core/` | 和系统无关的逻辑：语言表、翻译源调用、OCR 断行合并、驼峰/蛇形、数据模型 |
| `Capslate/Platform/` | Windows 相关：设置与加密存储、全局快捷键、剪贴板、划词、框选截图、识字（PaddleOCR + Windows 自带）、开机启动、主题与毛玻璃 |
| `Capslate/UI/` | 翻译窗口、设置窗口 |
| `Capslate/App.xaml.cs` | 程序入口、托盘、各功能的串联 |
| `Capslate/SelfTest.cs` | 构建时在 Windows 机器上自动跑的自检（`Capslate.exe --self-test <目录>`） |
| `Capslate.Tests/` | 核心逻辑的单元测试 |
