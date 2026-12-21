# OpenSV C# 엔진

[简体中文](README.md) | [English](README.en.md) | [日本語](README.ja.md) | **한국어**

명령줄 도구와 [RynthV](../RynthV.CSharp/README.ko.md)는 .NET 10용 OpenSV.Engine을 공유합니다. 학습에는 기존 [Python 및 PyTorch 백엔드](../training/README.ko.md)를 사용합니다. 먼저 [학습 튜토리얼](../Docs/TRAINING.ko.md)에 따라 설치하고 동작을 확인하세요.

## 명령

~~~sh
dotnet build OpenSV.CSharp/OpenSV.CSharp.csproj -c Release
dotnet OpenSV.CSharp/bin/Release/net10.0/opensv-cs.dll --help
~~~

| 하위 명령 | 용도 |
| --- | --- |
| `inspect`, `dnni-run` | 모델 정보를 확인하거나 개별 신경망 실행 |
| `acoustic-features`, `vocoder` | 음향 특징을 생성하거나 72채널 입력에서 오디오 합성 |
| `dataset check` | SVP 또는 VSQX 악보와 WAV 녹음의 기본 형식 확인 |
| `dataset condition`, `dataset capture` | 백엔드에서 학습 자료를 준비하는 데 필요한 모델과 조건 데이터 생성 |
| `train`, `train-components` | `--python`으로 지정한 인터프리터로 Python 백엔드 실행 |
| `voice-export`, `render` | NOFS 또는 모노 부동소수점 WAV를 새로 작성. 기존 파일을 대상으로 지정할 수 없음 |

엔진은 직접 읽을 수 있는 모델만 처리합니다. 학습과 모노 렌더링 명령은 참조 그룹을 병합하고 패닝을 중앙에 맞춘 단성부 프로젝트에 적합합니다. 트랙별 음성 라이브러리, 믹싱, 매개변수 곡선, 실시간 미리 듣기가 필요하면 RynthV를 사용하세요.

`voice-export`에 읽을 수 있는 NOFS 또는 SVPK를 템플릿으로 지정하면 원래 음향 모델 레코드의 가중치를 교체합니다. 레코드 순서와 기존 인덱스를 유지하고 길이 변화에 맞춰 오프셋을 갱신합니다. DNNI 디렉터리를 지정하면 평면 구조의 NOFS를 생성합니다. 사용자 데이터베이스에 설치하려면 [사이드로드 안내](../Docs/SIDELOAD.ko.md)를 참고하세요.

## 코드 구성

이 디렉터리의 `Program.cs`와 `Options.cs`가 명령줄 인터페이스를 제공합니다. `Engine/OpenSV.Engine.csproj`는 명령줄 도구와 RynthV가 공유하는 어셈블리를 빌드합니다.

| 디렉터리 | 주요 파일과 역할 |
| --- | --- |
| [Engine/IO](Engine/IO) | `Voice.cs`는 음성 라이브러리 읽기와 쓰기, `Samples.cs`는 학습 자료 생성, `Wave.cs`와 `TensorFile.cs`는 파일 입출력을 담당합니다 |
| [Engine/Linguistics](Engine/Linguistics) | `Score.cs`에서 악보를 읽고 `Pronunciation.cs`, `Phones.cs`, `Timing.cs`에서 발음과 길이를 처리합니다 |
| [Engine/Runtime](Engine/Runtime) | [Network.cs](Engine/Runtime/Network.cs)에서 신경망을 실행하고 `FrameStream.cs`에서 블록 간 상태를 관리합니다. 양방향 순환층에는 전체 문맥이 필요합니다 |
| [Engine/Synthesis](Engine/Synthesis) | `Acoustic.cs`에서 음향 특징을 만들고 `Vocoder.cs`에서 파형으로 변환합니다. 해당 `*Stream.cs` 파일은 블록 간 처리 이력을 유지하고 마지막 블록에서 구간 경계를 처리합니다 |

추론 연산자를 변경할 때는 [PyTorch 신경망 구현](../training/opensv_train/network.py)과 [보코더](../training/opensv_train/vocoder.py)를 비교하세요. 엔진에 하위 디렉터리를 추가할 때는 [Windows 패키징 스크립트](../RynthV.CSharp/publish.ps1)의 소스 파일 목록도 확인하세요.

이 디렉터리는 [GPL-3.0-only 라이선스](LICENSE)를 유지합니다. 저장소에는 타사의 모델이나 학습 데이터가 포함되어 있지 않습니다.
