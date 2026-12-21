# 在同一个会话里做出可试听的 NOFS

**简体中文** | [English](WORKFLOW.en.md) | [日本語](WORKFLOW.ja.md) | [한국어](WORKFLOW.ko.md)

把方括号里的内容换成自己的信息，或直接在会话里附文件。让能运行本地命令的 Agent 从 [OPSVTrain 仓库](https://github.com/GlassesMita/OPSVTrain) 开始，沿用同一个工作目录完成配置、打标、训练和侧载。

- 材料齐全、熟悉流程时，可以[一次提交全部要求](#一次提交全部要求)。支持 `/goal` 的环境可以直接用目标模式。
- 想先检查打标和试听效果时，可以[分四轮对话](#分四轮对话)，逐步决定是否继续。
- 两种方式都可以搭配 [Subagent 并行分工](#subagent-并行分工)，前提是开发环境支持 Subagent。

这条路线用 C# 引擎和 Python / PyTorch 微调已有模型。请准备有权使用的完整可读底模、独唱干声和谱面或歌词。仓库不附带底模或词典。若目标是 SV，需自有且与目标编辑器兼容的带索引 NOFS，或内含这种 NOFS 的可读 SVPK。先看[实测环境与验证范围](TEST_ENVIRONMENT.md)。

## 一次提交全部要求

复制整个文本框，一次发给 Agent。如果环境不支持 `/goal`，删掉开头的 `/goal` 即可。图片可以填写本地路径，也可以写“请自行搜索、下载并导入某角色的头像和立绘”。

~~~text
/goal 请从配置环境开始，连续完成打标、训练、导出、侧载和验收。
每一步检查通过后直接继续，缺少必要材料或无法确定目标时再问我。

请克隆或复用下面的仓库，先读 AGENTS.md 和 Docs/WORKFLOW.md。
https://github.com/GlassesMita/OPSVTrain

底模 [可读且兼容 SV 的 NOFS 或 SVPK 路径]
训练材料 [干声目录]、[同名谱面或逐音节歌词]、[词典或已标音素]、[语言]
训练要求 [设备、训练预算、试听谱或使用教程默认值]
声库信息 [显示名]、[厂牌]、[数字版本号]
安装位置 [SV 用户数据库目录或自动识别唯一候选]
图片 [头像和透明 PNG 立绘的路径或找图要求]
许可 [许可原文或明确的使用条件]

在仓库外建立工作目录并跑通自检。保留原始素材，检查打标、音高和对齐。
如果提示疑似八度错位，请对照原音复核。不要自动移调或把错位素材用于正式训练。
确认训练集和验证集可用后开始训练。按最佳验证结果导出 NOFS 和 WAV。
核对权重变化，试听高低音、长音和字头。确认 SV 已退出且目标无冲突后再侧载。
由你直接导入头像和透明 PNG 立绘原图，按我的条件整理 LICENSE.txt。
若自行找图，请核对用途和署名并附来源链接。
报告最佳步数、产物路径、安装位置、附件和短谱合成结果。
区分本地引擎试听与 SV 实际合成，注明未验证项。
~~~

## Subagent 并行分工

开发环境支持 Subagent 时，可以把下面一段加到任一模板中。一次提交时可提前准备后续材料。分轮对话时只处理当前已委托的步骤。没有 Subagent 时，单个 Agent 按相同顺序完成即可。

~~~text
如果当前环境支持 Subagent，请在本次委托范围内按需并行分工。
1. 检查开发环境、底模兼容性和数据库候选。
2. 核对干声、谱词配对、词典和音域。
3. 按我的要求核对图片来源和许可材料。
主 Agent 汇总结果，按依赖顺序推进我已委托的步骤。
不要让多个 Agent 同时修改同一个工作目录、检查点或声库数据库。
~~~

## 分四轮对话

按需复制下面的提示，在同一会话中继续。已经完成的步骤可跳过，先让 Agent 用 `status` 核对进度。

### 第一轮　克隆和配置

~~~text
请克隆下面的仓库，阅读 AGENTS.md 和 Docs/WORKFLOW.md。
https://github.com/GlassesMita/OPSVTrain

检查 Git、64 位 Python 3.13、.NET 10 SDK 和运行时，配置本地 CPU 环境并跑通自检。
把工作目录放在仓库外，记住它，列出打标还缺什么。
~~~

### 第二轮　打标和检查

~~~text
使用 [底模] 和 [干声目录] 制作普通话声库，目标是 SV。
使用 [同名谱面或逐音节歌词] 和 [词典或已标音素]，先检查底模，再自动打标和对齐。
请检查切片、歌词、音高及起止，特别检查高音，汇报可用组数、训练和验证片段数。
保留原文件，遇到问题先诊断，别擅自丢弃录音。
~~~

### 第三轮　训练和导出

~~~text
沿用刚才核对过的数据开始训练。保留最佳验证权重，导出 NOFS 和 WAV。
核对权重确实变了，比较同谱的低音、中音、高音、长音和字头。
告诉我最佳步数、试听结果和文件位置，先不要安装。
~~~

### 第四轮　侧载和补齐附件

~~~text
将本轮成果以 [显示名]、[厂牌]、[数字版本号] 侧载到我的 SV 用户数据库。
请直接使用我提供的头像和透明 PNG 立绘原图。
按 [许可原文或我指定的使用条件] 整理 LICENSE.txt。
由你直接导入这三个文件，不交给训练脚本。
核对最终目录和试听，说明重启后应看到的声库名。
~~~

如果希望 Agent 自己找图，可将第四轮中关于图片的那一行替换为下面这段。

~~~text
请为 [角色或主题] 自行搜索、下载并导入 Profile 头像和 Background 透明 PNG 立绘。
优先从原作者或官方素材页选取，核对用途、署名和来源，给我原始链接。
背景直接用有透明通道的立绘原图，不加底色、不拼图。
~~~

若只有一张图片缺失，指定 Agent 只找缺的那一张即可。图片来源和声库许可分别核对。见[第四轮的具体操作](SIDELOAD.md)。

## Agent 执行步骤

首次克隆时从准备存放仓库的父目录开始，进入仓库后在根目录运行脚本。示例采用仓库旁的 `../local-lab/`，材料可以放在其他位置。默认工作目录为 `../local-lab/session/`，进度保存在其中的 `session.json`。同时做多个声库时，每个项目独用一个目录，同一项目的每个子命令都带上相同的 `--work "../local-lab/项目名"`。恢复进度时先跑 `status`。状态文件包含本机路径，请勿上传。

### 1　初始化

~~~sh
git clone https://github.com/GlassesMita/OPSVTrain.git
cd OPSVTrain
python scripts/session.py setup
python scripts/session.py status
~~~

若已经克隆，直接从仓库根目录执行后两条命令。Windows 多版本 Python 可改用 `py -3.13`，Linux 可用 `python3.13`。首次安装会联网下载依赖，在 `training/.venv` 建立环境并构建 C# 引擎。无需激活虚拟环境。自检会用合成数据训练两步，由引擎回读模型。看到 `PASS` 且命令退出成功再继续。

- 已构建引擎且环境可用时可用 `setup --reuse-env` 重测。它保留已有进度。
- 离线依赖放在 `setup --wheelhouse ../local-lab/wheels` 指定的目录。加速设备安装见[训练工具手册](../training/README.md)。
- `setup` 无需真实底模。先检查目标编辑器是否支持本地声库，并确认可用的用户数据库位置。

### 2　打标、切片和检查

~~~sh
python scripts/session.py label --voice ../local-lab/base.nofs --for-sv --data ../local-lab/vocals --language mandarin --dictionary ../local-lab/lexicon.json
~~~

在 `vocals` 下递归查找 1 至 100 组 WAV。同名示例为 `a.wav` 与 `a.svp`，或 `a.wav` 与 `a.txt`。分目录存放时加 `--scores ../local-lab/scores`，保留相同子目录结构。尽量提供多条独立乐句，覆盖常用音区和高音。

| 已有材料 | 处理方式 |
| --- | --- |
| 同步单轨 SVP 或 VSQX | 优先读谱，检查有声区和音符覆盖率。每个音符都有显式音素时可省略词典 |
| UTF-8 逐音节 TXT | 根据有声段、音高转折和能量变化估计音符。普通话汉字逐字处理，其他文本按空白分音节 |
| 带时间的 UTF-8 TXT | 每行依次给起始秒、结束秒、歌词和可选音素，用真实制表符分隔，音高由干声估计 |
| 现有配对清单 | 用 `--pairs ../local-lab/pairs.json` 替换 `--data` 和 `--scores`。适合已人工确认的偏移，见[配对格式](TRAINING.md#多组材料) |
| 只有 WAV | 先取得准确的逐音节歌词或同步工程。自动测音高无法确定唱词 |

示例时间标注用两行独立音节。

~~~text
0.20	0.65	啊
0.90	1.45	咿
~~~

- `--for-sv` 先检查索引和显示字段。只使用 OpenSV 或 RynthV 时可省略，也可使用完整 DNNI 目录。准备独立的高低音试听谱时可在本轮加 `--preview ../local-lab/listen.svp`。
- 用 `--data` 时，查看工作目录下的 `labels/labels.json`、`labels/pairs.json` 和 `labels/drafts/`。音节数、稳定性或覆盖率不达标会中止，配对清单不会保留上次的可用结果。音频覆盖率低于 75% 或音符覆盖率低于 55% 时先检查错位、休止和漏唱。
- 先修订草稿 SVP 或准备准确谱面，再重跑相同的 `label`。同一输入会保留手工修改。换录音、歌词或语言时，可在当前对话里用 `setup --reuse-env --work "../local-lab/新项目"` 初始化独立工作目录，之后沿用这个 `--work`，避免混用旧草稿。自动音符和 DTW 音素边界都需要检查，连唱、滑音和一字多音优先使用同步谱。
- `status` 给出当前 `job`。检查其中的 `dataset/preparation.json` 和 WAV 切片。确保训练、验证集均非空，抽听字头、尾音及高低音。多组切片在各 `source-*` 子目录。重跑会产生新的编号任务，上一轮产物保留在原处。
- **配对成功还要核对音高。** `status` 中的 `pitch_review` 列出疑似八度错位的材料。`median_semitones` 是干声相对谱面的有符号偏差，约 `-12` 表示比谱面低一个八度。先听原音并核对调性、时间偏移和提取结果。确认谱面有误时修正副本再打标，保留原件。详见[音高诊断](TRAINING.md#音高诊断)。

### 3　训练与续训

~~~sh
python scripts/session.py train --device cpu --threads 4 --steps 100 --embed-steps auto --save-every 10 --strict-pitch
python scripts/session.py status
~~~

上面的命令用于正式训练。`--strict-pitch` 遇到疑似八度错位会在启动训练前停止。默认只提示，便于使用已知有偏差的测试数据检查导出链路。识别出错时先核对录音和谱面，再决定是否使用这些素材。

只想用 CPU 验证流程时，可以改用下面的 5 步短训。两条命令选一条即可。

~~~sh
python scripts/session.py train --device cpu --threads 4 --steps 5 --embed-steps auto --save-every 1
~~~

`--embed-steps auto` 会随总步数调整向量预热时长。5 步预热 1 步，100 步预热 10 步，只有 1 步时不预热。省略此参数仍默认不预热。续训沿用首次确定的步数。开发机各阶段耗时见[实测记录](TEST_ENVIRONMENT.md#开发机训练配置与耗时)。

检查 `run/report.json`、`export.json`、`trained.nofs` 与 `preview.wav`。默认试听使用第一份规范化工程。建议用独立短谱检查训练集未覆盖的高音，确保高音清楚、音色连贯、没有削波或明显失声。

~~~sh
python scripts/session.py train --resume --steps 200
~~~

续训用累计目标步数，沿用相同底模、标注和训练配置。新导出依次使用 `trained-2.nofs` 和 `preview-2.wav` 等名称。脚本按本次 `export.json` 取文件。`unchanged` 表示未选中更新的声学权重，不能部署。请复核数据与参数后续训。`complete=false` 表示本轮达到时间上限，检查实际步数和最佳结果后决定是否续训。

### 4　安装和验收

~~~sh
python scripts/session.py sideload --name "示例声库" --vendor "示例社团" --version 100
python scripts/session.py status
~~~

先保存工程并退出 SV。脚本回读内部名称、厂牌和版本，用相同谱面复渲染，比对 WAV 后只写入 `voice.100.nofs`。Windows 只自动选择唯一的已知用户数据库，位置不明确时加 `--database "已确认的用户数据库目录"`。仅做本地验证加 `--stage-only`。

Agent 接着按[侧载说明](SIDELOAD.md)直接补齐附件。`staged` 只表示暂存，`deployed` 只表示 NOFS 已写入。最后单独记录附件是否齐全、SV 是否已识别、是否实际导出有声短谱。不能操作目标编辑器时，明确写明该项尚未验证。
