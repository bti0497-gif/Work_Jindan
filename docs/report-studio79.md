# 보고서 스튜디오 별도 저장소 연결 · 2026-11-18

활성 개발 위치: `F:/jindan-report-studio`, GitHub 비공개
`https://github.com/bti0497-gif/ReportStudio`.

초기 분리 커밋: `3d8d98371609d7ce62bc39ad9da3dc32fd36c164` (`main`).
이 작업공간에 가져온 통합 묶음: `0.1.0-dev.20261118-094515-190`.
묶음은 2,759개 파일의 해시를 검증해 가져왔습니다.

스튜디오 앱·화면 DLL·실행 연결 DLL·문서 전용 계약·문서 엔진·테스트를 별도
솔루션에서 빌드합니다. 기술진단앱은 소스 프로젝트를 참조하지 않습니다.
로그인·프로젝트 접근 확인은 이 앱이 소유하며 스튜디오에는 비밀번호/토큰을
보내지 않습니다. 스튜디오를 직접 실행하면 작업 화면을 열지 않고 종료합니다.

## 스튜디오 작업 트리를 연결하는 Debug 빌드

스튜디오 저장소에서 Node 의존성을 설치하고 `./tools/dotnet.ps1 build ReportStudio.slnx`로 Debug 빌드를 완료한 다음 본앱 저장소에서 실행합니다.

```powershell
$node = (Get-Command node.exe -CommandType Application).Source
./tools/dotnet.ps1 build Jindan.Wpf.slnx -c Debug '-p:StudioDevelopmentRoot=F:/jindan-report-studio' "-p:StudioDevelopmentNode=$node"
./.tools/dotnet/dotnet.exe tests/Jindan.Wpf.Startup.Tests/bin/Debug/net10.0-windows/Jindan.Wpf.Startup.Tests.dll --studio-development
```

이 빌드는 스튜디오 작업 트리에서 실행 파일과 워커를 찾고 두 앱의 연결 DLL 및 계약 DLL이 일치하는지 확인합니다. 개발 옵션은 미설치 Debug 실행에만 적용되며 세션 작업 파일은 `%LOCALAPPDATA%/Deojon/Jindan/studio-development-sessions` 아래에 생성됩니다. 저장한 작성본과 검토 기록은 기존 프로젝트별 이력에서 열립니다. 실제 개발앱에서도 로그인 후 권한이 있는 프로젝트에서 **보고서 스튜디오**를 열고, 2탭 쪽 대조 화면에서 **AI 검토·재재현**을 실행합니다.

`--studio-development`는 부모 프로세스에 연결된 시험 자식에서 합성 PNG 두 장과 `harness.review` v2의 요청·답변을 확인합니다.
같은 호스트에서 정상 종료(0), 권한 회수(22), 비정상 종료(2) 뒤 스튜디오를 연달아 다시 열고, 실패한 시작도 실행 슬롯을 반납하는지 검사합니다.

로그인 상태가 만료되면 실행 중인 스튜디오는 부모의 권한 회수 신호로 닫힙니다. 본앱에서 **보고서 스튜디오**를 다시 선택하면 표준 로그인과 프로젝트 선택을 거쳐 새 연결을 엽니다. `studio.open`에 시도와 실패를, `process.exit`에 종료 코드와 확인된 권한 회수 사유를 남깁니다.

### 실제 구독 시험용 Debug 옵션

공식 `@openai/codex@0.173.0-win32-x64` 배포본의 `codex.exe` 절대 경로를 사용합니다. 먼저 동일 실행 파일로 로컬 요청의 도구 0개, PNG 두 장, JSON 스키마를 확인합니다.

```powershell
$cli = 'F:/path/to/verified/codex.exe'
python tests/CodexCompatibility/probe.py --development-exe $cli
./tools/dotnet.ps1 build Jindan.Wpf.slnx -c Debug '-p:StudioDevelopmentRoot=F:/jindan-report-studio' "-p:StudioDevelopmentNode=$node" "-p:StudioDevelopmentCodexExe=$cli"
```

개발앱은 이 바이너리의 SHA-256과 버전을 다시 검증합니다. 기본 CLI 정책으로는 설치본 `0.173.0-alpha.4.1`과 안정판 `0.173.0`이 모두 실행 도구를 노출했습니다. 개발 옵션은 구독 모델 목록에서 이미지 입력을 지원하는 것으로 확인한 `gpt-6-luna`와 루프백으로 검증한 도구 제한을 사용합니다. 실제 발췌 시험은 본앱에서 로그인해 접근 가능한 프로젝트를 열고 **내 AI 구독**의 연결 상태를 확인한 다음 진행합니다.

실행 중인 Debug 앱이 빌드 파일을 잠글 때는 스튜디오에 `dotnet build --artifacts-path <절대경로>`를 사용합니다. 본앱에는 기존 개발 인수와 함께 `StudioDevelopmentAppDirectory=<절대경로>/bin/ReportStudio.App/debug`와 별도 `OutDir`를 지정합니다. 본앱의 새 출력에서 `Jindan.Wpf.Desktop.dll`을 실행하면 지정한 스튜디오 Debug 빌드를 연결하며 두 연결 DLL의 SHA-256을 대조합니다.

### 로컬 개발 로그인

`StudioDevelopmentRoot`를 지정한 독립 Debug 출력에서 `--studio-local-development`를 단독 인수로 사용하면 로그인 창에 **개발 로그인 모드**가 표시됩니다. **로컬 개발 세션 시작**을 누르고 **보고서 스튜디오 로컬 개발** 행을 선택해 **열기**를 누른 뒤 메인 창에서 **보고서 스튜디오**를 선택합니다.

