# OpenSV C# 引擎

**简体中文** | [English](README.en.md) | [日本語](README.ja.md) | [한국어](README.ko.md)

命令行程序和 [RynthV](../RynthV.CSharp/README.md) 共用 .NET 10 的 OpenSV.Engine。训练使用保留的 [Python / PyTorch 后端](../training/README.md)，推荐先按[训练教程](../Docs/TRAINING.md)安装和验证。

## 命令

~~~sh
dotnet build OpenSV.CSharp/OpenSV.CSharp.csproj -c Release
dotnet OpenSV.CSharp/bin/Release/net10.0/opensv-cs.dll --help
~~~

| 子命令 | 作用 |
| --- | --- |
| inspect、dnni-run | 查看模型、运行独立网络 |
| acoustic-features、vocoder | 生成声学特征和从 72 通道输入合成音频 |
| dataset check | 检查 SVP 或 VSQX 和 WAV 的基本格式 |
| dataset condition、dataset capture | 生成模型和条件数据，供后端准备训练材料 |
| train、train-components | 通过 --python 选择解释器，启动 Python 后端 |
| voice-export、render | 写入新 NOFS 或单声道 float WAV，目标文件不可已存在 |

应用仅处理可直接读取的模型。训练和单声道渲染入口适合已经合并引用组、声像居中的单声部工程。需要逐轨声库、混音、曲线和实时试听时使用 RynthV。

`voice-export` 使用可读 NOFS 或 SVPK 作模板时，按原声学模型记录替换权重，保留记录顺序和已有索引，按长度变化更新偏移。使用 DNNI 目录时生成平面 NOFS。需要用户数据库部署时请看[侧载说明](../Docs/SIDELOAD.md)。

## 代码结构

根目录的 `Program.cs` 与 `Options.cs` 提供命令行入口。`Engine/OpenSV.Engine.csproj` 是命令行与 RynthV 共用的程序集。

| 目录 | 从哪里读起 |
| --- | --- |
| [Engine/IO](Engine/IO) | `Voice.cs` 读写声库，`Samples.cs` 生成训练材料，`Wave.cs` 和 `TensorFile.cs` 处理文件 |
| [Engine/Linguistics](Engine/Linguistics) | `Score.cs` 读取谱面，`Pronunciation.cs`、`Phones.cs` 和 `Timing.cs` 处理发音与时长 |
| [Engine/Runtime](Engine/Runtime) | [Network.cs](Engine/Runtime/Network.cs) 执行网络，`FrameStream.cs` 管理分块状态。双向循环层需要完整上下文 |
| [Engine/Synthesis](Engine/Synthesis) | 从 `Acoustic.cs` 的声学特征到 `Vocoder.cs` 的波形。对应的 `*Stream.cs` 保留跨块历史，在最后一块处理片段边缘 |

调整推理算子时，可对照 [PyTorch 网络实现](../training/opensv_train/network.py) 和 [声码器](../training/opensv_train/vocoder.py)。新增引擎子目录时请同步检查 [Windows 发布脚本](../RynthV.CSharp/publish.ps1) 中的源码清单。

本目录保留 [GPL-3.0-only 许可](LICENSE)。仓库不提供第三方模型和训练数据。
