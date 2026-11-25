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

## 개발 빌드 준비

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