로컬 모드는 메모리에 시험용 사용자와 프로젝트 한 개를 생성하고 일반 부모 연결로 스튜디오를 엽니다. 회사 서버 로그인·프로젝트 조회·진단 업로드를 시작하지 않으며 로그인 기본 설정에 아이디나 자격 정보를 기록하지 않습니다. 인수 없는 개발 빌드와 Release 및 설치본은 기존 비밀번호 로그인을 사용합니다.

기존 개발 구독을 이어서 쓰는 빌드에는 `StudioDevelopmentCodexExe`와 함께 `StudioDevelopmentCodexHome=<승인된 기존 로컬 CODEX_HOME의 절대 경로>`를 지정합니다. 로컬 개발 세션에서만 이 경로를 고정 CLI에 전달합니다. CLI는 해당 디렉터리에서 구독 상태를 확인하며 본앱은 자격 정보 파일을 읽거나 복사하지 않습니다. 이 빌드 옵션이 없으면 로컬 개발 사용자의 별도 프로필을 선택합니다. 스튜디오를 연 직후 백그라운드에서 고정 SHA-256과 버전을 검사합니다. 첫 검토 때 파일 정보가 같은 실행 파일은 그 검사 결과를 사용합니다.

AI 연결에서는 CLI 검증과 구독 로그인 상태를 각각 확인합니다. 본앱·스튜디오 로그의 `ai.connect`에서 채널·협상·CLI·로그인 실패를 구분하고, `ai.request`에서 `harness.review`의 시작·성공·실패와 시간을 확인합니다. 본앱의 실패 이벤트는 `ctx.stage`에 첨부 검증, CLI 시작, 모델 오류, 응답 검증 등 단계 이름을 남깁니다. 모델을 사용할 수 없으면 `AI_MODEL_UNAVAILABLE`을 기록합니다. 보고서 발췌와 구독 자격 정보는 진단 로그에 기록하지 않습니다.

`--studio-ai-replay <로컬 시험 폴더>`는 폴더의 `fixture.json`과 PNG 두 장을 v2 파이프로 보내 입력 검증과 CLI 이벤트 처리를 재생합니다. `fixture.json`에는 `AiRequest` 형식의 `request`와 순서대로 된 PNG 파일 이름 배열 `imageFiles`가 필요합니다. 구독 호출 없이 로컬 응답을 사용합니다. 실물 시험 폴더는 Git에서 제외된 `artifacts/completion/p3-host/ai-data-replay`에 둡니다.

## 가져온 묶음으로 빌드

스튜디오 저장소에서 `tools/export-integration.ps1`을 실행한 뒤, 이 저장소에서:

```powershell
./tools/import-report-studio.ps1 -PackagePath F:/jindan-report-studio/artifacts/integration/<version>
./tools/dotnet.ps1 build Jindan.Wpf.slnx -c Debug
```

가져오기는 파일 목록·상대 경로·링크 여부·SHA-256을 검사하고, 새 디렉터리에
복사한 바이트도 다시 검사합니다. 기존 설치본이 있으면 artifacts 안에 보존합니다.
묶음은 `artifacts/report-studio-package`에 두며 Git에 올리지 않습니다.
WPF 빌드는 그 안의 실행 연결 DLL만 참조하고, 전체 묶음을 출력의 `report-studio`
디렉터리에 복사합니다. Node와 worker는 해당 묶음의 것을 사용합니다.
스튜디오 원본 폴더가 없어도 가져온 묶음으로 기술진단앱을 빌드·실행할 수 있습니다.

실제 서버 계정의 메뉴 실행 확인은 별도이며 합성 테스트 결과로 대체하지 않습니다.
새 PC에서도 먼저 검증된 스튜디오 묶음을 가져와야 WPF 빌드가 가능합니다.
로컬 파일 해시 검사는 배포 서명이나 서버 권한 검사를 대체하지 않습니다.

## 보존 범위

`src/Modules/ReportStudio`, `src/Jindan.Report.Adapter`, `src/Jindan.Report.Worker`는
기존 WinForms 앱 및 과거 검사 보존을 위해 이 저장소에도 그대로 남깁니다.
새 WPF 앱은 여기의 문서 엔진을 실행하지 않으며, 이후 보고서 엔진 변경은 별도
저장소에서 관리합니다. 활성 WPF 소스가 있던 `apps/ReportStudio`는 이관 완료 후
작업 산출물 안에 백업합니다. 기존 프로젝트·계정·보고서 파일은 옮기지 않습니다.

별도 저장소의 `migration/source-manifest.json`에 출처 커밋과 이관 전 파일 해시가
있습니다. 이번 분리는 코닥 도입 또는 기존 고급 편집 기능의 WPF 이전 완료를
의미하지 않습니다. reportReady=false, supervisorAccepted=false를 유지합니다.

## 검증 결과

스튜디오 소스를 이 저장소에서 백업 위치로 옮긴 상태로 WPF 빌드가 경고 0/오류 0으로
완료됐습니다. 기존 로그인·프로젝트 검사 69/69, 가져오기 거부·기존 설치 보존 검사
4/4가 통과했습니다. 출력에 배치된 앱·실행 연결 DLL·worker·Node의 SHA-256도
가져온 묶음과 일치합니다. 새 스튜디오 저장소의 엔진 36/36 및 스튜디오 17/17
검사 결과는 해당 저장소의 `docs/separation-validation.md`에 기록되어 있습니다.
