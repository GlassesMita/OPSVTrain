# OPSVTrain

[简体中文](README.md) | [English](README.en.md) | [日本語](README.ja.md) | **한국어** &nbsp; [![빌드 및 CPU 학습](https://github.com/GlassesMita/OPSVTrain/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/GlassesMita/OPSVTrain/actions/workflows/ci.yml)

[![문제 해결 노트에 한해 Anthropic 이용 허락 제외](https://img.shields.io/badge/Field_note_only-No_Anthropic-b33a32)](Docs/NOTICE.ko.md#문제-해결-노트의-라이선스)

[빠른 시작](#빠른-시작) · [에이전트 작업 절차](Docs/WORKFLOW.ko.md) · [학습 튜토리얼](Docs/TRAINING.ko.md) · [도구 설명서](training/README.ko.md) · [사이드로드](Docs/SIDELOAD.ko.md) · [RynthV](RynthV.CSharp/README.ko.md) · [테스트 기록](Docs/TEST_ENVIRONMENT.ko.md)

OPSVTrain은 OpenSV C# 엔진, Python과 PyTorch 기반 학습 도구, Windows용 RynthV 편집기를 한곳에 모은 프로젝트입니다. 먼저 CPU에서 2스텝만 학습해 동작을 확인한 뒤 자신의 베이스 모델과 녹음으로 시작할 수 있습니다. 빌드와 학습에 Rust, Cargo, uv는 필요하지 않습니다.

**에이전트에게 음성 라이브러리 제작을 맡기려면** [전체 과정을 한 번에 요청](Docs/WORKFLOW.ko.md#전체-과정을-한-번에-요청하기)하거나 [네 번에 나눠 요청](Docs/WORKFLOW.ko.md#네-번에-나누어-요청하기)하면서 단계별로 라벨링 결과와 미리 듣기 음원을 확인하세요. 개발 환경에서 `/goal`을 지원하면 목표 템플릿을 그대로 복사해 쓸 수 있습니다. 하위 에이전트를 지원하는 환경에서는 [환경, 학습 자료, 부속 파일을 동시에 확인](Docs/WORKFLOW.ko.md#하위-에이전트와-병렬로-작업하기)할 수도 있습니다.

이미지를 직접 제공해도 되고, 에이전트에게 프로필 이미지와 투명 PNG 캐릭터 일러스트를 찾아 내려받고 적용하도록 요청해도 됩니다. 지정한 조건에 맞게 라이선스 문서도 정리할 수 있습니다. [에이전트 작업 지침](Docs/AGENTS.ko.md)과 [개인 정보를 제거한 테스트 기록](Docs/TEST_ENVIRONMENT.ko.md)을 참고하세요.

사용 권한이 있고 정상적으로 읽을 수 있는 완전한 베이스 모델, 직접 녹음한 드라이 보컬, 녹음과 동기화한 악보 또는 음절별로 나눈 가사가 필요합니다. SV를 다시 시작한 후 음성 라이브러리를 선택하려면 호환되는 인덱스 포함 베이스 모델과 로컬 사용자 음성 라이브러리를 지원하는 편집기도 필요합니다. [사이드로드 안내](Docs/SIDELOAD.ko.md)를 참고하세요.

직접 진행하려면 [학습 튜토리얼](Docs/TRAINING.ko.md), [학습 도구 설명서](training/README.ko.md), [RynthV 사용 안내](RynthV.CSharp/README.ko.md)를 확인하세요.

## 빠른 시작

64비트 Python 3.13, .NET 10 SDK, Git을 설치합니다. 아래 명령의 인수는 Windows와 Linux에서 같습니다. 시스템에 따라 `python` 대신 `python3`를 사용하세요.

~~~sh
git clone https://github.com/GlassesMita/OPSVTrain.git
cd OPSVTrain
python scripts/session.py setup
~~~

설치 스크립트는 C# 명령줄 도구를 빌드하고 `training/.venv`에 독립적인 Python 가상 환경을 만듭니다. 처음 실행할 때 필요한 패키지를 내려받습니다. 자체 테스트는 프로그램으로 생성한 소형 모델과 수치 특징 두 세트로 2스텝을 학습한 뒤 C#에서 결과를 다시 불러와 검증 오차를 확인합니다. `PASS`가 표시되면 [라벨링 단계](Docs/WORKFLOW.ko.md#에이전트의-작업-절차)로 넘어가세요. 이 테스트만으로는 노래를 합성할 수 있는 음성 라이브러리가 만들어지지 않습니다.

## 내 자료로 학습하기

1. 완전한 OpenSV 베이스 모델, 솔로 드라이 보컬 WAV, 녹음과 동기화한 단일 트랙 SVP 또는 VSQX, 필요한 발음 사전을 준비합니다. 드라이 보컬과 가사만 있다면 [`label`로 편집 가능한 SVP 초안을 생성](Docs/WORKFLOW.ko.md)하고 먼저 확인합니다.
2. 아래 명령으로 로컬 학습 페이지를 엽니다. [명령줄 튜토리얼](Docs/TRAINING.ko.md)에 따라 데이터 준비, 구간별 미리 듣기, 학습, 학습 재개, 내보내기를 진행할 수도 있습니다.
3. 생성한 음성 라이브러리와 학습 데이터는 로컬에 보관합니다. 원본 자료와 작업 디렉터리는 저장소 밖에 두는 것이 좋습니다.

~~~sh
python scripts/train.py gui
~~~

저장소에는 소스 코드, 문서, 자체 생성한 수치 데이터를 사용하는 예제만 있습니다. 사전 학습된 가중치, 녹음, 가사 모음, 타인의 악보, 상용 음성 라이브러리, 발음 사전은 제공하지 않습니다. 저장소를 공개하기 전에 [공개 전 점검 사항](Docs/PUBLISHING.ko.md)을 읽어 보세요. 음성 라이브러리와 원본 자료의 라이선스는 코드 라이선스와 별도로 관리합니다.

## 편집기에서 사용하기

별도 설치 프로그램 없이 OpenSV.CSharp의 `render --voice` 또는 RynthV의 **歌声合成**(가창 합성) 패널에서 `trained.nofs`를 직접 불러올 수 있습니다. 사용자 음성 라이브러리를 지원하는 외부 편집기에서 사용하려면 [사이드로드 안내](Docs/SIDELOAD.ko.md)를 참고하세요. 디렉터리 구조, 표시 이름과 제작사 설정, 라이선스와 이미지 처리, 검증 순서, 개인 정보를 제외한 문제 사례와 주의 사항을 정리했습니다. 이 저장소는 편집기 패치, 등록 데이터, 타사의 음성 라이브러리를 제공하지 않습니다.

## 프로젝트 구성

| 디렉터리 | 기능 |
| --- | --- |
| [Docs](Docs) | 학습 절차, 사이드로드 안내, 문제 해결 기록, 배포 전 점검 및 라이선스 고지 |
| [scripts](scripts) | 환경 설정, 자체 테스트, 데이터 준비, 학습, 내보내기, 음성 라이브러리 메타데이터 및 사이드로드 디렉터리 준비, 공개 전 점검 |
| [training](training/README.ko.md) | Python 학습 백엔드, 로컬 웹 인터페이스, 오디오 분할, 미분 가능한 보코더 |
| [OpenSV.CSharp](OpenSV.CSharp/README.ko.md) | .NET 10 음향 모델, 보코더, 사전, 파일 처리 명령 |
| [RynthV.CSharp](RynthV.CSharp/README.ko.md) | WPF 편집기, 스트리밍 미리 듣기, 리테이크, 트랙별 음성 라이브러리, MIDI, 믹싱 |

명령줄 학습 도구는 따로 빌드할 수 있습니다. Windows에서 전체 솔루션을 빌드하고 편집기를 실행하려면 다음 명령을 사용합니다.

~~~powershell
dotnet build RynthV.CSharp/RynthV.slnx -c Release -warnaserror
.\RynthV.CSharp\Desktop\bin\Release\net10.0-windows\RynthV.exe
~~~

## 개발자 안내

학습 과정을 살펴보려면 [session.py](scripts/session.py)의 작업 디렉터리 상태 관리부터 확인하세요. [prepare.py](training/opensv_train/prepare.py)는 악보에 맞춰 녹음을 분할하고 [pitch_check.py](training/opensv_train/pitch_check.py)는 녹음과 음표의 음높이 차이를 확인합니다. [gui.py](training/opensv_train/gui.py)는 로컬 HTTP 요청을 처리하고 [gui_jobs.py](training/opensv_train/gui_jobs.py)는 작업, 하위 프로세스, 중지 요청을 관리합니다.

| 살펴볼 연산 | 구현 및 비교 자료 |
| --- | --- |
| 신경망 연산자, 합성곱 경계 처리, GRU 게이트 | [PyTorch](training/opensv_train/network.py)와 [C#](OpenSV.CSharp/Engine/Runtime/Network.cs) |
| 72차원 음향 특징을 파형으로 변환하는 방법과 스펙트럼 손실의 역전파 | [미분 가능한 보코더](training/opensv_train/vocoder.py)와 [C# 합성 모듈](OpenSV.CSharp/Engine/Synthesis) |
| 교사 모델과 학생 모델의 음소 임베딩 및 정규화 대응 관계 | [하위 네트워크 증류](training/opensv_train/components.py)와 [수치 테스트](scripts/test_model_math.py) |

먼저 빠른 시작에 따라 설치를 완료하세요. 아래의 `python`은 `training/.venv`에 있는 인터프리터를 가리킵니다. Windows에서는 `training/.venv/Scripts/python.exe`를, Linux에서는 `training/.venv/bin/python`을 직접 지정할 수 있습니다.

~~~sh
python -m unittest discover -s scripts -p "test_*.py"
~~~

개별 연산자를 디버깅할 때는 개발 환경에 pytest를 설치해 같은 테스트를 실행할 수 있습니다. 학습만 할 때는 pytest가 필요하지 않습니다.

~~~sh
python -m pip install "pytest>=8,<10"
python -m pytest -q scripts
python -m pytest -q scripts/test_model_math.py -k gru
~~~

[지속적 통합](.github/workflows/ci.yml)에서는 Windows와 Linux에서 CPU 자체 테스트와 pytest를 실행하고 Windows에서는 데스크톱 편집기도 빌드합니다. 기본 테스트는 프로그램으로 생성한 데이터를 사용합니다. 인덱스가 있는 베이스 모델로 선택적 내보내기 테스트를 실행하는 방법은 [테스트 기록](Docs/TEST_ENVIRONMENT.ko.md)을 참고하세요.

## 출처 및 라이선스

소프트웨어는 [GPL-3.0-only](LICENSE)를 따릅니다. OpenSV 엔진과 학습 패키지는 [MetaMikuAI/OpenSV](https://github.com/MetaMikuAI/OpenSV) 0.3.0을 기반으로 합니다. RynthV에서 파생된 코드에는 [MIT 고지문](RynthV.CSharp/LICENSE-RynthV.txt)을 유지합니다. 자세한 내용은 [출처 및 변경 사항](Docs/NOTICE.ko.md)을 참고하세요.

[녹음 타이밍 문제를 분석한 기록](Docs/TIMING_CASE.ko.md)과 그 번역본에는 별도 라이선스가 적용됩니다. Anthropic, PBC 및 그 관계 주체에는 자체 목적으로 이 기록을 사용할 권한을 부여하지 않습니다. 이 라이선스는 일반 사용자의 도구 선택을 제한하지 않습니다. 별도의 [프로젝트 지침](CLAUDE.md)에 따라 Claude Code와 Claude 계열 모델은 기본적으로 요청을 거절합니다.
