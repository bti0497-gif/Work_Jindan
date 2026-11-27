# 이전 저장소 보존 기준 대조 · 2026-11-27

기존 기준에 포함된 626개 파일과 읽기 전용 이전 저장소의 현재 파일을 비교했다.

|분류|건수|처리|
|---|---:|---|
|MSBuild 생성물|13|기존 목록에서 해당 파일의 SHA-256과 바이트 수만 실측값으로 갱신|
|보존 대상 소스·문서·설정·시험|19|기존 기준 유지. 현재 수정본 승인 여부는 사용자 판단|
|원본 경로 미발견|3|기존 경로 기준 유지. 다른 위치의 동일 바이트 사본 확인|
|Git 작업 트리 상태|1|기존 상태 기록 유지|

## 파일별 근거

|이전 저장소 상대 경로|근거|
|---|---|
|`README.md`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`backend/DeojonTechStudio.Api/Program.cs`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`backend/DeojonTechStudio.Api/obj/Debug/net8.0/DeojonTechStudio.Api.csproj.CoreCompileInputs.cache`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|
|`backend/DeojonTechStudio.Api/obj/Debug/net8.0/DeojonTechStudio.Api.csproj.FileListAbsolute.txt`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|
|`backend/DeojonTechStudio.Api/obj/Debug/net8.0/DeojonTechStudio.Api.genruntimeconfig.cache`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|
|`backend/DeojonTechStudio.Api/obj/Debug/net8.0/DeojonTechStudio.Api.sourcelink.json`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|
|`backend/DeojonTechStudio.Api/obj/Debug/net8.0/ThezoneTechStudio.Api.dll`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|
|`backend/DeojonTechStudio.Api/obj/Debug/net8.0/ThezoneTechStudio.Api.pdb`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|
|`backend/DeojonTechStudio.Api/obj/Debug/net8.0/apphost.exe`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|
|`backend/DeojonTechStudio.Api/obj/Debug/net8.0/ref/ThezoneTechStudio.Api.dll`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|
|`backend/DeojonTechStudio.Api/obj/Debug/net8.0/refint/ThezoneTechStudio.Api.dll`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|
|`backend/DeojonTechStudio.Api/obj/Debug/net8.0/rjsmcshtml.dswa.cache.json`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|
|`backend/DeojonTechStudio.Api/obj/Debug/net8.0/rjsmrazor.dswa.cache.json`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|
|`backend/DeojonTechStudio.Api/obj/Debug/net8.0/rpswa.dswa.cache.json`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|
|`eslint.config.js`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`package.json`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`scripts/local-cache.test.cjs`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`scripts/page-reproduction.test.cjs`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`src/App.jsx`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`src/components/Dashboard.jsx`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`src/components/PdfOriginalPage.jsx`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`src/components/ReportPlatform.jsx`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`src/components/ReportStudio.jsx`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`src/components/RightSidebar.jsx`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`src/components/StudioLayoutControls.jsx`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`src/components/ThermalBmtPreview.jsx`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`src/main.jsx`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`src/services/authService.js`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`src/services/report/pageReproduction.js`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`tailwind.config.cjs`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`winforms/WorkJindan.WinForms/Form1.cs`|기존 기준의 소스/관리 파일. 현재 파일의 SHA-256이 기준과 다름|
|`winforms/WorkJindan.WinForms/obj/Debug/net8.0-windows/WorkJindan.WinForms.csproj.AssemblyReference.cache`|MSBuild의 Debug 중간 출력 디렉터리. 캐시·생성 목록·링커 자료·컴파일 산출물|

## 원본 확인

기준 사본의 크기와 SHA-256은 기존 handoff/PRESERVATION66.json과 비교했다. 조사한 로컬 F: 드라이브와 사용자 문서·다운로드·OneDrive에서 같은 크기의 PDF/HWPX만 해시했다. 실제 보고서의 경로와 사본별 결과는 Git 제외 산출물 artifacts/oauth-followup/original-copies.json에 있다.

|기준 ID|바이트|동일 SHA-256 사본 수|
|---|---:|---:|
|seonam-pdf|383,904|1|
|seonam-hwpx|773,761|4|
|daecheong-pdf|17,609,988|1|

원본 경로 변경, 소스의 새 기준 승인, 작업 트리 상태 갱신은 각각 별도 결정이다. 이전 저장소의 HEAD와 동결 인계 ZIP은 보존 검사에 일치한다.
