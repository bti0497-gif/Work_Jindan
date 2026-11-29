# Codex CLI 지원 판정

본앱에 포함된 CodexPolicy.json과 동일한 설정으로 설치된 CLI를 실행한다. 시험용 HOME·CODEX_HOME, 합성 PNG 두 장과 JSON 스키마를 사용한다. 공급자 주소는 루프백이며, 서버는 요청을 검사한 직후 종료 응답을 보낸다. 로그인과 모델 추론은 필요 없다.

- 후보 버전 검사 — `python tests/CodexCompatibility/probe.py`. 종료 0은 이미지 두 장, 구조화 출력 요청, 빈 도구 목록이 모두 확인됐다는 뜻이다. 종료 1은 지원 기준 불충족, 2는 요청을 관찰하지 못한 경우다. 지원 버전은 검사 후 코드 검토를 거쳐 CodexRunner의 정확한 버전 목록에 반영한다.
- 알려진 부적합 상태의 회귀 검사 — `python tests/CodexCompatibility/probe.py --expect-blocked`. 이는 지원 목록 등록 근거가 될 수 없다.
- 2026-11-29에 확인한 `0.171.0-alpha.13.2`는 두 이미지를 전송했고 응답 형식은 json_schema였다. 요청 최상위의 tools 외에 input의 additional_tools까지 펼치면 functions.exec, functions.wait 및 collaboration 도구가 남았다. 이 버전에서 실제 구독 로그인·보고서 전송은 차단된다. 새 버전도 명시적 검증 전에는 같은 제한을 받는다.
