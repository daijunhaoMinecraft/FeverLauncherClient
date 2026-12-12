# AGENTS.md — FeverLauncherClient

给 AI 编码助手和贡献者的项目指南。

## 项目概览

- **类型**：WPF 桌面应用（`WinExe`），**.NET Framework 4.8**，旧式（非 SDK 风格）`.csproj`，用 `packages.config` 管理 NuGet 依赖，包放在 `../packages`。
- **UI 库**：iNKORE.UI.WPF.Modern（Fluent / WinUI 风格）。XAML 命名空间：`ui` 对应 `http://schemas.inkore.net/lib/ui/wpf/modern`，`ikw` 对应 `http://schemas.inkore.net/lib/ui/wpf`。
- **其他依赖**：Newtonsoft.Json、ZstdSharp。
- **数据目录**：`%LOCALAPPDATA%\FeverLauncher\`（文件夹名见 `MpayOptions.AppDataFolderName`），里面有 `settings.json`、账号、安装记录、下载任务和 `logs/`。

## 目录结构

| 目录 | 职责 |
| --- | --- |
| `Auth/` | mpay 登录与鉴权（`MpayAuthService`） |
| `Common/` | `ObservableObject`、`RelayCommand`、`AsyncRelayCommand`、`AppDialog`、转换器、互操作代码 |
| `Models/` | 数据模型 |
| `Services/` | 业务服务（单例为 `Instance`）、导航（`NavigationService` + `Routes`）、主题、日志 |
| `ViewModels/` | 页面 ViewModel |
| `Views/` | 页面（`UserControl`）与对话框 |

## 约定

- **语言版本**：默认 C# 7.3。不要用 switch 表达式、`is not`、目标类型 `new()`、record、可空引用类型等新语法。
- **MVVM**：ViewModel 继承 `ObservableObject`，用 `SetProperty` 更新属性；命令用 `RelayCommand` 或 `AsyncRelayCommand`，不引入额外的 MVVM 包。
- **新增文件必须手动加进 `FeverLauncherClient.csproj`**：`.cs` 用 `<Compile>`；XAML 用 `<Page>`，对应的 `.xaml.cs` 要设置 `DependentUpon`。
- **新增页面**：先在 `Routes` 加路由常量，在 `App.OnStartup` 里 `navigation.Register(...)`，再在 `MainWindow.xaml` 加 `NavigationViewItem`（`Tag` 填路由键）。页面创建后会被缓存，不会重复创建。
- **主题**：颜色一律用 `{DynamicResource ...}` 主题画刷，比如 `TextFillColorPrimaryBrush`、`SystemFillColorCriticalBrush`、`CardBackgroundFillColorDefaultBrush`，不要写死颜色，这样亮色和暗色主题都能正常显示。
- **UI 文案**：用中文。代码注释和 XML 文档注释用英文。
- **线程**：服务事件可能在后台线程触发，更新 UI 集合前要切回 Dispatcher。

## 日志规范（`Services/LogService.cs`）

- 统一使用静态类 `Log`：`Log.Trace/Debug/Info(source, message)`，`Log.Warn/Error/Fatal(source, message, exception)`。
- **不要再用 `Debug.WriteLine` 或 `Console.WriteLine`**，`Log` 内部已经会转发到调试输出。
- `source` 用简短的 PascalCase 模块名，例如 `Download`、`Auth`、`Launch`、`Settings`、`Navigation`。日志页面按这个字段筛选来源，所以同一个模块要保持一致。
- 等级怎么选：
  - `Trace`：高频细节，比如分块进度。Release 构建默认不记录。
  - `Debug`：排查问题用的流程信息。
  - `Info`：用户能感知的关键事件，比如启动、登录成功、开始或完成下载、启动游戏。
  - `Warning`：可以恢复的问题，比如重试、登录失效、读取到的配置无效。
  - `Error`：操作失败。必须把 `Exception` 一起传进去。
  - `Fatal`：未处理的异常或进程即将退出。
- `catch` 块里记日志时传异常对象（`Log.Error("X", "保存失败", ex)`），不要只拼接 `ex.Message`。
- **禁止记录敏感信息**：token、ticket、密码、cookie、完整的登录响应和设备密钥都不能记。必要时只记录长度，或者打码后的前后几位。
- 日志按天写到 `%LOCALAPPDATA%\FeverLauncher\logs\yyyy-MM-dd.log`，保留 14 天；内存里最多保留 5000 条，供“日志”页面显示。
- 应用启动时调用 `Log.Initialize()`，退出时调用 `Log.Shutdown()`，都在 `App.xaml.cs` 里，并已注册全局未处理异常的日志记录。

## 构建

- 用 Rider、Visual Studio 或 MSBuild 打开 `FeverLauncherClient.slnx` 构建，先还原 NuGet 包。
- 不要用 `dotnet build`：这是旧式（非 SDK 风格）的 .NET Framework WPF 项目，dotnet CLI 不会执行 XAML 编译（MarkupCompile），不会生成 `App.g.cs` 等文件，结果会报 `CS0115: 没有找到适合的方法来重写`。命令行请用 VS 自带的 MSBuild，例如：`"<VS安装目录>\MSBuild\Current\Bin\MSBuild.exe" FeverLauncherClient\FeverLauncherClient.csproj -restore`。
- 目前没有测试项目；改动后至少要能编译通过，并手动打开相关页面检查一遍。
