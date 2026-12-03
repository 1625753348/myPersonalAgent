# myPersonalAgent · 工作清单

面向个人的 Windows 项目与 AI Agent 工作台。把项目、待办、过程记录和 Agent 对话放进同一个窗口，可以在项目里用 `@Codex` 或 `@WorkBuddy` 派发任务，回看执行结果。

![工作清单的项目总览、待办统计和 Agent 对话](docs/worklist-preview.png)

项目列表、详情、统计和办公室采用半透明底色与留白分区，让背景光效自然透出。当前选中的项目会以侧边亮线标记，聊天输入框聚焦时会显示主题色边缘。

## Agent 办公室

打开一个项目，切换到 **办公室**。项目群里的每位 Agent 都有一个小钢铁侠工位，Codex 胸口是 `>_` 终端标识，WorkBuddy 胸口是应用图标。

![Agent 办公室示例，展示 Codex 和 WorkBuddy 的小钢铁侠工位](docs/agent-office-preview.png)

- **查看状态**：工位显示待命、执行中、已完成、失败或已停止。Agent 执行任务时，显示器会亮起。
- **派发任务**：点击员工回到项目群聊，输入框会自动带上 `@成员名`。
- **添加成员**：点击空工位，可为当前项目添加 Agent。

## 启动加载页

应用启动时，钢铁侠胸口的反应堆亮起，环形光效逐层展开。开场动画结束后，进入主界面。

![启动加载页截图，钢铁侠胸口亮起青色反应堆和环形光效](docs/startup-preview.png)

## 功能

- **项目管理** — 按项目整理待办、截止日期和过程记录，可为项目设置本地工作目录。
- **Agent 群聊** — 每个项目可以配置多个 Agent。发送消息时用 `@` 指定执行者，聊天区会显示执行状态和结果。
- **Codex 原生会话** — 从工作清单发出的任务可以在 Codex 客户端查看。原会话被其他进程占用时，应用会从已有历史分出新会话继续。
- **WorkBuddy Code** — 通过 WorkBuddy Code CLI 派发，执行结果回到工作清单的项目群聊。
- **历史导入与备份** — 可以导入本机已有的 Codex 和 WorkBuddy 对话，项目数据和主题偏好保存在本地，支持 JSON 备份。
- **可调整布局** — 支持拖动分栏、折叠面板、专注阅读和文字缩放。内置冰蓝、霓虹青绿、霓虹紫红三套主题，钢铁侠背景与反应堆光效会随主题换色。

## 本地运行

在 Windows 上安装 .NET 10 SDK，然后在仓库目录运行：

```powershell
dotnet run --project WorkList.csproj
```

要派发任务，先在本机安装并登录对应的 Codex 或 WorkBuddy Code CLI。在工作清单里新建项目，添加 Agent 后即可发送任务。

生成 Windows x64 独立可执行文件：

```powershell
dotnet publish WorkList.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o 发布
```

## 背景图片

钢铁侠背景取自 Sweezy Wallpapers，界面中的动态光效由 WPF 绘制。[原图](https://cdn.sweezy-wallpapers.com/wallpapers/f0c93747-1ef1-4014-815c-1d524fd1be64/iron-man-minimalist-dark-arc-reactor-glow-desktop-wallpaper.jpg)
