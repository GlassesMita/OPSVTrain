# 从干净的源码目录到第一次训练

**简体中文** | [English](TRAINING.en.md) | [日本語](TRAINING.ja.md) | [한국어](TRAINING.ko.md)

希望由 Agent 完成打标、训练和侧载时，可[一次说明全部要求或分四轮对话](WORKFLOW.md)。本教程说明底层命令，适合手工检查参数和训练细节。自动打标入口对覆盖率采用更严格的检查，音频覆盖率低于 75% 或音符覆盖率低于 55% 时需要先复核。

下面按实际操作顺序走一遍。所有文件名、路径和数字都是示意，命令从仓库根目录执行。前两节无需任何语音资料。想先用网页熟悉流程的读者，也建议跑完第二节，再看[训练界面操作](../training/README.md#通过浏览器训练)。

## 1. 准备运行环境

| 项目 | 用途 | 如何确认 |
| --- | --- | --- |
| 64 位 Python 3.13 | 调用安装脚本和训练后端 | 运行 `python --version`。项目声明支持 3.11 及以上，优先选择有对应 PyTorch 和科学计算轮子的版本 |
| .NET 10 SDK | 编译 C# 引擎 | `dotnet --list-sdks` 能看到 10.x。只装运行时无法编译 |
| 可写的本地目录 | 安装依赖、存放缓存和训练结果 | 给 Python 环境和临时文件留出磁盘空间。模型、切片、优化器状态会额外占用空间 |

~~~sh
python --version
python -c "import sys, struct; print(sys.executable, 8*struct.calcsize('P'))"
dotnet --list-sdks
python scripts/setup.py --cpu
~~~

如果 Windows 上有多个 Python，可以把下文启动脚本的 `python` 换成 `py -3.13`。Linux 可用 `python3.13`，系统 Python 需要具备 venv 和 pip。使用含空格的路径时加引号。

安装过程中先编译 OpenSV.CSharp，再建立 training/.venv，安装 PyTorch、NumPy、SciPy、Praat-Parselmouth 和本地训练包。最后运行 pip check 和模块导入检查。后续命令用仓库内的虚拟环境执行实际训练，无需手动激活。

- 首次安装建议先选 CPU，能把数据问题与显卡配置问题分开。
- 已经确认 PyTorch 与显卡驱动兼容时，可按[安装选项](../training/README.md#安装与检查)指定相应的轮子源，训练时再传 `--device cuda`。
- 离线机可用 `python scripts/setup.py --wheelhouse ../wheels`。轮子目录应匹配目标系统、CPU 架构、Python 小版本，包含间接依赖和构建依赖。只把一台机子的虚拟环境复制到另一台机子容易留下失效路径。
- 新建虚拟环境后请重新运行本节的安装命令。不要把已安装的环境提交给 Git。

## 2. 用纯合成数据跑两步

~~~sh
python scripts/train.py smoke
~~~

如果要检查每个中间文件，给这次练习指定一个新的空目录。

~~~sh
python scripts/train.py smoke --output ../local-lab/smoke-01
~~~

[自检脚本](../scripts/smoke_train.py)会完成以下工作。

1. 固定随机种子，生成微型 DNNI v1 声学模型。输入的音素、时长、音高和噪声由程序构造。
2. 让 C# 执行初始模型，准备两组不同的短序列，分别进入训练集和验证集。目标特征由初始输出加上可学习的数值偏移得到。
3. 从 C# 的 train 命令启动当前虚拟环境的 Python 后端。PyTorch 在 CPU 上计算梯度、更新模型并保存检查点。
4. 重新用 C# 载入导出的模型，检查验证集均方误差是否下降、是否与 Python 的报告吻合、权重是否改变。

终端看到 PASS 表示这条链路已通。保留结果时，可检查 run/report.json、run/latest.pt 和 run/trained-base.dnni。自检只覆盖特征监督的声学模型，不能用这里生成的微型模型代替包含时长模型、声码器的正式底模。

### 2.1 对照一次成功的自检

以下数字来自 Windows x64、Python 3.13 的 CPU 自检。通过默认在线安装的 PyTorch 2.16.0+cpu 和通过本地轮子安装的 2.11.0+cpu 均跑通。安装脚本会根据当前平台解析可用版本，其他环境的最后几位可能不同。

| 事件 | 参考输出 | 含义 |
| --- | --- | --- |
| ready | train_samples 1，validation_samples 1 | 两组不同的数值序列已被加载 |
| checkpoint，第 0 步 | 0.0214286 | 模型尚未更新时的验证误差 |
| checkpoint，第 1 步 | 0.0206474 | 已经完成一次更新和验证 |
| checkpoint，第 2 步 | 0.0198405 | 已经完成第二次更新和验证 |
| complete | best_step 2，gradient_tensors 29 | 本次最佳检查点出现在第 2 步，共 29 个参数张量收到过非零梯度 |
| PASS | 2 CPU training steps | C# 重新读取了更新后的模型，验证误差降低且与 Python 计算结果吻合 |

真实干声任务使用音频损失，不能用上表的数值作为目标。排查不同电脑的结果时，先记录源码版本和下面命令打印的环境信息。命令只列版本，避免复制含本地路径的完整安装日志。

~~~powershell
dotnet --version
./training/.venv/Scripts/python.exe -c "import platform,importlib.metadata as m; print(platform.python_version()); print({p:m.version(p) for p in ['torch','numpy','scipy','praat-parselmouth','opensv-train']})"
~~~

Linux 上使用相同的参数，把解释器路径改为 `./training/.venv/bin/python`。若使用 Git 克隆，可运行 `git rev-parse --short HEAD` 记录代码版本。

## 3. 将真实材料放在仓库外

正式流程是基于兼容底模的微调。请自行准备允许用于训练的底模、歌手明确同意用于该用途的独唱录音、自己的旋律与标注，以及可以使用的词典。公开代码不会自动赋予任何材料或训练结果的发布权限。示例不要求把素材上传到任何网站。

建议让代码和材料目录互为同级，这样即使在仓库根目录运行 Git 命令，训练材料也不会落入暂存区。

~~~text
工作目录/
  OPSVTrain/                    源码，在这里执行命令
  local-lab/
    base.nofs                   自备的可读底模
    lexicon.json                自备词典，显式音素完整时可省
    scores/
      a.svp
      b.svp
      listen.svp                仅供试听，避开训练旋律
    vocals/
      a.wav
      b.wav
    pairs.json                  多组材料清单
    jobs/                       可建父目录，具体每次任务的目录由工具创建
~~~

### 3.1 先验证底模

可以使用可读的 NOFS、包含可读模型的 SVPK，或包含 base_model.dnni、timing_model.dnni、pitch_model.dnni 的目录。文件后缀相同仍可能对应不同网络结构。先用底模合成一段自己编写的短谱，能提前发现音素集、发音词典或模型结构问题。

Windows PowerShell 示例，Linux 上把 opensv-cs.exe 改为 opensv-cs 并直接运行该命令。

~~~powershell
$engine = "./OpenSV.CSharp/bin/Release/net10.0/opensv-cs.exe"
& $engine dataset check --project ../local-lab/scores/a.svp --audio ../local-lab/vocals/a.wav --json
& $engine render --voice ../local-lab/base.nofs --project ../local-lab/scores/listen.svp --dictionary ../local-lab/lexicon.json --language mandarin --pitch-mode natural --seed 5489 --output ../local-lab/before.wav
~~~

dataset check 只检查工程和音频能否读取。即使读取成功，也会显示 `training_ready: false` 和“当前不可直接训练”。这是该命令的固定提示。核对轨道数、采样率、峰值和录音起点后，继续用第 4 节的 prepare 做切片和特征提取。

render 输出的 WAV 必须使用新路径。先保存底模试听，后面固定同一首谱、种子和音量与新模型比较。

### 3.2 录音、工程与发音

- **录音。** 使用未混入伴奏、和声、混响和母带效果的 WAV。建议单声道。双声道会取平均，若两边相位相反会抵消。先试听合成单声道后的结果。程序接受 8–192 kHz、最长 11 分钟的 WAV，准备时按模型采样率重采样。
- **工程。** 保留一条人声轨，主音符组内单声部，音符不能重叠，单音最长 30 秒。SVP 引用组需先合并到主组。速度表从位置 0 开始，最后一个音符须在 599.9 秒内结束。较长材料按乐句拆开，并从同一时刻开始导出工程与干声。
- **VSQX。** 支持第 3、4 版。转换时读取所有含音符的歌声轨，仅将其他轨静音仍可能导致多轨错误。请在副本里只留下要训练的那一轨。转换只取音符上的歌词作为发音输入，原有音素会丢失，因此请提供词典。
- **歌词与音素。** 只有歌词时要提供词典。显式音素用空格分隔，使用底模已有的符号。训练前补齐空歌词和单独的延音标记。若所有音符都填妥显式音素，可以省略 `--dictionary`。语言名用 `mandarin`、`japanese` 等底模识别的标识。发音错误先改乐谱或词典。
- **休止。** 连接的音符会组成连续区域。只录一个连音长句可能没有独立验证片段。保留自然的句间休止，让歌声与乐谱里的休止相符。
- **检查三处。** 比对录音开头、中段、结尾各一个清晰的字头。三处都偏同样的量可校正整体偏移。越往后偏差越大时，应核对曲速、变速标记、剪辑和导出长度。

### 3.3 确定偏移的正负

偏移 = WAV 中的发生时间 − 工程中对应音符的发生时间，单位为秒。取同一个字头，在录音编辑器和乐谱时间轴上分别测量。

| 工程时刻 | WAV 时刻 | 参数 |
| ---: | ---: | --- |
| 1.20 秒 | 1.45 秒 | --offset 0.25 |
| 1.20 秒 | 1.05 秒 | --offset -0.15 |
| 1.20 秒 | 1.20 秒 | --offset 0 |

正值会在 WAV 中往后取样。先处理统一偏移，再决定是否使用 --align 细调音素边界。DTW 需要额外计算，无法补回缺失的录音或修复整首歌的错误曲速。

## 4. 先准备数据，确认后再训练

### 单组材料

~~~sh
python scripts/train.py prepare --voice ../local-lab/base.nofs --project ../local-lab/scores/a.svp --audio ../local-lab/vocals/a.wav --language mandarin --dictionary ../local-lab/lexicon.json --offset 0 --output ../local-lab/jobs/first
~~~

程序读取工程、检查有效人声区域，交给 C# 生成音素和时长条件。随后按 5 毫秒的帧间隔整理语音特征，提取实测基频并写入 NPZ 和分段 WAV。单组材料优先保留后面约五分之一的有效片段用于验证，至少要有两个独立、有效且不重叠的片段。

### 多组材料

以下是自行编写的文件清单示例。把它保存到仓库外的 ../local-lab/pairs.json。文件内的相对路径以清单所在目录为基准，每一组都能分别指定偏移。

~~~json
{
  "pairs": [
    {"project": "scores/a.svp", "audio": "vocals/a.wav", "offset": 0},
    {"project": "scores/b.svp", "audio": "vocals/b.wav", "offset": 0.12}
  ]
}
~~~

~~~sh
python scripts/train.py prepare --voice ../local-lab/base.nofs --pairs ../local-lab/pairs.json --language mandarin --dictionary ../local-lab/lexicon.json --align --output ../local-lab/jobs/multi
~~~

多组按来源划分，最后约 20% 的录音组用于验证，至少留一组。两组时，第一组训练、第二组验证。用相同歌手的不同录音，避免同一录音的不同剪辑跨集合。清单最多 100 组。下面继续使用单组的 first 目录，多组流程请对应替换路径。

### 怎样决定是否继续

打开任务目录里的 dataset/preparation.json、dataset/dataset.json，并抽听几段 dataset/segment-*.wav。多组任务还要进入 dataset/source-001 等子目录检查各自的报告和音频。

**多组任务看 dataset 根目录的报告判断划分。** 子目录在汇总前生成，其中片段可能全部标为 train，validation_samples 为 0 属正常。最终哪些组用于验证，以根目录的 dataset.json 为准。

| 观察项 | 怎么处理 |
| --- | --- |
| errors 非空 | 先解决报错。重新切分时换新目录，避免混入旧文件 |
| train_samples 或 validation_samples 为零 | 检查录音长度、有效音高、乐句划分、休止和重复片段 |
| audio_coverage 偏低 | 检查未标注的人声、伴奏、噪声和整体错位。低于 75% 会提示 |
| note_coverage 偏低 | 检查漏唱、过长音符、起点和错位。低于 55% 会提示，低于 20% 会报错 |
| 头尾被截 | 对照干声修正音符范围，检查起始辅音和尾部气声，再次准备 |
| 提示音高偏差较大 | 核对半音移调、八度、伴奏串音和错拍。只在确认是提取误差后才保留该片段 |

短于 0.1 秒、基本静音或提取不到足够有声帧的片段可能被跳过。覆盖率按能量估算，不能保证每个音素都对齐。检查片段时至少覆盖强音、弱音、高低音和长音。

### 音高诊断

`labels.json` 的 `items[].pitch`、单组 `preparation.json` 的 `metrics.pitch` 和多组的 `source_metrics[].pitch` 记录同一套检查。脚本按录音偏移找到每个谱面音符，略去首尾各 20 毫秒，按 10 毫秒一帧测量。至少有 5 个有声帧的音符才参与统计。每个音符贡献一个中位音高，长音和短音权重相同。没有可测音符时结果为空。

- `median_semitones` 为实测音高减谱面音高的中位数，负数表示录音偏低。`median_abs_semitones` 是各音符偏差绝对值的中位数。
- `possible_octave` 是排查提示。可测音符至少 3 个，偏差中位数的绝对值为 9 至 15 半音，且至少 75% 的音符朝相同方向偏移 6 半音以上时触发。阈值仅用于筛查，不能凭它判定该把乐谱移高还是移低。
- `segments[].f0_tail_fill_seconds` 表示末个有声帧之后延用该基频的时长。尾部达到 0.2 秒且末个有声帧偏差至少 9 半音时，检查气声、静音和错拍。切勿把插值延伸到静音区的高基频当成实际演唱的高音。

建议先听对应的原音和切片。若对白与近似旋律无法逐音对齐，正式训练时换用同步演唱素材。`session.py train --strict-pitch` 可阻止带有疑似八度错位提示的任务启动。旧任务没有复核记录时，先重新 `label`。直接调用 `train.py` 默认只报告诊断。工具不会改写原音或自动移调。

## 5. 第一次正式训练

先做一次很短的练习，确认预处理、反向传播、保存、导出和试听能连续完成。下一条命令复用第四节已经检查过的数据。

~~~sh
python scripts/train.py run --prepared --voice ../local-lab/base.nofs --output ../local-lab/jobs/first --device cpu --threads 4 --scope acoustic --steps 2 --embed-steps 1 --save-every 1 --preview ../local-lab/scores/listen.svp
~~~

前一步只更新说话人和风格向量，后一步训练声学网络。两步的目的仅是验证流程。正式比较不同训练策略时，用相同的数据划分、固定试听谱、独立的输出目录。

| 参数 | 如何选择 |
| --- | --- |
| --scope embeddings | 仅调整说话人和风格向量。想快速看底模适配情况时可先试，音频监督默认学习率为 0.003 |
| --scope acoustic | 默认方式。训练声学网络，音频监督默认学习率为 0.000001。声码器用于计算损失，权重固定 |
| `--embed-steps auto` | 声学训练按总步数的 10% 向下取整，限制为 1 到 10 步。只有 1 步或仅训练向量时为 0。也可指定小于总步数的非负整数。默认 0。续训保留原值 |
| --steps 100 | 累计目标优化步数。每步抽取一个训练片段，完成一次前向、反向和参数更新。可用累计步数除以训练片段数来估算轮数 |
| --seconds 1800 | 本次训练的时间预算，默认 1800 秒。检查点与导出也需要时间。达到时间限制时看报告决定是否续训 |
| --save-every 25 | 默认每 25 步执行验证与保存。早期试验可适当缩短间隔，以便看到变化。频繁保存会增加耗时 |
| --threads 4 | 默认 4 个 CPU 线程。机器内存紧张时先缩短单个连续片段，再考虑用向量模式 |
| --device cpu | 默认 CPU。可按实际安装选择 cuda 或 mps。首次用加速设备先跑短任务，检查报告中的 device、loss_device |
| --preview | 指定独立的短 SVP 试听谱。不指定时使用第一份规范化后的工程。加 --no-preview 可只导出 NOFS |

如果要从头启动一个独立的训练任务，可用下方一条命令完成准备和训练。它使用全新目录。命令中的 100 步和 10 步向量预热只是起始试验值。

~~~sh
python scripts/train.py run --voice ../local-lab/base.nofs --project ../local-lab/scores/a.svp --audio ../local-lab/vocals/a.wav --language mandarin --dictionary ../local-lab/lexicon.json --output ../local-lab/jobs/experiment-02 --scope acoustic --steps 100 --embed-steps 10 --embed-lr 0.003 --lr 0.000001 --save-every 10 --preview ../local-lab/scores/listen.svp
~~~

例如，切分后有 40 个训练片段，100 步相当于约 2.5 轮。换成 10 个片段后，同样的 100 步相当于约 10 轮。不同材料量之间直接照抄步数，可能很快过拟合。建议每次只改一个主要参数，留下同谱对照。

## 6. 学会看输出

任务目录由工具创建，下面列出主要文件。它们都留在本机。

~~~text
first/
  inputs.json                 材料路径、底模摘要、发音与训练选项
  dataset/
    preparation.json          错误、警告、片段和划分统计
    dataset.json              训练与验证的输入清单
    base_model.dnni           起始声学模型
    pitch_model.dnni          固定声码器
    segment-*.wav             切片
    segment-*.npz             音素、帧计数、实测基频等条件
  run/
    latest.pt                 供续训的最新状态
    report.json               当前进度、最佳验证结果、设备等
    trained-base.dnni         按最佳验证结果选择的声学模型
  trained.nofs                导出的完整声库
  preview.wav                 试听，使用 --no-preview 时省略
  export.json                 最近一次成功导出的文件名、哈希、试听名、步数和完成状态
~~~

多组时每组的切片位于各自的 source-* 目录。inputs.json 含本机路径，报告、NPZ、WAV 和模型都不应该跟着代码上传。

保留一份本机实验记录，便于决定下一次只改哪一项。下面的空表可以按任务复制。用编号表示材料，涉及歌手、曲目、文件路径的对应关系单独保管。

| 任务编号 | 训练／验证片段数 | 训练范围与预热步数 | 学习率 | 目标／完成步数 | 最佳步数与损失 | 同谱试听观察 |
| --- | --- | --- | --- | --- | --- | --- |
| 01 |  |  |  |  |  |  |
| 02 |  |  |  |  |  |  |

可以只在终端打印几个质量判断字段，避免分享完整的本机报告。

~~~sh
python -c "import json,pathlib; r=json.loads(pathlib.Path('../local-lab/jobs/first/run/report.json').read_text(encoding='utf-8')); print({k:r[k] for k in ['step','best_step','complete','interrupted','validation_loss','loss_kind','gradient_tensors']})"
~~~

- **step** 是已完成的优化步数。complete 为真说明达到本次目标。interrupted 表示用户中断。遇到时间用完但步数不足的情况，检查 latest.pt 是否已保存。
- **loss** 见终端的 step 事件，表示当前训练片段的损失，片段变化时出现跳动很正常。report.json 没有这个字段。
- **validation_loss** 在 checkpoint 事件中是当次验证集的平均损失，在 complete 事件和 report.json 里是历次验证中的最低值。要判断最近有没有过拟合，记录每次 checkpoint 的数值。只在验证材料和损失函数相同时比较。
- **best_step** 可以是 0。程序会先评估未训练的底模，后续若没有改善，就可能导出初始模型。此时先检查切片质量和验证材料，再决定是否增加步数。
- **gradient_tensors** 统计训练至今至少收到一次非零梯度的不同参数张量数量。向量阶段的数量本来就小，不能用这个数衡量音色相似程度。

## 7. 中断、续训和试听比较

在终端的优化循环中按一次 Ctrl+C，等待当前步骤和保存操作结束。正常处理中断后，命令以状态码 130 退出，保留 latest.pt 和 trained-base.dnni，跳过本次 NOFS 导出和试听。若在准备数据或初始化模型时中断，可能还没有检查点。网页任务可用“保存并停止”。继续使用创建这个任务的入口。

~~~sh
python scripts/train.py run --resume --voice ../local-lab/base.nofs --output ../local-lab/jobs/first --steps 50 --seconds 1800
~~~

若上次已完成 2 步，这次目标为 50 步，最多再执行 48 步。复用原始底模、原数据集与最新检查点。命令会从 inputs.json 继承训练范围、线程数、学习率和向量预热设置，省略这些参数最稳妥。改变底模、训练集或优化策略时另开任务。保留原始词典和试听谱路径，方便再次导出。

| 已有内容 | 下一步 |
| --- | --- |
| 还没有任务目录 | 先用 prepare，或直接用 run |
| 有 dataset/dataset.json 和 inputs.json，尚未创建 run 目录 | 用 run --prepared |
| 已有 `run/latest.pt` | 用 `run --resume`，设置更大的累计目标 |
| 已有 run 目录却没有 latest.pt | 确认没有任务仍在运行，保留故障目录，用新目录从 prepare 重新开始 |
| 报错后只有不完整的准备文件 | 修正源材料，选择新输出目录再次 prepare |

续训导出时会增加编号，例如 trained-2.nofs 和 preview-2.wav。latest.pt 保存最新优化状态，trained-base.dnni 和导出的声库采用已记录的最佳验证结果。请保留整个任务目录。

最后用同一份 listen.svp 对比 before.wav 和 preview.wav。先调到相近响度，再分别听辅音清晰度、元音音色、长音稳定性和换气。最好另留一份从未参与训练、验证和调参的乐谱，最后才用它判断泛化。若验证损失继续下降但吐字变差，请保留听感更好的编号版本，先排查词典与对齐。

## 8. 遇到问题应该贴什么

请提供操作系统、Python 与 .NET SDK 版本、设备类型、执行到哪一步，以及去掉个人路径的最短报错。可以用自检结果说明环境是否正常。不要贴完整的访问地址、原始录音、歌词、词典、模型、检查点、材料清单或未清理的终端输出。

训练导出的 `trained.nofs` 可以直接用本仓库的引擎和 RynthV 试听。准备外部编辑器的侧载目录、显示名、厂牌、许可与图片，以及查看脱敏后的踩坑清单，见[侧载说明](SIDELOAD.md)。

更多选项见 [训练工具手册](../training/README.md)，准备公开代码时看[发布前检查](PUBLISHING.md)。
