# 진단 로그와 업데이트 드라이브

운영자의 내 드라이브를 사용할 때는 전용 데스크톱 OAuth 클라이언트로 `drive.file` 하나에 동의한다. Google은 서비스 계정에 파일 소유권과 저장 용량이 없으므로 공유 드라이브를 사용하거나 사람을 대신한 OAuth 인증을 사용하도록 안내한다. [Google의 storageQuotaExceeded 설명](https://developers.google.com/workspace/drive/api/guides/handle-errors#storageQuotaExceeded)

## 내 드라이브 설정

배포 PC에서 `drive-setup`을 실행하면 PKCE 및 무작위 상태값을 사용한 브라우저 동의를 거쳐, 앱이 진단앱로그와 진단앱업데이트 폴더를 만든다. 운영자가 웹에서 **두 폴더 자체를** Work_Jindan 아래로 옮긴 뒤 `drive-check`로 두 ID의 메타데이터를 읽는다. 같은 사용자가 같은 클라이언트에 준 권한으로 배포 도구가 생성한 파일은 다른 PC의 앱에서도 파일 ID로 접근할 수 있다. 파일을 옮겨도 ID는 유지된다. 부모인 Work_Jindan의 내용 전체를 조회할 필요가 없다. [Drive 파일별 범위](https://developers.google.com/workspace/drive/api/guides/api-specific-auth) · [Drive 파일과 ID](https://developers.google.com/workspace/drive/api/guides/about-files)

설정의 기본 저장 위치는 배포 PC의 사용자 프로필 아래 JindanSecrets 폴더다. 팀원 PC에는 아래 형식의 파일 한 개를 설치 루트의 `config/diagnostic-drive.json`으로 공급한다. 설정은 설치 이미지와 패치에 포함되지 않는다.

~~~json
{
  "authMode": "oauth",
  "clientId": "<데스크톱 클라이언트 ID>",
  "clientSecret": "<데스크톱 클라이언트 비밀>",
  "refreshToken": "<운영 계정의 오프라인 토큰>",
  "diagnosticFolderId": "<로그 폴더 ID>",
  "updateFolderId": "<업데이트 폴더 ID>"
}
~~~

접근 권한은 계정과 앱이 허용받은 파일에 묶인다. 같은 토큰을 공급받은 PC는 해당 파일에 쓸 수도 있다. 팀원 앱의 업데이트 기능은 조회와 다운로드만 수행하며, 적용할 때 별도의 배포자 공개 키로 서명을 검증한다. 서비스 계정 키·서명 개인 키·다른 앱의 클라이언트 파일은 팀원용 OAuth 설정에 포함되지 않는다. 설정을 교체한 뒤 앱을 다시 시작하면 새 계정과 폴더를 사용한다. [운영 명령 순서](first-deployment.md)

## 공유 드라이브에서 서비스 계정 사용

기존 공유 드라이브에서는 `authMode`를 `serviceAccount`로 지정하고 `diagnosticFolderId`, `updateFolderId`, `serviceAccount` 객체(type, client_email, private_key)를 공급한다. 기존 설정에서 방식 구분자가 없어도 serviceAccount 객체를 인식한다. 기존 설치의 별도 `config/update-folder.id`는 서비스 계정 설정에 업데이트 ID가 없을 때 읽는다. 서비스 계정의 권한은 로그 루트에서 생성·쓰기, 업데이트 루트에서 읽기로 제한한다. 공유 드라이브 서비스 계정 경로의 기존 JWT 범위와 사람 계정의 drive.file 동의는 별도로 처리한다.

## 전송과 재시도

본앱과 스튜디오는 사용자별 `%LOCALAPPDATA%\Deojon\Jindan\diagnostics`에 기록한다. 앱은 시작 때와 30분마다 닫힌 로그를 찾아 전송하고 연·월 폴더를 자동 생성한다. 전송 성공 후에만 영수증을 쓴다. 토큰 갱신 거부, 폴더 권한 오류 또는 오프라인이면 파일을 로컬에 남기고 다음 주기에 재시도한다. 같은 날 생긴 여러 조각은 해시로 구분한다. 분석에는 `python tools/analyze-diagnostics.py 묶음.zip --out 결과.json`을 사용한다. 설정 메뉴의 **진단 로그 묶음 만들기**에서 파일 목록과 크기를 확인한 뒤 ZIP을 만들 수도 있다.
