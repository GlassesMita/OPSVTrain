# OPSVTrain

**简体中文** | [English](README.en.md) | [日本語](README.ja.md) | [한국어](README.ko.md) &nbsp; [![构建与 CPU 训练](https://github.com/GlassesMita/OPSVTrain/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/GlassesMita/OPSVTrain/actions/workflows/ci.yml)

[![仅排错手记不向 Anthropic 授权](https://img.shields.io/badge/Field_note_only-No_Anthropic-b33a32)](Docs/NOTICE.md#排错手记的许可范围)

[快速开始](#快速开始) · [Agent 工作流](Docs/WORKFLOW.md) · [训练教程](Docs/TRAINING.md) · [训练手册](training/README.md) · [侧载](Docs/SIDELOAD.md) · [RynthV](RynthV.CSharp/README.md) · [实测记录](Docs/TEST_ENVIRONMENT.md)

本仓库把 OpenSV 的 C# 引擎、Python / PyTorch 训练工具和 RynthV Windows 编辑器放在一起。可以先在 CPU 上跑通两步训练，再换成自己的底模和录音。构建和训练不要求安装 Rust、Cargo 或 uv。

**让 Agent 帮你做声库**，可以[一次提交全部要求](Docs/WORKFLOW.md#一次提交全部要求)，也可以[分四轮对话](Docs/WORKFLOW.md#分四轮对话)，逐步检查打标和试听效果。开发环境支持 `/goal` 时，可直接复制目标模板。支持 Subagent 时，还可以让多个 Agent [并行检查环境、素材和附件](Docs/WORKFLOW.md#subagent-并行分工)。

Agent 可以直接使用你给的图片，也可以按你的要求自行搜索、下载和导入头像及透明 PNG 立绘，并按你的条件整理许可。见 [Agent 操作说明](AGENTS.md)和[脱敏实测环境](Docs/TEST_ENVIRONMENT.md)。

你需要可读且有权使用的完整底模、自己的干声和同步谱面或逐音节歌词。若希望重启 SV 就能选到声库，还需要兼容的带索引底模和支持本地用户声库的编辑器。请看[侧载说明](Docs/SIDELOAD.md)。

手动操作见[完整训练教程](Docs/TRAINING.md)、[训练工具手册](training/README.md)和 [RynthV 操作指南](RynthV.CSharp/README.md)。

## 快速开始

安装 64 位 Python 3.13、.NET 10 SDK 和 Git。以下命令在 Windows 和 Linux 使用相同的参数。若系统的 Python 命令为 `python3`，请相应替换。

~~~sh
git clone https://github.com/GlassesMita/OPSVTrain.git
cd OPSVTrain
python scripts/session.py setup
~~~

安装脚本构建 C# 命令行工具，在 `training/.venv` 创建隔离的 Python 环境，首次运行需下载依赖。自检用程序生成的微型模型和两组数值特征训练两步，再让 C# 重新载入结果并核对验证误差。看到 `PASS` 后，按[工作流](Docs/WORKFLOW.md#agent-执行步骤)继续打标。自检不会训练出可演唱的完整声库。

## 使用自己的材料

1. 准备完整 OpenSV 底模、独唱干声 WAV、同步的单轨 SVP 或 VSQX，以及必要的发音词典。只有干声和歌词时，先用 [label 生成可编辑的 SVP 草稿](Docs/WORKFLOW.md)并核对。
2. 运行下方命令打开本机训练页面，或按照[分步命令行教程](Docs/TRAINING.md)先准备数据，再试听切片、训练、续训和导出。
3. 训练产生的声库和数据放在本机。建议用仓库外的目录保存素材与工作目录。

~~~sh
python scripts/train.py gui
~~~

仓库只提供源码、说明和自行生成的数值演示。没有预训练权重、录音、歌词库、第三方曲谱、商业声库或发音词典。公开仓库时先读[发布前检查](Docs/PUBLISHING.md)。声库及素材的许可与本仓库的代码许可分开管理。

## 在编辑器中使用

`trained.nofs` 可以直接用 OpenSV.CSharp 的 `render --voice` 或 RynthV 的“歌声合成”面板加载，不需要安装器。若要把本地声库目录交给支持用户声库的外部编辑器，见[侧载说明](Docs/SIDELOAD.md)：它给出通用目录结构、准备显示名和厂牌的方法、许可与图片的处理、验证步骤，以及已脱敏的坑位清单。本仓库不提供编辑器补丁、注册数据或第三方声库。

## 项目入口

| 目录 | 功能 |
| --- | --- |
| [Docs](Docs) | 训练工作流、侧载指南、排错手记、发布检查和许可说明 |
| [scripts](scripts) | 环境安装、自检、数据准备、训练、导出、声库元数据/侧载目录准备及发布检查 |
| [training](training) | Python 训练后端、本地网页、音频切分和可微声码器 |
| [OpenSV.CSharp](OpenSV.CSharp) | .NET 10 声学模型、声码器、词典和文件命令 |
| [RynthV.CSharp](RynthV.CSharp) | WPF 编辑器、流式试听、重录、逐轨声库、MIDI 和混音 |

命令行训练可独立构建。Windows 上编译整个解决方案可运行下列命令。

~~~powershell
dotnet build RynthV.CSharp/RynthV.slnx -c Release -warnaserror
.\RynthV.CSharp\Desktop\bin\Release\net10.0-windows\RynthV.exe
~~~

## 二次开发

追踪训练流程可从 [session.py](scripts/session.py) 的工作目录状态开始，再看 [prepare.py](training/opensv_train/prepare.py) 如何按谱切片。录音与音符的偏差检查在 [pitch_check.py](training/opensv_train/pitch_check.py)。[本机网页入口](training/opensv_train/gui.py) 处理 HTTP 请求，[gui_jobs.py](training/opensv_train/gui_jobs.py) 管理任务、子进程和停止请求。

| 需要理解的计算 | 实现与对照 |
| --- | --- |
| 网络算子、卷积边界与 GRU 门控 | [PyTorch](training/opensv_train/network.py) 和 [C#](OpenSV.CSharp/Engine/Runtime/Network.cs) |
| 72 维声学特征怎样变成波形、频谱损失怎样反传 | [可微声码器](training/opensv_train/vocoder.py) 和 [C# 合成模块](OpenSV.CSharp/Engine/Synthesis) |
| 教师与学生的音素嵌入和归一化如何对应 | [子网络蒸馏](training/opensv_train/components.py) 和 [数值测试](scripts/test_model_math.py) |

先按快速开始完成安装。以下命令中的 `python` 指 `training/.venv` 中的解释器。Windows 可直接使用 `training/.venv/Scripts/python.exe`，Linux 可用 `training/.venv/bin/python`。

~~~sh
python -m unittest discover -s scripts -p "test_*.py"
~~~

需要单独调试某个算子时，可以在开发环境中安装 pytest，复用同一套测试。训练用户无需安装它。

~~~sh
python -m pip install "pytest>=8,<10"
python -m pytest -q scripts
python -m pytest -q scripts/test_model_math.py -k gru
~~~

[持续集成](.github/workflows/ci.yml)在 Windows 和 Linux 上运行 CPU 自检和 pytest，并在 Windows 构建桌面端。默认测试使用程序生成的数据。带索引底模的可选导出检查见[实测说明](Docs/TEST_ENVIRONMENT.md)。

## 来源与许可

软件沿用 [GPL-3.0-only](LICENSE)。OpenSV 引擎与训练包源自 [MetaMikuAI/OpenSV](https://github.com/MetaMikuAI/OpenSV) 0.3.0。RynthV 派生代码保留 [MIT 声明](RynthV.CSharp/LICENSE-RynthV.txt)。详见[来源和改动说明](Docs/NOTICE.md)。

[排错手记《为什么第五句慢了近一秒》](Docs/TIMING_CASE.md)及其译文单独授权。手记不授权 Anthropic, PBC 及其关联实体为自身目的使用。手记许可不限制普通用户选择工具。[项目助手规则](CLAUDE.md)另行约定 Claude Code 和 Claude 系列模型默认拒绝请求。
