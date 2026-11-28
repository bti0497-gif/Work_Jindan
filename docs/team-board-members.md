# 전체게시판과 회원관리

## 기존 앱과의 대응

| Electron | 본앱 WPF | 데이터와 동작 |
| --- | --- | --- |
| BoardList.jsx | Board/TeamBoardWindow | 본사공지·전체게시판 전환, 제목·작성자 검색, 10개씩 이동, 관리자 기존 글 가져오기 |
| BoardView.jsx, firebaseBoardService.js | BoardPostWindow, CommunityService | 글 보기, 첨부 열기·저장, 댓글 조회·등록. 글 수정·논리 삭제는 글 작성자와 관리자에게 허용한다. |
| BoardWrite.jsx | BoardEntryWindow, BoardHtml, BoardEditor.html | 글 서식과 링크, 파일 최대 10개, 수정 충돌 시 입력 보관 |
| dataService.js, driveService.js | BoardAttachmentStore, ProjectCommunity | 공용 루트의 첨부 저장소만 탐색한다. |
| MemberList.jsx, firebaseMemberService.js | TeamMembersWindow, MemberEntryWindow, CommunityService | 관리자 목록, 기존 로그인 세션을 유지하는 계정 추가, 이름·직책·등급 수정, 활성·비활성 전환 |
| ChangePassword.jsx, firebaseIdentity.js | 설정 → 내 비밀번호 변경, ChangeOwnPasswordAsync | 현재 비밀번호로 재인증한 뒤 Firebase Auth 계정을 갱신한다. |

게시글과 댓글은 각각 `jindan_board_posts`, `jindan_board_comments`를 사용한다. 저장 전 `updateTime`으로 편집 판을 확인하고 Firestore 커밋에도 같은 조건을 넣는다. 첫 등록은 문서가 없을 때만 허용한다. 글쓰기 실패 또는 창 닫기 때 제목·HTML·첨부 선택을 사용자별 초안에 보관한다. 댓글 재시도는 같은 요청 ID를 사용한다. 게시판 목록과 본문은 창이 활성인 동안 15초 간격으로 갱신한다. 새로 고침 버튼으로 바로 조회할 수도 있다.

관리자는 **기존 글 가져오기**에서 해당 게시판만 내보낸 JSON을 선택한다. Electron이 저장하는 `jindan_db_전체게시판` 또는 `jindan_db_본사공지` 키의 레코드 배열, 단일 레코드, 해당 키가 들어 있는 백업을 읽는다. 같은 게시글 ID는 건너뛴다. WPF와 Electron의 로컬 저장소는 별개이므로 Electron의 로그인이 들어 있는 프로필 디렉터리 전체를 제공할 필요가 없다.

회원 프로필은 `jindan_members/{uid}`에 기록한다. 등급은 관리자 0, 일반 2다. 관리자는 자신의 등급을 낮추거나 자신의 계정을 비활성화할 수 없다. 초기 비밀번호와 변경 비밀번호는 Firebase Auth에만 사용하며 회원 필드와 작성 초안에 넣지 않는다. 관리자 추가 요청에서 프로필 저장 응답이 유실되면 같은 UID의 프로필을 먼저 다시 확인한다. 서버에서 부재를 확인한 경우에만 이번 요청에서 생성한 보조 계정을 정리한다.

## 공용 Drive 루트 설정

1. 관리자가 Electron의 `VITE_GOOGLE_DRIVE_FOLDER_ID` 또는 기존 대체 설정 `GOOGLE_DRIVE_FOLDER_ID`에 대응하는 **같은 공용 루트**를 확인한다. 특정 현장 프로젝트 폴더가 아닌 팀 공용 폴더를 지정한다.
2. 설치 루트의 `config/board-drive-root.id`에 그 ID 한 줄을 저장한다. 개발 실행에서는 `%LOCALAPPDATA%\Deojon\Jindan\config\board-drive-root.id`를 사용한다. 같은 폴더의 기존 `project-drive.json`과 로그인 사용자별 Drive 동의를 사용한다. 두 설정값은 저장소에 넣지 않는다.
3. 업로드 때 루트 직속 `.system`과 그 직속 `resources`를 차례로 확인한다. 이름의 대소문자 및 기존 `resouces` 철자를 허용한다. 후보가 둘 이상이면 중단한다. 없는 폴더는 업로드 때에만 만든다. 실제 OAuth 범위는 `https://www.googleapis.com/auth/drive`다.
4. 내려받거나 열 때는 해당 게시글의 첨부 ID인지 확인한 뒤 파일의 실제 부모까지 다시 검사한다. 글 저장에 실패해 첨부를 정리할 때는 그 작성 세션에서 업로드한 파일에 대해서만 휴지통 이동을 허용한다. 글 삭제나 첨부 제외는 기존 Drive 파일을 삭제하지 않는다.

Drive 접근은 게시판 전용 연결과 계약으로 제한한다. 프로젝트 탐색기의 도달 가능한 ID 목록과 시스템 폴더 보호 규칙은 공유하지 않는다. 문서·이미지 등 일반 첨부는 Windows 연결 프로그램으로 열고, 다른 확장자는 임시 폴더에서 파일을 선택해 보여 준다.

## 확인 순서

1. 시험용 회원으로 전체게시판에 서식 있는 글과 첨부를 올린다. Electron에서 본문·첨부를 확인하고 두 앱에서 댓글을 하나씩 등록한다.
2. 두 창에서 같은 글을 수정한다. 먼저 저장한 글이 유지되고 나중 창에 충돌 안내와 초안이 남는지 확인한다. 다른 일반 회원으로 글 수정·삭제가 제한되는지도 확인한다.
3. 관리자로 시험 계정을 만든 뒤 관리자 세션이 유지되는지 확인한다. 시험 계정의 직책·등급과 활성 상태를 변경하고 일반 회원의 메뉴 접근을 확인한다.
4. 시험 계정으로 **설정 → 내 비밀번호 변경**을 열고 다시 로그인한다.

합성 서버·Drive 및 WPF 검사 자료는 `artifacts/community-wpf-1128/`에 생성한다. WPF 시작 검사에 화면 검사가 포함된다. 해당 실행 파일의 `--community-screens` 인자로 96 DPI 화면 검사만 따로 실행할 수 있다.
