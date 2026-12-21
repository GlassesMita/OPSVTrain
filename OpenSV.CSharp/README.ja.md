# OpenSV C# エンジン

[简体中文](README.md) | [English](README.en.md) | **日本語** | [한국어](README.ko.md)

コマンドラインツールと [RynthV](../RynthV.CSharp/README.ja.md) は、.NET 10 向けの OpenSV.Engine を共有しています。トレーニングには従来の [Python と PyTorch のバックエンド](../training/README.ja.md)を使います。まず[トレーニングチュートリアル](../Docs/TRAINING.ja.md)に沿ってインストールと動作確認を行ってください。

## コマンド

~~~sh
dotnet build OpenSV.CSharp/OpenSV.CSharp.csproj -c Release
dotnet OpenSV.CSharp/bin/Release/net10.0/opensv-cs.dll --help
~~~

| サブコマンド | 用途 |
| --- | --- |
| `inspect`、`dnni-run` | モデルの内容を確認する、または個別のネットワークを実行する |
| `acoustic-features`、`vocoder` | 音響特徴量を生成する、または 72 チャンネルの入力から音声を合成する |
| `dataset check` | SVP または VSQX の楽譜と WAV 録音の基本的な形式を確認する |
| `dataset condition`、`dataset capture` | バックエンドで学習素材を準備するためのモデルと条件付けデータを生成する |
| `train`、`train-components` | `--python` で指定したインタープリターで Python バックエンドを起動する |
| `voice-export`、`render` | NOFS または浮動小数点形式のモノラル WAV を新規作成する。既存のファイルは指定できない |

エンジンが直接読み込めるモデルのみを扱います。トレーニングとモノラルレンダリングのコマンドは、参照グループを統合し、パンを中央に設定した単声部のプロジェクトに適しています。トラックごとの音声ライブラリ、ミックス、パラメーターカーブ、リアルタイム試聴には RynthV を使ってください。

`voice-export` に読み込み可能な NOFS または SVPK をテンプレートとして指定すると、元の音響モデルのレコード内の重みを置き換えます。レコードの順序と既存のインデックスを維持し、長さの変化に合わせてオフセットを更新します。DNNI ディレクトリを指定すると、フラット形式の NOFS を生成します。ユーザーデータベースへのインストールは[サイドロードの手順](../Docs/SIDELOAD.ja.md)を参照してください。

## コードの構成

このディレクトリの `Program.cs` と `Options.cs` がコマンドラインの入り口です。`Engine/OpenSV.Engine.csproj` はコマンドラインツールと RynthV が共有するアセンブリをビルドします。

| ディレクトリ | 主なファイルと役割 |
| --- | --- |
| [Engine/IO](Engine/IO) | `Voice.cs` は音声ライブラリの読み書き、`Samples.cs` は学習素材の生成、`Wave.cs` と `TensorFile.cs` はファイル入出力を担当します |
| [Engine/Linguistics](Engine/Linguistics) | `Score.cs` で楽譜を読み込み、`Pronunciation.cs`、`Phones.cs`、`Timing.cs` で発音と長さを処理します |
| [Engine/Runtime](Engine/Runtime) | [Network.cs](Engine/Runtime/Network.cs) でネットワークを実行し、`FrameStream.cs` でブロック間の状態を管理します。双方向再帰層には系列全体の情報が必要です |
| [Engine/Synthesis](Engine/Synthesis) | `Acoustic.cs` で音響特徴量を生成し、`Vocoder.cs` で波形に変換します。対応する `*Stream.cs` はブロック間で履歴を保持し、最後のブロックで区間の端を処理します |

推論の演算を変更するときは、[PyTorch のネットワーク実装](../training/opensv_train/network.py)と[ボコーダー](../training/opensv_train/vocoder.py)を比較してください。エンジンにサブディレクトリを追加したら、[Windows 用の配布スクリプト](../RynthV.CSharp/publish.ps1)のソースファイル一覧も確認してください。

このディレクトリは [GPL-3.0-only ライセンス](LICENSE)を継承しています。第三者のモデルや学習データはリポジトリに含まれません。
