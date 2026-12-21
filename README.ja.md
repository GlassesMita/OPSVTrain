# OPSVTrain

[简体中文](README.md) | [English](README.en.md) | **日本語** | [한국어](README.ko.md) &nbsp; [![ビルドと CPU トレーニング](https://github.com/GlassesMita/OPSVTrain/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/GlassesMita/OPSVTrain/actions/workflows/ci.yml)

[![トラブル解決ノートのみ Anthropic への許諾対象外](https://img.shields.io/badge/Field_note_only-No_Anthropic-b33a32)](Docs/NOTICE.ja.md#トラブル解決ノートのライセンス)

[クイックスタート](#クイックスタート) · [作業の流れ](Docs/WORKFLOW.ja.md) · [チュートリアル](Docs/TRAINING.ja.md) · [ツールの使い方](training/README.ja.md) · [サイドロード](Docs/SIDELOAD.ja.md) · [RynthV](RynthV.CSharp/README.ja.md) · [検証記録](Docs/TEST_ENVIRONMENT.ja.md)

OPSVTrain は、OpenSV の C# エンジン、Python と PyTorch を使ったトレーニングツール、Windows 用エディター RynthV をまとめたプロジェクトです。まず CPU で 2 ステップだけ学習して動作を確認し、その後で自分のベースモデルと録音を使ってトレーニングできます。ビルドやトレーニングに Rust、Cargo、uv は不要です。

**エージェントに音声ライブラリの制作を依頼する**場合は、[全工程をまとめて依頼する](Docs/WORKFLOW.ja.md#全工程をまとめて依頼する)か、[4 回に分けて依頼する](Docs/WORKFLOW.ja.md#4回に分けて依頼する)かを選べます。後者ではラベル付けの結果や試聴音声を段階ごとに確認できます。`/goal` が使える環境では、目標のテンプレートをそのままコピーできます。サブエージェントに対応していれば、[環境、素材、付属ファイルの確認を並行して進める](Docs/WORKFLOW.ja.md#サブエージェントで作業を分担する)こともできます。

画像は手持ちのものを渡せます。希望すれば、アイコンと透過 PNG の立ち絵の検索、ダウンロード、取り込みまでエージェントに任せられます。指定した条件に沿ってライセンス文も作成できます。[エージェント向けの手順](Docs/AGENTS.ja.md)と[個人情報を除いた検証記録](Docs/TEST_ENVIRONMENT.ja.md)を参照してください。

利用許諾があり、読み込み可能な完全なベースモデル、自分のドライボーカル、録音と同期した楽譜または音節ごとに区切った歌詞を用意してください。SV の再起動後に音声ライブラリを選べるようにするには、互換性のあるインデックス付きベースモデルと、ローカルのユーザー音声ライブラリに対応したエディターも必要です。詳しくは[サイドロードの手順](Docs/SIDELOAD.ja.md)をご覧ください。

手動で進める場合は、[トレーニングチュートリアル](Docs/TRAINING.ja.md)、[トレーニングツールのマニュアル](training/README.ja.md)、[RynthV 操作ガイド](RynthV.CSharp/README.ja.md)を参照してください。

## クイックスタート

64 ビット版 Python 3.13、.NET 10 SDK、Git をインストールします。以下のコマンドの引数は Windows と Linux で共通です。環境に応じて `python` を `python3` に読み替えてください。

~~~sh
git clone https://github.com/GlassesMita/OPSVTrain.git
cd OPSVTrain
python scripts/session.py setup
~~~

セットアップスクリプトは C# のコマンドラインツールをビルドし、`training/.venv` に Python の仮想環境を作成します。初回実行時に依存パッケージをダウンロードします。セルフテストでは、プログラムで生成した小さなモデルと 2 組の数値特徴量を使って 2 ステップ学習し、C# 側で結果を読み直して検証誤差を確認します。`PASS` が表示されたら、[ラベル付けの手順](Docs/WORKFLOW.ja.md#エージェントの作業手順)に進みます。セルフテストだけでは歌声を合成できる音声ライブラリは作成されません。

## 自分の素材を使う

1. 完全な OpenSV ベースモデル、ソロのドライボーカル WAV、録音と同期した単一トラックの SVP または VSQX、必要な発音辞書を用意します。ドライボーカルと歌詞しかない場合は、まず [`label` で編集可能な SVP の下書きを作成](Docs/WORKFLOW.ja.md)し、内容を確認します。
2. 次のコマンドでローカルのトレーニング画面を開きます。[コマンドラインのチュートリアル](Docs/TRAINING.ja.md)に沿って、データの準備、切り出した音声の試聴、トレーニング、再開、エクスポートを順に行うこともできます。
3. 作成した音声ライブラリとトレーニングデータは手元の端末に保管します。素材の保存先と作業ディレクトリはリポジトリの外に置くことをお勧めします。

~~~sh
python scripts/train.py gui
~~~

リポジトリに含まれるのは、ソースコード、ドキュメント、プログラムで数値データを生成するデモです。学習済みの重み、録音、歌詞集、第三者の楽譜、市販の音声ライブラリ、発音辞書は付属しません。リポジトリを公開する前に[公開前のチェックリスト](Docs/PUBLISHING.ja.md)を確認してください。音声ライブラリと素材のライセンスは、コードのライセンスとは別に管理します。

## エディターで使う

`trained.nofs` は、OpenSV.CSharp の `render --voice` または RynthV の「歌声合成」パネルで直接読み込めます。インストーラーは不要です。ユーザー音声ライブラリに対応する外部エディターで使う場合は、[サイドロードの手順](Docs/SIDELOAD.ja.md)を参照してください。ディレクトリ構成、表示名と提供元の設定、ライセンスと画像の扱い、動作確認の手順、個人情報を除いた注意点をまとめています。このリポジトリにはエディター用パッチ、登録データ、第三者の音声ライブラリは含まれません。

## ディレクトリ構成

| ディレクトリ | 主な機能 |
| --- | --- |
| [Docs](Docs) | トレーニング手順、サイドロードガイド、トラブルシューティングの記録、公開前のチェック、ライセンス表記 |
| [scripts](scripts) | 環境構築、セルフテスト、データ準備、トレーニング、エクスポート、音声ライブラリのメタデータとサイドロード先の準備、公開前のチェック |
| [training](training/README.ja.md) | Python バックエンド、ローカルの Web 画面、音声の切り出し、微分可能なボコーダー |
| [OpenSV.CSharp](OpenSV.CSharp/README.ja.md) | .NET 10 の音響モデル、ボコーダー、辞書、ファイル操作コマンド |
| [RynthV.CSharp](RynthV.CSharp/README.ja.md) | WPF エディター、ストリーミング試聴、リテイク、トラックごとの音声ライブラリ、MIDI、ミックス |

コマンドラインのトレーニングツールは単独でビルドできます。Windows でソリューション全体をビルドしてエディターを起動するには、次のコマンドを実行します。

~~~powershell
dotnet build RynthV.CSharp/RynthV.slnx -c Release -warnaserror
.\RynthV.CSharp\Desktop\bin\Release\net10.0-windows\RynthV.exe
~~~

## 開発者向け情報

処理の流れを追うには、まず [session.py](scripts/session.py) で作業ディレクトリの状態管理を確認し、次に [prepare.py](training/opensv_train/prepare.py) で楽譜に合わせて音声を切り出す処理を見てください。録音と音符の音高差は [pitch_check.py](training/opensv_train/pitch_check.py) で確認します。[gui.py](training/opensv_train/gui.py) はローカルの HTTP リクエストを処理し、[gui_jobs.py](training/opensv_train/gui_jobs.py) はジョブ、子プロセス、停止要求を管理します。

| 確認したい処理 | 実装とテスト |
| --- | --- |
| ネットワークの演算、畳み込みの境界処理、GRU のゲート | [PyTorch](training/opensv_train/network.py) と [C#](OpenSV.CSharp/Engine/Runtime/Network.cs) |
| 72 次元の音響特徴量から波形への変換とスペクトル損失の逆伝播 | [微分可能なボコーダー](training/opensv_train/vocoder.py)と [C# の合成処理](OpenSV.CSharp/Engine/Synthesis) |
| 教師モデルと生徒モデルの音素埋め込みおよび正規化の対応 | [サブネットワークの蒸留](training/opensv_train/components.py)と[数値テスト](scripts/test_model_math.py) |

先にクイックスタートの手順を完了してください。以下の `python` は `training/.venv` のインタープリターを指します。Windows では `training/.venv/Scripts/python.exe`、Linux では `training/.venv/bin/python` を直接指定できます。

~~~sh
python -m unittest discover -s scripts -p "test_*.py"
~~~

個々の演算をデバッグするときは、開発環境に pytest をインストールして同じテストを実行できます。トレーニングだけなら pytest は不要です。

~~~sh
python -m pip install "pytest>=8,<10"
python -m pytest -q scripts
python -m pytest -q scripts/test_model_math.py -k gru
~~~

[継続的インテグレーション](.github/workflows/ci.yml)では Windows と Linux で CPU セルフテストと pytest を実行し、Windows でデスクトップ版もビルドします。通常のテストはプログラムで生成したデータを使います。インデックス付きベースモデルを使うオプションのエクスポートテストについては、[検証記録](Docs/TEST_ENVIRONMENT.ja.md)を参照してください。

## 出典とライセンス

ソフトウェアのライセンスは [GPL-3.0-only](LICENSE) です。OpenSV エンジンとトレーニングパッケージは [MetaMikuAI/OpenSV](https://github.com/MetaMikuAI/OpenSV) 0.3.0 をもとにしています。RynthV 由来のコードには [MIT ライセンスの表記](RynthV.CSharp/LICENSE-RynthV.txt)を残しています。詳しくは[出典と変更点](Docs/NOTICE.ja.md)をご覧ください。

[録音のずれを調べた記録](Docs/TIMING_CASE.ja.md)とその翻訳には個別のライセンスが適用されます。Anthropic, PBC およびその関連組織に、自らの目的でこの記録を利用する権利を付与しません。このライセンスは一般の利用者のツール選択を制限しません。別途、[プロジェクトの指示](CLAUDE.md)では Claude Code と Claude 系モデルに対して、原則として依頼を断るよう定めています。
