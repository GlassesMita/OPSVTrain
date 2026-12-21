# 출처 및 변경 사항

[简体中文](NOTICE.md) | [English](NOTICE.en.md) | [日本語](NOTICE.ja.md) | **한국어**

- [MetaMikuAI/OpenSV](https://github.com/MetaMikuAI/OpenSV/tree/96ac72f5da6a7777897f9e02df63fcb04cf0dfc0) 0.3.0 코드에는 GPL-3.0-only가 적용됩니다. [LICENSE](LICENSE)를 참고하세요. OpenSV.CSharp는 읽을 수 있는 모델의 추론, 데이터 처리, 내보내기 도구를 C#으로 다시 구현하고 공유 엔진과 블록 단위 추론을 추가했습니다. `training`은 Python 및 PyTorch 연산과 웹 인터페이스를 유지하면서 엔진 탐색 방식과 설치 절차를 변경했습니다. `scripts`에는 독립 실행형 설치 도구, 학습용 래퍼, 입력 데이터를 자체 생성하는 테스트가 있습니다.
- RynthV.CSharp의 프로젝트 모델, 편집 동작, 합성 제어는 [cubeww/rynthv](https://github.com/cubeww/rynthv)의 `45efc7e` 버전을 참고했습니다. 원본의 [MIT 라이선스와 저작권 고지문](RynthV.CSharp/LICENSE-RynthV.txt)을 유지합니다. 데스크톱 앱은 WPF와 Windows 오디오 API로 다시 작성했으며 음향 추론 기능은 OpenSV와 공유합니다.
- 의존성은 시스템 SDK와 Python 패키지 관리 도구로 설치합니다. 이 소스 트리에는 런타임 바이너리, 사용자 데이터, 타사의 사전이나 모델 가중치가 포함되어 있지 않습니다. 자체 제작한 단일 음표 예제와 학습 자체 테스트에는 일반적인 음소와 프로그램으로 생성한 수치를 사용합니다. 직접 추가한 자료, 음성 라이브러리, 출력물에는 각 제공자의 이용 조건이 적용됩니다.
- 이 저장소는 타사 가창 합성 편집기의 설치 프로그램, 수정된 프로그램, 제품 키, 등록 또는 서명 기록, 활성화 정보, 음성 라이브러리를 포함하지 않습니다. 사이드로드 안내는 로컬 NOFS의 일반적인 디렉터리 구조와 이 저장소의 도구 사용법만 설명합니다. 로컬 사용자 음성 라이브러리의 사용 가능 여부는 사용하는 편집기에 따라 달라집니다.
