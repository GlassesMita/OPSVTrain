# RynthV C# 版

**简体中文** | [English](README.en.md) | [日本語](README.ja.md) | [한국어](README.ko.md)

RynthV 编辑器和命令行共用 .NET 10 的 OpenSV.Engine。Windows 桌面端采用 WPF 与系统音频接口。离线合成和试听不需要 Python、原版 RynthV 或 Rust 工具链。训练使用独立的 Python / PyTorch 环境。

## 启动与配置

从源码根目录执行下列 PowerShell 命令。安装 .NET 10 SDK 及 Windows 桌面目标包即可构建。

~~~powershell
dotnet build .\RynthV.CSharp\RynthV.slnx -c Release -warnaserror
.\RynthV.CSharp\Desktop\bin\Release\net10.0-windows\RynthV.exe
~~~

右侧“歌声合成”中选择可直接读取的 SVPK、NOFS 或已解码 DNNI 目录，再选发音词典和默认语言。没有适用词典时请直接填写底模支持的音素。全局配置保存在本机的 %LOCALAPPDATA%\RynthV.CSharp\synthesis.json。首次启动时也可使用本机的 voice.local.json。不要上传个人配置或音源。

DNNI 目录用“声库”旁的文件夹按钮选择。“语言”下拉菜单提供普通话、粤语、英语、日语、西班牙语和韩语，请选择底模支持的语言。

- **不同歌手。** 可以逐轨选择声库、词典及默认语言，或清除设置跟随全局。切换默认语言前先确认音符和组实例是否已经指定语言。声库、词典和 WAV 都通过文件路径引用，工程不会内嵌这些文件。
- **填写发音。** 显式音素优先于工程词典和外部词典。编辑时可用加号把一个词的后续音节分给下一个音符，减号延续前一个音节的元音。送入训练前请把这些标记改成明确歌词或音素。
- **工程与编辑。** Ctrl+O 打开 SVP，Ctrl+I 导入 MIDI，也可拖入 WAV 伴奏。画笔写音符，拖动边缘调整时值，Alt 拖动复制。双击改歌词，Ctrl+L 批量填词，Ctrl+Z 撤销，Ctrl+Shift+S 另存。已有组实例可切换和编辑，共享同一组的引用会同步变化。
- **参数曲线。** 当前组可编辑音高偏差、颤音包络、响度、发声、张力、气声和性别。左键绘制，右键擦除，Esc 取消。自然模式有音高曲线和颤音，平直模式从音符音高起步。支持已有的手绘音高和音高偏差。

## 实时试听

| 操作 | 行为 |
| --- | --- |
| 空格 | 播放或暂停。后台按播放位置优先合成，第一段可用后即可播放 |
| 标尺单击、Home | 定位或回到开头，清空设备中尚未播放的旧音频 |
| L、Shift+L | 循环播放，或按选中音符的范围循环 |
| M | 切换节拍器。按工程速度与拍号计算重拍和弱拍，不写入导出文件 |
| Esc | 停止播放或取消正在进行的导出 |
| Ctrl+E | 独立渲染 float32 WAV。请选择新文件，避免覆盖已有结果 |

编辑会使旧的待播放音频失效。后台计算再按新的工程快照启动。共享声学输入、重录状态、实际音高和歌声参数一致的完整乐句可以复用缓存。轨道增益、声像和伴奏在混音时应用。缓存仅保存在进程内，完成乐句的缓存预算为 128 MiB，当前乐曲和模型占用另计。

声学模型与声码器按块输出。每批最多推进 96 个声码器帧，等待卷积右侧上下文并保留滤波重叠。声卡使用四个 10 毫秒的 PCM16 立体声缓冲。缓冲不足时播放位置会暂停，等有可读数据再继续。长乐句、复杂工程和慢速设备可能需要等待。设备缓冲长度不等于端到端延迟。节拍器和键盘试音只影响本机预听。

## AI 重录

“重录”会改变合成参数中的随机种子，保留原音符与原录音，不使用麦克风。

1. 选中一组音符，在“AI 重录”中选“所选音符”。若只想改变某个重复段落，改选“当前组实例”。同一组的其他实例仍使用各自的组设置。
2. 选择音高、音色、时值、音高与音色，或按 Alt+T 同时改变三项。生成新编号时保留未选分量的种子。时值调整只移动音素边界，完整乐句时长不变。
3. 使用前后按钮、列表或卷帘标记切换。多选时只列出每个目标都具有的编号。编号 0 是默认版本。收藏便于比较，保存工程会保留重录记录和当前选择。
4. Shift+Alt+T 裁剪未用版本。只保留默认与各自当前编号，未使用的收藏也可能被清理，界面会提示。重要工程建议先另存一份。

