# 在同一个会话里做出可试听的 NOFS

把下面四段话依次发给能运行本地命令的 Agent。将方括号里的信息换成自己的内容，也可以在会话里直接附文件。Agent 负责挑选路径、填写命令参数和核对输出。材料齐全、编辑器支持加载本地用户声库时，完成第四轮后打开 SV 即可选用，无需改项目源码、配置文件或二进制。

这条路线用 C# 引擎和 Python / PyTorch 微调已有模型。请准备有权使用的完整可读底模、独唱干声和谱面或歌词。仓库不附带底模或词典。若目标是 SV，需自有且与目标编辑器兼容的带索引 NOFS，或内含这种 NOFS 的可读 SVPK。先看[实测环境与验证范围](TEST_ENVIRONMENT.md)。

## 四段可复制的对话

### 第一轮　克隆和配置

> 请克隆 https://github.com/GlassesMita/OPSVTrain，阅读 AGENTS.md 和 WORKFLOW.md。检查 Git、64 位 Python 3.13、.NET 10 SDK 和运行时，配置本地 CPU 环境并跑通自检。把会话目录放在仓库外，记住它，列出第二轮还缺什么。

### 第二轮　打标和检查

> 使用 [底模] 和 [干声目录] 制作普通话声库，目标是 SV。使用 [同名谱面或逐音节歌词] 和 [词典或已标音素]，先检查底模，再自动打标和对齐。请检查切片、歌词、音高及起止，特别检查高音，汇报可用组数、训练和验证片段数，保留原文件。遇到问题先诊断，别擅自丢弃录音。

### 第三轮　训练和导出

> 沿用刚才核对过的数据开始训练。保留最佳验证权重，导出 NOFS 和 WAV，核对权重确实变了，比较同谱的低音、中音、高音、长音和字头。告诉我最佳步数、试听结果和文件位置，先不要安装。

### 第四轮　侧载和补齐附件

> 将本轮成果以 [显示名]、[厂牌]、[版本号] 侧载到我的 SV 用户数据库。请直接使用我提供的头像和透明 PNG 立绘，按 [许可原文或我指定的使用条件] 整理 LICENSE.txt。由你直接导入这三个文件，不交给训练脚本。核对最终目录和试听，说明重启后应看到的声库名。

如果希望 Agent 自己找图，可将第四轮中关于图片的要求替换为下面这句。

> 我没有提供图片。请你自行搜索、下载并导入适用于 [角色或主题] 的 Profile 头像和 Background 透明 PNG 立绘，优先从原作者或官方素材页选取，核对用途、署名和来源，给我原始链接。背景直接用有透明通道的立绘原图，不加底色、不拼图。

若只有一张图片缺失，指定 Agent 只找缺的那一张即可。图片来源和声库许可分别核对。见[第四轮的具体操作](SIDELOAD.md)。

## Agent 执行步骤

下列命令在仓库根目录运行。示例采用仓库旁的 `../local-lab/`，材料可以放在其他位置。脚本默认记录到 `../local-lab/session/session.json`。要同时做多个声库，分别在每个子命令后加同一个 `--work "../local-lab/项目名"`，每个项目独用一个目录。切换会话或恢复时先跑 `status`。状态文件包含本机路径，请勿上传。

### 1　初始化

~~~sh
git clone https://github.com/GlassesMita/OPSVTrain.git
cd OPSVTrain
python scripts/session.py setup
python scripts/session.py status
~~~

若已经克隆，直接从仓库根目录执行后两条命令。Windows 多版本 Python 可改用 `py -3.13`，Linux 可用 `python3.13`。首次安装会联网下载依赖，在 `training/.venv` 建立环境并构建 C# 引擎。无需激活虚拟环境。自检会用合成数据训练两步，由引擎回读模型。看到 `PASS` 且命令退出成功再继续。

- 已构建引擎且环境可用时可用 `setup --reuse-env` 重测。它保留已有进度。
- 离线依赖放在 `setup --wheelhouse ../local-lab/wheels` 指定的目录。加速设备安装见[训练工具手册](training/README.md)。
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
- 用 `--data` 时，查看会话目录下的 `labels/labels.json`、`labels/pairs.json` 和 `labels/drafts/`。音节数、稳定性或覆盖率不达标会中止，配对清单不会保留上次的可用结果。音频覆盖率低于 75% 或音符覆盖率低于 55% 时先检查错位、休止和漏唱。
- 先修订草稿 SVP 或准备准确谱面，再重跑相同的 `label`。同一输入会保留手工修改。换录音、歌词或语言时用新会话，避免混用旧草稿。自动音符和 DTW 音素边界都需要检查，连唱、滑音和一字多音优先使用同步谱。
- `status` 给出当前 `job`。检查其中的 `dataset/preparation.json` 和 WAV 切片。确保训练、验证集均非空，抽听字头、尾音及高低音。多组切片在各 `source-*` 子目录。重跑会产生新的编号任务，上一轮产物保留在原处。

### 3　训练与续训

~~~sh
python scripts/session.py train --device cpu --threads 4 --steps 100 --embed-steps 10 --save-every 10
python scripts/session.py status
~~~

示例先训练 10 步向量，随后训练声学网络。步数供首次试验，按验证集和实际试听决定是否增加。检查 `run/report.json`、`export.json`、`trained.nofs` 与 `preview.wav`。首份默认试听使用第一份规范化工程。建议用独立短谱检查训练集未覆盖的高音，确保高音清楚、音色连贯、没有削波或明显失声。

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
