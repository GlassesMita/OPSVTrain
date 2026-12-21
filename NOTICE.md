# 来源与改动

**简体中文** | [English](NOTICE.en.md) | [日本語](NOTICE.ja.md) | [한국어](NOTICE.ko.md)

- [MetaMikuAI/OpenSV](https://github.com/MetaMikuAI/OpenSV/tree/96ac72f5da6a7777897f9e02df63fcb04cf0dfc0) 0.3.0 的代码采用 GPL-3.0-only，见 [LICENSE](LICENSE)。OpenSV.CSharp 将可读模型的推理、数据与导出工具改写为 C#，增加共享引擎和分块推理。training 保留 Python 与 PyTorch 计算和网页界面，调整引擎定位和安装方式。scripts 目录提供独立安装、训练封装和生成式自检。
- [cubeww/rynthv](https://github.com/cubeww/rynthv) 的 45efc7e 版为 RynthV.CSharp 的工程模型、编辑行为和合成控制提供参考。保留其 [MIT 许可与版权声明](RynthV.CSharp/LICENSE-RynthV.txt)。当前桌面端用 WPF 和 Windows 音频接口重写，声学推理与 OpenSV 共用。
- 软件依赖通过系统 SDK 和 Python 包管理工具安装。本源码树不附带运行时二进制包、用户数据、第三方词库或模型权重。独立制作的单音示例和训练自检使用通用音素与程序生成的数值。自行接入的材料、声库和输出由其提供者的使用条件约束。
- 本仓库不包含第三方歌声合成编辑器的安装包、修改版程序、产品密钥、注册或签名记录、激活信息或声库。侧载说明只描述本地 NOFS 的通用目录约定和本仓库工具的用法；是否允许本地用户声库由使用者所用的编辑器决定。
