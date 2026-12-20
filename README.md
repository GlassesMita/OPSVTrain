# OPSVTrain

本仓库把 OpenSV 的 C# 引擎、Python / PyTorch 训练工具和 RynthV Windows 编辑器放在一起。可以先在 CPU 上跑通两步训练，再换成自己的底模和录音。构建和训练不要求安装 Rust、Cargo 或 uv。

**让 Agent 帮你做声库**，可以[一次提交全部要求](WORKFLOW.md#一次提交全部要求)，也可以[分四轮对话](WORKFLOW.md#分四轮对话)，逐步检查打标和试听效果。开发环境支持 `/goal` 时，可直接复制目标模板。支持 Subagent 时，还可以让多个 Agent [并行检查环境、素材和附件](WORKFLOW.md#subagent-并行分工)。

Agent 可以直接使用你给的图片，也可以按你的要求自行搜索、下载和导入头像及透明 PNG 立绘，并按你的条件整理许可。见 [Agent 操作说明](AGENTS.md)和[脱敏实测环境](TEST_ENVIRONMENT.md)。

你需要可读且有权使用的完整底模、自己的干声和同步谱面或逐音节歌词。若希望重启 SV 就能选到声库，还需要兼容的带索引底模和支持本地用户声库的编辑器。请看[侧载说明](SIDELOAD.md)。

手动操作见[完整训练教程](TRAINING.md)、[训练工具手册](training/README.md)和 [RynthV 操作指南](RynthV.CSharp/README.md)。

## 快速开始

安装 64 位 Python 3.13、.NET 10 SDK 和 Git。以下命令在 Windows 和 Linux 使用相同的参数。若系统的 Python 命令为 `python3`，请相应替换。

~~~sh
git clone https://github.com/GlassesMita/OPSVTrain.git
cd OPSVTrain
python scripts/session.py setup
~~~

安装脚本构建 C# 命令行工具，在 `training/.venv` 创建隔离的 Python 环境，首次运行需下载依赖。自检用程序生成的微型模型和两组数值特征训练两步，再让 C# 重新载入结果并核对验证误差。看到 `PASS` 后，按[工作流](WORKFLOW.md#agent-执行步骤)继续打标。自检不会训练出可演唱的完整声库。

## 使用自己的材料

1. 准备完整 OpenSV 底模、独唱干声 WAV、同步的单轨 SVP 或 VSQX，以及必要的发音词典。只有干声和歌词时，先用 [label 生成可编辑的 SVP 草稿](WORKFLOW.md)并核对。
2. 运行下方命令打开本机训练页面，或按照[分步命令行教程](TRAINING.md)先准备数据，再试听切片、训练、续训和导出。
3. 训练产生的声库和数据放在本机。建议用仓库外的目录保存素材与工作目录。

~~~sh
python scripts/train.py gui
~~~

仓库只提供源码、说明和自行生成的数值演示。没有预训练权重、录音、歌词库、第三方曲谱、商业声库或发音词典。公开仓库时先读[发布前检查](PUBLISHING.md)。声库及素材的许可与本仓库的代码许可分开管理。

## 在编辑器中使用

`trained.nofs` 可以直接用 OpenSV.CSharp 的 `render --voice` 或 RynthV 的“歌声合成”面板加载，不需要安装器。若要把本地声库目录交给支持用户声库的外部编辑器，见[侧载说明](SIDELOAD.md)：它给出通用目录结构、准备显示名和厂牌的方法、许可与图片的处理、验证步骤，以及已脱敏的坑位清单。本仓库不提供编辑器补丁、注册数据或第三方声库。

## 项目入口

| 目录 | 功能 |
| --- | --- |
| [scripts](scripts) | 环境安装、自检、数据准备、训练、导出、声库元数据/侧载目录准备及发布检查 |
| [training](training) | Python 训练后端、本地网页、音频切分和可微声码器 |
| [OpenSV.CSharp](OpenSV.CSharp) | .NET 10 声学模型、声码器、词典和文件命令 |
| [RynthV.CSharp](RynthV.CSharp) | WPF 编辑器、流式试听、重录、逐轨声库、MIDI 和混音 |

命令行训练可独立构建。Windows 上编译整个解决方案可运行下列命令。

~~~powershell
dotnet build RynthV.CSharp/RynthV.slnx -c Release -warnaserror
.\RynthV.CSharp\Desktop\bin\Release\net10.0-windows\RynthV.exe
~~~

[持续集成](.github/workflows/ci.yml)配置 Windows 与 Linux 两个平台的 CPU 训练自检，以及 Windows 桌面编译。工作流使用生成的数值输入，无需配置私有素材或访问密钥。

## 来源与许可

项目沿用 [GPL-3.0-only](LICENSE)。OpenSV 引擎与训练包源自 [MetaMikuAI/OpenSV](https://github.com/MetaMikuAI/OpenSV) 0.3.0。RynthV 派生代码保留 [MIT 声明](RynthV.CSharp/LICENSE-RynthV.txt)。详见[来源和改动说明](NOTICE.md)。
