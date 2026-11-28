# 기술진단팀 첫 설치와 서명 패치

대상은 Windows x64 개인별 WPF 진단앱이다. 시작 메뉴는 설치된 업데이트 실행기를 통해 로그인 화면을 연다. 현재 WPF 제품에서 독립적으로 전달하는 단위는 본앱, 로그인, 프로젝트 선택, 보고서 스튜디오와 엔진 워커다. 이전 WinForms 제품의 업무 모듈은 별도 제품 인벤토리에 속한다.

## 배포자 준비

1. 두 저장소의 승인된 소스를 준비한다. 오프라인 전체 흐름 시험에는 Python cryptography도 설치한다. 빌드 PC에는 저장소가 정한 .NET SDK 10.0.403, Windows x64용 Node와 npm(검증 버전 22.12.0), Python 3.11 이상, PowerShell, NSIS가 필요하다. 워커의 Node 실행 파일 옆에는 해당 Node의 LICENSE가 있어야 한다. 빌드 도구는 필요한 스튜디오 의존성을 잠금 파일로 설치하고 독립 편집기 시험의 합성 HWPX를 임시 폴더에 생성한다.
2. 배포 노트북의 사용자 전용 비밀 폴더에서 아래 순서로 진행한다. 개인 서명 키와 운영 설정은 동기화 폴더 밖에서 담당 사용자와 관리자만 읽을 수 있게 둔다.

~~~powershell
# 본앱 저장소에서 실행
$sec = Join-Path $env:USERPROFILE JindanSecrets
$cfg = Join-Path $sec diagnostic-drive.json
$client = (Get-Item "$sec\client_secret_*.json").FullName  # 진단앱 전용 데스크톱 클라이언트 1개
# 1. 배포자 서명 키 생성 (최초 1회)
./tools/dotnet.ps1 build src/Jindan.Update.Tool -c Release
./tools/dotnet.ps1 src/Jindan.Update.Tool/bin/Release/net10.0/Jindan.Update.Tool.dll make-key "$sec\publisher-private.pem" "$sec\publisher.pem"
# 2. 브라우저에서 운영 계정 동의, 로그 및 업데이트 폴더 생성
python tools/release.py drive-setup --client-json "$client" --drive-config "$cfg"
# 3. 드라이브 웹에서 생성된 두 폴더 자체를 내 드라이브의 Work_Jindan 아래로 이동
# 4. 두 폴더를 ID로 읽어 확인
python tools/release.py drive-check --drive-config "$cfg"
# 5. 운영 설치 파일 생성 및 SHA-256 확인
python tools/release.py installer --project-drive-client "$client" --drive-config "$cfg" --public "$sec\publisher.pem" --out F:\배포작업\v1
Get-FileHash F:\배포작업\v1\Jindan-Setup.exe
# 6. 설치 후 대상 PC에서 안전하게 전달받은 설정 한 개를 설치 루트에 공급
Copy-Item -LiteralPath "$cfg" -Destination "$env:LOCALAPPDATA\Programs\Deojon.Jindan\config\diagnostic-drive.json"
~~~

계정을 바꾸려면 새 계정으로 준비한 운영 설정을 교체하고 앱을 다시 시작한다. 배포자 서명 키는 별도로 유지한다. 설치 파일의 SHA-256은 별도 사내 채널에서 대조한다.

## 팀원 PC

- Windows x64와 x64 .NET 10 Desktop Runtime, WebView2 Evergreen이 필요하다. 설치기가 확인한 런타임이 없으면 해당 다운로드 페이지를 안내한다. 설치 후 첫 설치 파일을 다시 실행한다. [.NET Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) · [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/)
- 설치는 현재 사용자 권한으로 %LOCALAPPDATA%\Programs\Deojon.Jindan에 진행한다. 스튜디오는 본앱의 로그인과 프로젝트 선택을 거쳐 열린다.
- 실행 이미지에 WPF 호스트 및 DLL, WebView2 관리 DLL과 로더, 스튜디오, 고정 npm 의존성, RHWP WASM, Node 실행 파일·라이선스, 한국어 Tesseract 데이터와 서드파티 고지를 넣는다. Windows OCR을 쓰는 경로는 Windows의 한국어 OCR 언어 기능이 필요하다. OCR 확인이 필요한 PC에서 언어 기능을 확인한다. 시스템 글꼴은 해당 PC의 설치 상태를 사용한다.
- OAuth 운영 설정 한 개에 두 폴더 ID가 들어 있다. 기존 서비스 계정 설정에서는 update-folder.id도 계속 읽는다. [진단 설정 형식](diagnostic-transfer.md)
- 제거기는 이 앱의 설치 파일과 이 설치에 공급한 설정을 삭제한다. %LOCALAPPDATA%\Deojon\Jindan과 %LOCALAPPDATA%\ReportStudio의 작업 이력·사용자 자료는 보존한다.

## 다음 패치 게시

운영 설정을 지정하면 같은 OAuth 클라이언트로 Drive API에 게시한다. ZIP의 원격 SHA-256·크기를 확인하고 마지막에 서명된 목록을 갱신한다. Drive 웹이나 데스크톱에서 수동 업로드한 파일은 이 클라이언트의 접근 대상에 포함되지 않을 수 있다.

~~~powershell
python tools/release.py patch --drive-config "$cfg" --previous F:\배포작업\v1\release-state.json --public "$sec\publisher.pem" --private "$sec\publisher-private.pem" --out F:\배포작업\v2
~~~

