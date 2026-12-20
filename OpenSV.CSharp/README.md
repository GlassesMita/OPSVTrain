# OpenSV C# 引擎

命令行程序和 [RynthV](../RynthV.CSharp/README.md) 共用 .NET 10 的 OpenSV.Engine。训练使用保留的 [Python / PyTorch 后端](../training/README.md)，推荐先按[训练教程](../TRAINING.md)安装和验证。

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

`voice-export` 使用可读 NOFS 或 SVPK 作模板时，按原声学模型记录替换权重，保留记录顺序和已有索引，按长度变化更新偏移。使用 DNNI 目录时生成平面 NOFS。需要用户数据库部署时请看[侧载说明](../SIDELOAD.md)。

## 代码结构

- Engine/OpenSV.Engine.csproj 引用本目录的共享实现。Program.cs 与 Options.cs 提供命令行入口。
- Network.cs 和 FrameStream.cs 负责完整与分块执行。分块计算保留卷积历史和递归状态。双向循环层需要先获得完整上下文。
- AcousticStream.cs、VocoderStream.cs 和 ResidualStream.cs 在同一时钟下传递声学特征、激励、噪声与滤波结果。完整片段的边缘会在最后一块输出时收尾。

本目录保留 [GPL-3.0-only 许可](LICENSE)。仓库不提供第三方模型和训练数据。
