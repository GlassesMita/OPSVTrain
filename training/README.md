# 用自己的录音训练 OpenSV 声库

**简体中文** | [English](README.en.md) | [日本語](README.ja.md) | [한국어](README.ko.md)

下面的命令都在仓库根目录运行。C# 负责准备声学条件、导出声库和渲染试听。Python 和 PyTorch 负责切分干声、对齐、训练、验证和保存检查点。

训练需要一个兼容的底模，仓库不附带声库、录音或发音词典。先用合成数据验证环境，再放入有权使用的底模和录音。

修改代码前可先读[二次开发入口与测试命令](../README.md#二次开发)。[开发机训练配置与耗时](../Docs/TEST_ENVIRONMENT.md#开发机训练配置与耗时)提供本地 CPU 短训参考。

## 安装与检查

安装 .NET 10 SDK 和 64 位 Python。建议 Python 3.13，最低 3.11，需包含 venv 和 pip。如果系统只有 python3 命令，请用它替换下文的 python。

~~~sh
python scripts/setup.py --cpu
python scripts/train.py smoke
~~~

安装脚本编译 Release 版 opensv-cs，并在 training/.venv 安装本地 Python 包和依赖。无需手动激活虚拟环境。首次安装需要下载依赖。smoke 在 CPU 上使用随机生成的小模型训练两步，再用 C# 读取导出的模型检查验证误差。它可以检查安装和模型读写，实际干声训练还取决于底模和材料。

看到 `PASS: 2 CPU training steps` 表示小模型的训练、导出和验证均已通过。默认会清理生成的合成材料。要检查小模型的报告和中间文件，可使用 `python scripts/train.py smoke --output runs/smoke`，目录需为空或尚未创建。

其他安装方式按需选择一种。

| 运行环境 | 安装命令 | 训练参数 |
| --- | --- | --- |
| Windows 或 Linux 纯 CPU | `python scripts/setup.py --cpu` | `--device cpu` |
| NVIDIA GPU，示例使用 CUDA 12.8 轮子 | `python scripts/setup.py --torch-index https://download.pytorch.org/whl/cu128` | `--device cuda` |
| Apple Silicon，PyTorch 支持 Metal | `python scripts/setup.py` | `--device mps` |
| 本地已有完整依赖轮子 | `python scripts/setup.py --wheelhouse ./wheels` | 取决于本地 PyTorch |

直接运行 setup.py 使用 pip 的默认源。指定 PyTorch 索引时，请按显卡驱动、系统和 Python 版本选择对应的安装包。使用 `--cpu` 或 `--torch-index` 时，脚本先从指定索引安装 PyTorch，再按相同版本补全依赖。安装结束会检查依赖并打印 PyTorch 版本。

离线安装时，目录需包含与目标平台和 Python 匹配的 torch、numpy、scipy、praat-parselmouth、所有间接依赖及构建依赖，包括 setuptools 77.0.3 或更新版本、wheel 和 packaging。`--wheelhouse` 仅控制 pip，仍需安装完整的 .NET 10 SDK。保留的 uv.lock 可供 uv 用户参考，pip 按 pyproject.toml 安装。

## 准备材料

1. 底模支持包含已解码模型的 SVPK、NOFS，或同时含 base_model.dnni、timing_model.dnni、pitch_model.dnni 的目录。加密 SVDB 不受支持。
2. 录音使用单人干声 WAV，建议单声道，无伴奏、混响、和声或削波。支持 8 至 192 kHz，双声道会取平均，每个 WAV 最长 11 分钟。
3. 工程使用与录音对应的 SVP 或 VSQX 3／4。仅保留一条启用的歌声轨，把引用组合并进主音符组，去掉重叠音符。最后一个音符须在 599.9 秒内结束。准备至少两个独立、有声且不重复的片段，片段间留出休止，供训练和验证分别使用。
4. 为每个音符填写底模支持的音素，或提供发音词典。单独的连音和延音符号应补全歌词或音素。语言必须匹配底模，默认 mandarin。带歌词的工程可用 --dictionary 指定自定义 JSON 或配套词典目录。

例如，下面的 JSON 将单字映射到一个音节，音节内用空格分隔音素。请按底模实际音素表修改。

~~~json
{"languages":{"mandarin":{"妈":["m a"],"啊":["a"]}}}
~~~

### 工程和词典的读取规则

- SVP 以 UTF-8 读取。`time.tempo` 的首个位置应为 0，后续位置严格递增，速度为正。每个 `mainGroup.notes` 音符需要有效的 `onset`、正数 `duration`、0 到 127 之间的 `pitch`，以及 `lyrics` 或 `phonemes`。一个四分音符对应 705600000 个时间单位。处理时会应用主组偏移和移调。
- VSQX 转换会读取速度、预备小节、音符和歌词。请同时提供词典。单独的试听工程只接受 SVP。
- 只要有一个音符缺少显式音素，就需要词典。音符自身的 `phonemes` 优先于词典。JSON 中每个词条对应非空音节数组，数组中的每个字符串是一个音节。若需补充已有词典，可在 JSON 顶层加 `"base": "lexicon"`，该目录相对于 JSON 文件解析。
- `--language` 使用底模的语言标识。浏览器可选普通话和日语。命令行也可以指定其他底模支持的语言。仅添加词典无法为模型新增语言或音素。

下表仅说明使用目录词典时的文件布局。显式音素和不引用目录的自定义 JSON 均可独立使用。

| 语言标识 | 目录中的文件和词条约定 |
| --- | --- |
| `mandarin` | `mandarin-xsampa-dict.txt` 和 `cedict.txt`。拼音输入可带声调数字 |
| `japanese` | `japanese-romaji-dict.txt`。平假名、片假名转换表可选 |
| `english` | `english-arpabet-phones.txt` 和 `cmudict-07b.txt`。读音有歧义时请明确填音素 |
| `cantonese` | `cantonese-xsampa-phones.txt`、`cantonese-xsampa-dict.txt`、`cedict-canto.txt`。可填粤拼或词典收录的汉字 |
| `spanish` | `spanish-xsampa-phones.txt` 和 `spanish-xsampa-dict.txt`。按最长匹配拆分 |
| `korean` | `korean-xsampa-phones.txt` 和 `korean-xsampa-dict.txt`。输入罗马化音节，音节间使用空格 |

## 通过浏览器训练

~~~sh
python scripts/train.py gui
~~~

服务仅监听本机。使用 `--no-browser` 可从终端复制访问地址，`--port` 可以指定端口。保留完整访问地址中的临时令牌，不要把它贴到公开日志。

1. 选择“干声 WAV ＋ SVP／VSQX 工程”，填写底模路径。每条材料分别填干声、对应工程和偏移，使用“添加一组材料”继续添加。相对路径以启动脚本的工作目录为准。路径输入框中无需加引号。
2. 为工作目录指定一个尚未创建的路径，如 `runs/gui-session`。材料路径应位于工作目录之外。展开“引擎与发音词典”，检查自动填入的引擎，点击“检查引擎”。根据工程填写词典路径。
3. 选择材料语言和训练设备。首次可在“高级设置”将目标单位改成步数，先训练两步。按轮数训练时，一轮包含每个训练片段各一次，累计目标为轮数乘以训练片段数后向上取整，验证片段不计入。
4. 点击“检查并切分”。阅读警告，逐个试听开头、结尾和有告警的片段，核对是否截断字头、吞掉尾音或对错歌词。有问题时先修正录音、工程或偏移，再重新检查。
5. 勾选确认材料对应后开始训练。需要额外试听时，提前填写一份 SVP 工程，可单独指定试听语言和词典。训练结束后，工作目录会出现带时间戳的 NOFS。填写了试听工程且渲染成功时，还会生成同名 WAV。
6. 中途停止时点击“保存并停止”，等状态更新后再退出。关闭页面不会停止任务。之后从终端按 Ctrl+C 退出服务。续训时填写原工作目录，增加累计步数或轮数，选择“从工作目录续训”。

已有干声数据集可用“已有干声数据集”入口。选择 `dataset.json`，沿用生成该清单时的底模，新建单独的工作目录。清单须为版本 1 的 `audio` 数据集，至少各有一个训练和验证片段，同目录须保留 `base_model.dnni`、`pitch_model.dnni` 以及清单引用的全部特征和音频文件。请勿选择单独的检查点或 smoke 生成的特征数据集。

这个入口直接读取已对齐的切片。每个切片必须是与声码器采样率相同的单声道 RIFF WAV，编码为 float32、PCM16 或 PCM24。采样点数须等于音高帧数乘以声码器的每帧采样数。若只有原始干声，请从材料准备开始，避免用整段录音替换切片。

## 通过命令行训练

### 先检查切片，再开始训练

以下命令使用虚构文件名，请替换为自己的文件。若每个音符已有音素，可省略 `--dictionary`。路径包含空格时，在命令行中用双引号括起来。

~~~sh
python scripts/train.py prepare --voice data/base.nofs --project data/song.svp --audio data/song.wav --dictionary data/phones.json --language mandarin --output runs/review --align
~~~

`prepare` 只准备材料，不做优化或导出。打开 `runs/review/dataset/preparation.json`，阅读 `warnings`、`errors`，确认 `train_samples`、`validation_samples` 均大于零。按 `segments` 中的编号播放 `segment-0001.wav` 等文件。多组材料的片段位于 `source-001` 等子目录。若发现错位，应修正后换一个工作目录重新准备。

多组任务在汇总时才分配验证组。子目录的报告可能显示 `validation_samples` 为零，最终数量请看 `dataset/preparation.json`，每个片段的最终归属见 `dataset/dataset.json`。

检查通过后，指向同一个工作目录开始首次训练。命令会核对原始底模、已准备的声学模型、声码器及数据集清单。此时无需检查点，也无需重新传入工程、录音或词典。

~~~sh
python scripts/train.py run --prepared --voice data/base.nofs --output runs/review --steps 100 --device cpu
~~~

`--prepared` 只用于已准备、尚未开始优化的任务。有 `run/latest.pt` 时使用 `--resume`。传给 `prepare` 的训练选项会作为首次训练默认值，`run --prepared` 可在此时更改学习率、设备和训练范围。需要重新切分时，请从 `prepare` 开始，使用新的目录。

### 确认材料可靠后直接完成全部步骤

下面的命令使用新目录，一次完成准备、训练、导出和试听。第一次可将 `--steps` 改为 2 检查流程。两步结果只用于排查运行环境。

~~~sh
python scripts/train.py run --voice data/base.nofs --project data/song.svp --audio data/song.wav --dictionary data/phones.json --language mandarin --output runs/song --steps 100 --device cpu
~~~

### 可选的两阶段训练

本例将前 20 步用于训练说话人和风格向量，其余 80 步用于微调声学网络。`--steps` 表示两个阶段合计的目标步数。`--embed-lr` 只在第一阶段生效，切换到声学网络时改用 `--lr`。两个阶段共享同一个验证集和检查点记录。以下数值用于说明开关，实际设置应结合验证结果和试听调整。

~~~sh
python scripts/train.py run --voice data/base.nofs --project data/song.svp --audio data/song.wav --dictionary data/phones.json --output runs/staged --scope acoustic --steps 100 --embed-steps 20 --embed-lr 0.003 --lr 0.000001
~~~

已有 `prepare` 结果时，可在首次 `run --prepared` 上添加相同的阶段参数。若只想训练向量，全程使用 `--scope embeddings`，不要同时指定 `--embed-steps`。命令行和页面的默认声学训练均不启用两阶段模式。

### 命令行参数速查

| 参数 | 用法 |
| --- | --- |
| --voice | 兼容的底模文件或已解码模型目录。首次训练和续训均需要 |
| --project 和 --audio | 单组材料的工程和 WAV。成对提供 |
| --pairs | 使用一份 UTF-8 JSON 清单传入 1 至 100 组材料，替代单组参数及 --offset |
| --output | 准备或直接训练时为尚未创建的工作目录。复用切片或续训时为已有目录 |
| --language 和 --dictionary | 指定语言和词典，使用同一套设置完成准备和试听 |
| --offset 0.35 | WAV 里的演唱比工程晚 0.35 秒。负值表示更早。默认 0，范围为 −600 到 600 秒 |
| --align | 使用 DTW 细化音素边界。浏览器流程默认开启 |
| --scope embeddings | 仅微调说话人和风格向量。默认 acoustic 微调声学网络 |
| --steps 100 --seconds 1800 | 累计步数和本次训练秒数上限，先达到的生效 |
| --device cpu | 可选 cpu、cuda、mps。MPS 的可微声码器损失在 CPU 上计算 |
| --threads 4 | PyTorch CPU 线程数，至少 1 |
| --save-every 25 | 每 25 步执行验证和保存。开始时、训练结束时也会验证 |
| --lr | 学习率大于 0 且小于 1。干声训练中，acoustic 默认 0.000001，embeddings 默认 0.003 |
| `--embed-steps` | 向量预热步数，默认 0。`scripts/train.py` 和 `scripts/session.py` 支持 `auto`，按预算选取最多 10 步，续训沿用原值。具体规则见[训练教程](../Docs/TRAINING.md#5-第一次正式训练) |
| --embed-lr | 第一阶段学习率，默认 0.003，范围大于 0 且小于 1。未启用向量预热时应省略，续训也一样 |
| --prepared | 读取 prepare 的结果开始训练，无需检查点 |
| --resume | 读取原工作目录中的输入记录、数据集和最近检查点 |
| --preview data/other.svp | 用另一份 SVP 试听。默认渲染第一份材料的标准化工程 |
| --no-preview | 导出 NOFS 后跳过试听 |
| --engine 路径 | 选择其他 opensv-cs 可执行文件，也可以设置 OPENSV_ENGINE |
| --python 路径 | 指定已有完整训练依赖的 Python 解释器 |

### 多组录音

多组材料可以保存为 data/pairs.json。清单中的相对路径以该清单所在目录为基准。多组训练按来源划分，最后约五分之一的材料用于验证。不要把同一录音的副本分到两个集合中。

~~~json
{
  "pairs": [
    {"project": "first.svp", "audio": "first.wav", "offset": 0},
    {"project": "second.svp", "audio": "second.wav", "offset": 0.1}
  ]
}
~~~

~~~sh
python scripts/train.py run --voice data/base.nofs --pairs data/pairs.json --dictionary data/phones.json --output runs/multi --align
~~~

## 读懂准备和训练日志

命令行会打印逐行 JSON 事件。第一次处理时，建议保留终端直到导出完成。以下事件按通常出现的顺序排列。

| 事件 | 如何判断进度 |
| --- | --- |
| `source`、`segment` | 处理第几组材料，当前保留多少有效片段 |
| `aligned` | 启用 DTW 时已完成对齐的片段数 |
| `prepared` | 阅读 `warnings` 和 `errors`。出现错误时会在训练开始前停止 |
| `ready` | PyTorch 报告设备、训练范围、可训练参数量、训练及验证片段数 |
| `step` | 当前累计步数和当前片段的损失。相邻步骤可能来自不同片段 |
| `checkpoint` | 最近一次验证损失和迄今最佳步数。首次训练的第 0 步为基线 |
| `complete` | 本次训练阶段结束。`validation_loss` 为历次验证中的最佳值。核对 `step`、`best_step`、`complete` 和 `interrupted` |

准备阶段会按工程时间和偏移检查录音覆盖。`audio_coverage` 表示检测出的有声区有多少落在音符附近。`note_coverage` 表示预计演唱区域有多少检测到有效声音。前者偏低时检查额外声音、前奏或整体错位，后者偏低时检查漏唱和起点。预计区域不到 20% 检测到声音会中止准备。多组材料的详细指标在各 `source-001` 等子目录的报告中。

引擎预估每个音素的边界。Python 将干声重采样到声码器采样率，并按 5 毫秒一帧提取基频和特征。长度不足 0.1 秒、接近静音、波形重复或难以提取基频的片段可能被跳过。单组材料按时间顺序划分，最后约 20% 的有效片段用于验证，边界处重叠片段会被排除。多组材料按整组划分。试听极短片段和切分边界尤其重要。

每步用一个训练片段调整参数，验证时计算所有验证片段的平均损失。干声训练通过固定的可微声码器重建音频，比较多种时间分辨率下的频谱。验证损失用于在同一任务中选取检查点。比较不同模型的听感时，使用同一份未参与训练的工程和相同的渲染设置。

## 查看结果与续训

| 命令行输出文件 | 用途 |
| --- | --- |
| inputs.json | 材料路径、偏移、语言、词典、对齐选项、训练设置及模型摘要 |
| dataset/preparation.json | 切片信息、对齐提示、训练与验证数量 |
| dataset/dataset.json | 训练清单，引用同目录下的音频与特征 |
| dataset/base_model.dnni 和 dataset/pitch_model.dnni | 准备阶段保存的原始声学模型和声码器 |
| dataset/segment-*.npz 和同名 WAV | 音素、时值、语言、噪声、音高特征和对应干声。多组材料按来源分子目录 |
| run/latest.pt | 最近检查点及优化器状态 |
| run/report.json | 实际步数、历史最低验证损失、最佳步数和完成标记。`gradient_tensors` 是累计收到过非零梯度的不同参数张量数量 |
| run/trained-base.dnni | 按最低验证损失选择的声学模型 |
| trained.nofs | C# 以原底模为模板导出的声库 |
| preview.wav | 试听音频 |

如果 best_step 为 0，表示验证结果没有优于初始模型。若 complete 为 false，请关注时限和中断信息。训练中按一次 Ctrl+C 后等待检查点保存完成。使用同一底模、工作目录和训练参数，提高累计目标步数继续训练。

命令行在优化循环中正常响应中断时会以状态码 130 退出，保存最新检查点和最佳声学模型，跳过本次声库导出和试听。如果已有 run 目录却找不到 latest.pt，请确认任务已经结束，保留现场并用新工作目录重新准备。

~~~sh
python scripts/train.py run --voice data/base.nofs --output runs/song --steps 200 --device cpu --resume
~~~

续训会复用原来的切片及发音设置。`--scope`、`--threads`、`--lr`、`--embed-steps`、`--embed-lr` 默认从首次训练记录中读取，显式传入时需与原设置一致。可按需更改设备、保存间隔、本次时限和试听选项。后续导出的声库和试听会加编号，保留旧文件。浏览器和命令行使用各自的工作目录记录，请从原入口续训。

例如，前一次完成 100 步，续训目标设为 200 步，则再训练 100 步。若只增加秒数而累计目标仍为已完成的步数，不会产生新的优化步骤。修改录音、工程、词典、语言或切分方式后，应新建工作目录重新准备。续训不会根据修改后的源文件重新切片。

## 常见问题

- 找不到 opensv-cs 时，在仓库根目录重新运行安装脚本，检查是否设置了过期的 OPENSV_ENGINE。Windows 可执行文件以 .exe 结尾。
- `No matching distribution found` 通常需要核对 Python 版本、系统架构、PyTorch 索引和离线轮子是否匹配。`dotnet --list-sdks` 应能看到 10.x SDK。只有运行时无法构建引擎。
- 引擎提示模型结构不支持时，确认底模本身可被 OpenSV 读取，所需声学模型、时长模型和声码器齐全。修改文件扩展名无法转换模型格式。
- 提示片段不足时，检查干声是否过短、静音或没有可识别音高。可增加不同录音，或在工程和录音对应位置加入停顿。
- 找不到读音时，先核对底模语言及音素表，再检查 JSON 中的语言名、歌词和音节写法。可给问题音符直接填音素。
- 内存不足时，先减短录音并分组，或尝试 `--scope embeddings`。CUDA 不可用时，可先切换 `--device cpu` 排查数据问题。
- 提示工作目录已存在时，使用全新的目录。若已有 `run/latest.pt` 且要继续原任务，使用 `--resume`。检查点、切片、模型和路径记录都可能包含私人数据，请保留在本机。
- 如看到 `run.lock` 冲突，请确认没有其他训练任务在使用目录。意外中断后，先备份整个工作目录并确认训练进程已退出，再处理遗留的锁文件。切勿并发写入同一工作目录。
- 导出成功而试听失败时，保留 NOFS，检查试听工程是否包含引用组、非零声像、重叠音符或词典缺失。试听工程应使用已合并音符组、声像居中的 SVP。导出结果和检查点可分别保留。

Python 训练代码来自 [OpenSV](https://github.com/MetaMikuAI/OpenSV/tree/96ac72f5da6a7777897f9e02df63fcb04cf0dfc0/training)，采用 GPL-3.0-only。本目录沿用其训练计算，调整了 C# 引擎入口、界面提示与构建依赖。