각 작업은 새 출력 디렉터리를 사용한다. 배포 도구는 시험을 실행하고 직전 버전 설정으로 빌드해 실제 배포 파일을 대조한다. 바뀐 단위의 네 번째 버전 숫자를 올려 다시 빌드한다. 참조 변경으로 다른 단위의 실제 파일도 달라지면 그 단위까지 계산한다. 어셈블리와 module.json의 버전 일치를 처음 설치와 패치 생성 때 검증한다. Git 커밋 번호는 자동 버전 번호로 사용하지 않는다.

release/versions.props가 첫 버전의 기준이다. 이후 배포에 쓸 버전과 해시는 바로 전 게시의 release-state.json을 사용한다. 같은 버전을 다시 다른 소스로 게시하지 않는다. 로그에 담긴 module.version 사건으로 실제 로드한 DLL의 버전을 확인한다. 워커는 독립 버전 어셈블리와 worker.version을 사용한다. 본앱의 공통 계약은 호스트 전체 업데이트에 포함한다. 스튜디오의 공개 계약과 본앱이 참조하는 ReportStudio.Launch도 별도 버전을 둔다. 스튜디오 화면만 수정하면 본앱에 동봉한 실행 계약의 버전을 유지한다. 설치 실행기 자체나 서명 신뢰 키 변경에는 별도의 설치본이 필요하다. 그때는 운영자가 구성 파일을 별도 보관한 뒤 기존 .NET 앱을 제거하고 새 설치본을 사용한다. 사용자 작업 데이터는 제거 프로그램이 보존한다.

게시 전 모듈, 이전·새 버전, 크기를 표시한다. 사용자가 '게시'를 입력하면 내용 SHA를 이름으로 쓴 ZIP을 먼저 복사하고 서명한 channel.json을 마지막에 바꾼다. 이전 버전에서 순차 적용하므로 이전 ZIP도 같은 폴더에 보관한다. 단위별 버전 전이를 누적한 목록에 ECDSA P-256/SHA-256 서명을 사용한다. 목록의 ZIP 해시와 module.json 해시를 각각 검사하고, ModuleCatalog가 모든 파일의 크기·SHA와 공통 계약 DLL의 선언 버전을 확인한다. 실행기는 서명된 minimumHostContract(네 자리 버전)를 실제 호스트 계약 DLL과 비교한다. 같은 릴리스에서 호스트도 갱신하는 경우 먼저 적용해 검증한다.

## 동작과 장애 대응

실행기는 시작 전에 중단된 트랜잭션을 복구한다. 본앱 실행 중에는 시작 시점과 30분 간격으로 피드를 조회한다. 내려받은 파일을 검증한 뒤 준비가 끝난 목록만 원자적으로 교체한다. 본앱 화면은 다음 실행에 적용됨을 알린다. 종료하면 외부 실행기가 장별 문서와 별개인 설치 잠금을 얻어 UpdateCoordinator로 교체한다. 같은 흐름으로 host 전체도 교체할 수 있다. 상태 확인용 자식 프로세스가 WPF 모듈과 스튜디오 진입 어셈블리, 번들 워커를 확인한다. 실패하면 이전 패키지로 되돌린다.

가입·로그인 실패, 사용자 데이터와 구형 Electron 앱은 이 복구의 대상이 아니다. 다운로드 중 오프라인이 되면 운영 중인 모듈을 계속 사용한다. 거부한 서명 또는 ZIP을 수동 trust-add로 등록하지 않는다. 실패 조사는 공통 진단 도구를 사용한다.

## 검증 명령

~~~powershell
python tools/test-delivery.py artifacts\delivery-qa
python tools/analyze-diagnostics.py artifacts\delivery-qa\logs --out artifacts\delivery-qa\analysis.json
~~~

시험은 Python cryptography가 생성한 메모리 내 시험 키와 로컬 폴더를 사용한다. 시험 설치 파일은 운영 배포용과 구분해 보관한다. 합성 워커 기능 시험에는 콜드 스타트를 포함해 요청당 60초를 허용한다. 취소·시간 제한 시험은 별도의 짧은 제한을 사용한다. 운영 로그에는 시험 출처를 표시하지 않던 시기의 파일도 있을 수 있다. 과거 실패를 파일에서 삭제하거나 자동으로 시험 실패로 단정하지 않는다.

읽기 전용 이전 저장소 보존 검사가 실패하면 해당 검사의 원인과 범위를 검토한다. 배포 도구는 실패한 검사를 무시해 게시하지 않는다.

### 프로젝트 파일용 Google 로그인

개발 PC에서는 사용자가 다음 명령을 한 번 실행한다.

```powershell
python tools/release.py drive-client-config --client-json "<데스크톱 OAuth 클라이언트 JSON 경로>"
```

기존 installer 명령에 `--project-drive-client "<데스크톱 OAuth 클라이언트 JSON 경로>"`를 추가한다.
설치본의 config/project-drive.json에는 데스크톱 client_id와 client_secret만 들어간다.
팀원은 본앱에 로그인하고 드라이브 연결을 누른다. 최초 읽기 동의 뒤 첫 쓰기 때 Drive 권한을 요청한다.
개인 갱신 토큰은 Windows CurrentUser DPAPI로 암호화하며 진단 서버와 로그인 회원별로 구분한다. 로그아웃하면 해당 연결을 잊는다.