## 命令行用法

下例使用仓库外的自备材料。请先指定实际声库与词典路径。Linux 可单独构建 `RynthV.CSharp/Cli/RynthV.Cli.csproj`，并使用不带 .exe 的命令行程序。

~~~powershell
$rv = '.\RynthV.CSharp\Cli\bin\Release\net10.0\rynthv-synth.exe'
$bank = '..\local-lab\base.nofs'
$dict = '..\local-lab\lexicon.json'
$song = '..\local-lab\scores\a.svp'
& $rv prepare-voice --voice $bank
& $rv plan-project --project $song
& $rv render-score --voice $bank --input .\RynthV.CSharp\Examples\tone.json --wav ..\local-lab\tone.wav
& $rv render-live --voice $bank --dictionary $dict --language mandarin --project $song --wav ..\local-lab\live.wav
& $rv render-project --voice $bank --dictionary $dict --project $song --language mandarin --wav ..\local-lab\mix.wav
& $rv retake --project $song --track 0 --group 0 --notes 0,1 --action both --svp ..\local-lab\take.svp
& $rv retake --project ..\local-lab\take.svp --track 0 --group 0 --notes 0,1 --action select --take 0 --svp ..\local-lab\original.svp
~~~

- render-live 从实时缓冲区读取 48 kHz 立体声并写 WAV，无需声卡。可用 --seek 指定起始秒数。报告中的 first_block_ms 表示首个可读取缓冲的时间，可能包含乐谱前置静音。render-project 按工程声道和声码器采样率离线合成。居中单声道人声在立体声中按等功率分到两边。同一工程需使用相同采样率的声库。
- retake 各索引从 0 开始，组 0 代表主组。省略 --notes 时操作组实例。支持 pitch、timbre、duration、both、all、select、like、unlike 和 prune。命令行的 prune 同样会移除未使用的收藏，只写新工程。
- import-midi --input song.mid --svp song.svp 导入 MIDI。render-project 与 render-live 也可直接读 MIDI。加 --pcm16 可导出 16 位音频。命令默认向终端打印 JSON，--output 指定新报告文件。
- `inspect-voice` 查看模型树，`prepare-voice` 检查语言和加载情况。`resolve-phone` 用 `--file 0 --tree 0 --language mandarin --phone a` 查音素。`run-module` 读取 `--input` 提供的一维数值数组，并指定 `--file`、`--tree`、`--node`，必要时指定 `--channels`。树 0、1、2 分别是声学、时长和声码器。本实现的索引与原版可能不同。

## 当前边界

- 支持 196 版工程及部分 105、153 版工程。保留未识别的工程字段不表示合成时全部生效。MIDI 支持 0/1 型和 PPQN。组内重叠音符须拆轨。单音最长 30 秒，混音最长 10 分钟。WAV 伴奏支持单、双声道和线性重采样。
- 基于可读的 OpenSV 模型。音色重录参考 SV1 的噪声上下文。音高重录、时值扰动、组级重录以及部分表现参数为适配 OpenSV 的实现，无法保证与原版逐采样相同。没有移植完整的二代专有模型、授权上下文、所有音素属性和声线模式、口型、声区转换及新建或重排组实例。
- 实时预听目标为 48 kHz。编辑器显示“缓冲中”时可等待后台合成或使用离线导出。离线 WAV 的峰值可以高于满幅，声卡输出会限幅。多轨叠加时请保留电平余量。

## 打包

在 Windows 源码根目录执行下面的命令生成 win-x64 自包含程序。首次发布需要 .NET 运行时包。若已缓存指定补丁版本，可加 -RuntimeVersion 指定该版本。

~~~powershell
& .\RynthV.CSharp\publish.ps1 -Zip
~~~

发布目录为 RynthV.CSharp\publish\win-x64。程序包包含 RynthV.exe、rynthv-synth.exe、opensv-cs.exe、共享运行时、C# 源码和许可声明。Python 训练环境由独立的源码仓库安装。RynthV 派生部分保留 MIT 声明，OpenSV 派生代码采用 GPL-3.0-only。
