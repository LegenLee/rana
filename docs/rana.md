## 배포 타겟

---

- 플랫폼: 웹, 데스크톱, 모바일
- 지원 운영체제: Windows, macOS, Linux, Android, ~~iOS~~(나중에)
- 대상: 세션에 메시지를 보낼 수 있는 창구를 제공하는 LLM을 사용하는 사용자

## 배포 방식

---

- 서버 설치기 하나와 클라이언트 여러 개.
- 서버 배포 대상은 Windows, Linux.
- 웹은 서버와 함께 제공하고, 데스크톱과 앱 같은 클라이언트는 별도 설치. 웹 서버에서 공식 다운로드 링크 안내하면 딱일 듯.
- 별도 관계형 db 연결은 서버 설치할 때 물어보기. 기본값을 sqlite로.
- 나중에 관리자가 설정에서 db 연결 바꿀 수 있게.
- 웹 서버 인증서는 설치할 때 물어보기.
- 리눅스는 appimage나 docker로 배포하면 될듯

## 뭘 위한 프로그램인가

---

JIRA 같은 업무 관리 프로그램임

- 채팅도 있음
- 개발자는 화면을 작게 띄워 구석에 박아 TODO로도 쓸 수 있음
- 프로젝트 관리자는 업무 진행률이랑 현황 볼 수 있음
  근데 여기다 뭘 더할 것인가?
- LLM (Claude Code, Codex) 연동을 넣을 거임
- 프로젝트 관리자가 LLM에 프롬프트를 주면 프로젝트를 만들어주고, 업무목록을 만들어줌
- 개발자는 LLM에게 프롬프트 줘서 작업 확인하고, 만들고, 올리고, 상태 반영함
- 업무가 바뀌면 시스템 채팅방에, 틀어놓은 LLM 세션에 메시지가 감 (CronSchedule 안 써도 되게)
- 업무를 수행하면 LLM이 Kanban을 옮기고, 마찬가지로 프로젝트 담당자에게 메시지가 감
- 제출용 업무 보고 써 달라고 하면 목록 가져와서 원하는대로 써줌

## 핵심 기능

---

- LLM 프로그램 연동 (핵심 0)
  - 지원 LLM 도구는 Claude Code CLI, VSCode Claude Code, VSCode Codex, Claude Code Desktop, Codex Desktop.
  - 접근 방식은 LLM → 로컬 MCP 서버 → 데스크톱 IPC 또는 백엔드 REST(PAT). 프로그램을 사용하는 사용자가 결정함.
  - LLM의 기본 권한은 사용자 계정 권한을 따르고, 사용자 계정 권한 내에서 권한 제약을 걸 수 있음
  - 세션 푸시 (0단계 PoC로 확인, 결과는 저장소 poc/README.md)
    - Claude Code: Channels(MCP 서버가 notifications/claude/channel로 알림을 넣음). 리서치 프리뷰라 직접 만든 채널은 --dangerously-load-development-channels로 띄워야 함. 지금은 CLI에서만 확인됨
    - Codex: codex queue --thread <세션 ID> --message로 열려 있는 세션에 바로 들어감. 다만 사용자가 친 메시지와 똑같이 들어가 지시로 받아들임
    - 알림에는 작업 번호와 변경 종류만 넣음. 작업 제목, 설명처럼 남이 쓴 글은 넣지 않음. 자세한 내용은 MCP 도구(get_task 등)로 조회하게 안내
    - Codex로 보내는 문장은 라나가 정한 틀로만 만듦. 예: [Rana 알림] RANA-1이 그대에게 할당됨. 사용자가 시키기 전에는 작업을 시작하지 말 것. 자세한 내용은 rana MCP의 get_task로 조회
    - Codex 세션 ID는 공식 codex app-server 프로토콜로 찾는 길을 먼저 확인. 안 되면 ~/.codex의 세션 파일에서 작업 폴더가 같은 가장 최근 세션을 고름
    - 알림 하나마다 모델이 한 턴씩 돌아 사용량이 듦. LLM 세션에는 내 작업의 할당과 상태 변경만 보냄
- 프로젝트 관리 (핵심 1)
  - Git 저장소 연동 (이력, 커밋 해시 같은 거 표시용. Github와 Gitlab를 먼저 해봄)
  - Kanban, List, Calendar로 볼 수 있는 업무 목록
  - 업무 상태 이름은 시작 전, 작업 중, 완료를 기본 값으로. 프로젝트마다 수정 가능. 상태의 이름은 자유대로, 분류는 시작 전, 작업 중, 완료 중 하나를 무조건 골라야 함. 완료는 하나만 있어야 함.
  - 권한 관리 (누가 여기에 접근할 수 있고 뭘 할 수 있는지)
  - 프로젝트 삭제는 휴지통으로 (소프트 삭제)
    - 프로젝트 삭제는 프로젝트 관리자(소유자 포함), 관리자만
    - 휴지통에 있는 동안 그 프로젝트 키는 다른 프로젝트가 사용 못 함
- 채팅 (핵심 2)
  - 채팅에 프로젝트나 작업을 레퍼런스로 달아줄 수 있고, 누르면 바로 이동함
  - 개인 채팅, 단체 채팅, 시스템 채팅이 있음. 프로젝트에 묶이지 않음
  - 단체 채팅에 나중에 들어온 사람도 이전 메시지를 볼 수 있음
  - 단체 채팅 만들기는 시스템 역할 동작. 기본값은 모두 허용
  - 시스템 채팅방: 사용자마다 하나. 업무 변경 같은 시스템 메시지가 옴. 읽기 전용이라 메시지를 보낼 수 없고, 나가거나 지울 수 없음
  - 관리자도 자기가 속하지 않은 채팅은 볼 수 없음
- 알림 (핵심 3)
  - 작업이 할당될 때, 작업 상태가 바뀔 때, 나랑 채팅, 채팅에 멘션 등에 알림 보냄
  - 메일일 수도, 웹 또는 앱 PUSH 알림일 수도, 사용자 LLM에 던지는 메시지일 수도 있음
  - 채팅은 PUSH 알림으로만 보냄.
  - 푸시 중계 서버 하나 두기로. 앱 푸시는 본문 없이 id만.

## 그러기 위한 뼈대

---

- 사용자 관리
  - 가입은 관리자가 계정을 만들어 주는 방식만 (스스로 가입 없음). 만들 때 셋 중 하나를 고름
    - 일회용 비밀번호만 생성: 화면에 한 번만 표시되고 관리자가 보고 전해 줌. 사용자는 로그인 후 비밀번호와 프로필을 설정해야 함
    - 비밀번호까지 정해서 전달: 관리자가 아이디와 비밀번호를 전해 주고 사용자는 그대로 씀. 프로필은 설정해야 함
    - 프로필까지 작성해서 전달: 로그인하고 바로 씀
    - 프로그램 설정의 [첫 로그인 시 비밀번호 변경]을 켜면, 관리자가 정한 비밀번호도 첫 로그인 때 바꾸게 함
    - 일회용 비밀번호는 72시간 안에 쓰지 않으면 무효. 서버에는 해시만 남김
  - 아이디 규칙 (코드는 server/src/Rana.Core/Accounts/Username.cs)
    - ASCII 라틴 문자, 숫자, _ - . 만 씀
    - 문자로 시작하고, 문자나 숫자로 끝남. 기호는 연달아 쓸 수 없음 (멘션 뒤 마침표 등과 헷갈리지 않게)
    - 최대 128자
    - 예약어 금지: admin, administrator, root, system, sys, rana, bot, owner, moderator, support, help, api, me, null, undefined, anonymous, unknown, deleted, everyone, all, here, channel
    - 대소문자는 구분하지 않음. 화면에는 입력한 그대로 보여 주고, 중복 검사와 로그인 조회는 소문자로 바꾼 정규화 필드로 함
  - 계정 관리 (이름 변경, 정보 변경 등). 2026-12-07 결정
    - 관리자 API: 사용자 목록, 조회, 수정, 관리자 권한 주고 빼기, 삭제, 복구, 잠금 해제
      - 목록은 limit(기본 50, 최대 200)과 offset으로 나누고 전체 수를 함께 줌. 아이디 순. 아이디, 이름, 이메일 부분 일치 검색(대소문자 무시). 삭제된 사용자는 includeDeleted일 때만
      - 응답에 비밀번호 해시, securityStamp, 실패 횟수 같은 내부 값은 싣지 않음
    - 수정은 PATCH: 보낸 필드만 바꾸고 null을 보내면 지움 (JSON Merge Patch, RFC 7396). PUT으로 통째로 바꾸면, 낡은 화면에서 저장할 때 다른 관리자가 바꾼 값(관리자 권한 등)을 되돌릴 수 있음
    - 아이디는 바꿀 수 없음 (@멘션과 기록이 어긋나지 않게). 화면 이름(name)은 바꿀 수 있음
    - 마지막 관리자는 삭제하거나 강등할 수 없음. 두 관리자가 동시에 서로를 내리거나 지워도 0명이 되지 않게 함. 다른 관리자가 있으면 자기 자신을 강등하는 것은 됨
      - 남은 관리자가 실제로는 로그인할 수 없으면(일회용 비밀번호가 만료된 채 한 번도 들어오지 않음 등) 관리 작업을 할 사람이 없어짐. 그때는 서버 명령 create-admin으로 새 관리자를 만들어 복구함
    - 삭제: 소프트 삭제. 그 사용자의 모든 세션과 갱신 토큰을 바로 끊음. 아이디는 계속 예약되고, 이메일은 비워 다른 계정이 쓸 수 있게 함. 자기 자신은 삭제할 수 없음
      - 삭제된 계정의 아이디를 다시 쓰게 하지 않음 (2026-12-08 결정). 아이디는 바꿀 수 없고 다시 쓰이지도 않으므로, 본문의 @아이디 멘션을 쓴 그대로 텍스트로 두고 보여 줄 때 찾으면 됨. 재사용을 허용하면 멘션을 저장할 때 사용자 id 토큰으로 바꾸고, 편집, 내보내기, MCP 응답에서 다시 풀어야 함
    - 복구: 새 일회용 비밀번호를 발급해 돌려줌 (예전 비밀번호는 되살아나지 않음). 이메일 없이 돌아옴
    - 잠금 해제: 비밀번호는 그대로 두고 로그인 잠금만 풂
    - 이메일은 지금 확인 절차 없이 바뀜 (로그인이나 비밀번호 재설정에 쓰지 않으므로). 알림이나 비밀번호 재설정에 쓰게 되면 그때 확인 절차를 넣음
    - 내 프로필(PATCH /me): 이름, 이메일, 언어, 시간대. 비밀번호를 바꾸기 전에도 고칠 수 있음 (첫 로그인 화면 하나에서 함께 정하게). 프로필을 채우는 것은 강제하지 않고 첫 로그인 화면이 권함
  - 인증 관리 (비밀번호 변경, 토큰 발급 등)
    - 비밀번호를 잊으면 관리자가 새 일회용 비밀번호를 발급 (메일 서버 없어도 됨)
    - 백엔드가 특정 프레임워크(ASP.NET Identity 등)에 묶이지 않도록 표준 방식만 씀
      - 비밀번호: PBKDF2-HMAC-SHA512(OWASP 권고 210,000회)를 PHC 형식 문자열로 저장. 예: $pbkdf2-sha512$i=210000$<salt>$<hash>. 해시 전에 NFC로 정규화. 매개변수가 약해지면 로그인 성공 때 다시 해시
      - 비밀번호 정책: 8~128자. 길이는 NFC 정규화 뒤의 글자(코드 포인트) 수로 셈. 대문자·특수문자 같은 조합 규칙은 두지 않음 (NIST SP 800-63B). 새 비밀번호가 지금 것과 같으면 거절
      - 로그인 실패 잠금: 5번 연속 실패하면 15분 잠금 (failedLoginCount, lockoutEnd)
      - 비밀번호 해시는 서버 전체에서 동시에 도는 수를 제한함 (2026-12-08 결정). 로그인 요청마다 PBKDF2가 돌고 없는 아이디에도 더미 해시가 돌아, 로그인 없이 CPU를 소진시킬 수 있기 때문. IP별 속도 제한은 리버스 프록시 설정(ForwardedHeaders)을 정할 때 함께 둠 (그 전에는 프록시 뒤의 모든 사람이 한 IP로 보임)
        - 해시 자리를 먼저 얻은 뒤 로그인 시도를 선점함. 거꾸로 하면 대기열이 넘쳐 429가 날 때 시도 횟수만 쓰여, 공격자가 대기열을 채우는 동안 정상 사용자가 잠김
        - ForwardedHeaders를 정할 때는 믿을 프록시(KnownProxies, KnownNetworks)가 보낸 헤더만 받음. 그러지 않으면 공격자가 X-Forwarded-For를 바꿔 가며 IP별 제한을 피하고 감사 집계 행을 무제한으로 늘림
        - 없는 아이디, 틀린 비밀번호, 잠긴 계정 모두 같은 오류(invalid_credentials)와 비슷한 시간으로 답함 (해시 한 번만큼은 같게 맞추고, DB 쓰기의 작은 차이는 남음). 잠긴 동안 비밀번호가 맞을 때만 다르게 답하면 잠긴 동안에도 비밀번호를 시험할 수 있게 되기 때문
        - 비밀번호를 검증하기 전에 시도 한 번을 DB에서 원자적으로 선점함. 잠기지 않았고 시도 횟수가 한도 미만일 때만 선점되므로, 동시에 요청을 많이 보내도 한 번에 검증되는 것은 최대 5개. 비밀번호가 맞으면 선점한 시도를 돌려줌
        - 시도 횟수가 한도에 닿았는데 잠금이 없는 상태(검증 도중 요청이 끊긴 경우)는 다음 시도 때 정식 잠금으로 바꿈
        - 비밀번호 변경에서 현재 비밀번호가 틀린 것도 같은 횟수에 넣음 (세션을 훔친 사람의 추측을 막으려는 것)
      - 세션: 웹은 쿠키, 데스크톱과 앱은 액세스·갱신 토큰. ASP.NET은 인증 미들웨어만 빌려 쓰고, 갱신 토큰과 PAT는 우리 테이블에 해시로 저장
        - 로그인 한 번이 sessions 테이블의 행 하나. 웹 쿠키와 JWT에 세션 id(sid)를 넣고, 갱신 토큰도 세션에 묶음. 요청마다 사용자(삭제 여부, securityStamp)와 세션(폐기, 만료)을 한 쿼리로 확인 (2026-12-07 결정. Valkey는 공식 Windows 빌드가 없고, 서버 메모리는 재시작하면 모두 로그아웃되어 쓰지 않음)
          - 세션 만료: 웹은 14일이고 쓸 때마다 14일 뒤로 밀리되, 로그인한 때부터 90일을 넘지 않음 (훔친 쿠키를 가끔씩 써서 영원히 살려 두지 못하게. 2026-12-07 결정). 웹 쿠키는 세션 id만 나르고 만료는 서버의 세션 행이 정함. 쿠키 수명은 90일 상한과 같고, 쿠키 자체의 슬라이딩은 쓰지 않음 (ASP.NET 쿠키는 수명의 절반이 지나야 다시 발급되어 쓰는 중에도 7~14일 만에 끝날 수 있음). 웹에는 재발급 단계가 없으니 401이면 세션이 끝난 것이라 로그인 화면으로 감. 데스크톱과 앱은 30일이고 갱신할 때 30일 뒤로 밀리며 상한이 없음 (2026-12-07 결정). 갱신 토큰만 훔쳐 정상 기기와 함께 쓰면 재사용 탐지에 걸림. 기기를 통째로 잃었으면 훔친 쪽 혼자 갱신하므로 탐지되지 않아, 기기 목록에서 끊거나 비밀번호를 바꾸기 전까지 살아 있음
          - 마지막 사용 시각(lastSeenAt)은 5분에 한 번만 새로 씀 (SQLite 쓰기를 줄이려고). 웹 세션의 만료도 그때 밂
          - 로그아웃은 그 세션만 끝냄. 같은 세션의 쿠키, 액세스 토큰, 갱신 토큰이 다음 요청부터 막히고 다른 기기는 그대로
          - 비밀번호를 바꾸면 그 사용자의 다른 세션을 모두 끝냄. 웹에서 바꾸면 지금 세션은 남기고 새 쿠키를 줌. 데스크톱과 앱에서 바꾸면 지금 세션도 끝나 다시 로그인함
          - 일회용 비밀번호 재발급과 갱신 토큰 도난 판정은 그 사용자의 모든 세션을 끝냄
          - 정리: 하루에 한 번(서버를 켜고 1분 뒤, 그 뒤 24시간마다) 끝난 지 30일이 지난 세션과 만료된 갱신 토큰을 지움. 교체되었지만 만료 전인 갱신 토큰은 재사용 탐지에 필요해 남김
          - 로그인된 기기 목록: GET /api/v1/me/sessions (살아 있는 내 세션만, 지금 세션에 current 표시). DELETE /api/v1/me/sessions/{id}로 다른 기기를 로그아웃시킴. 남의 세션이나 없는 id는 똑같이 404 session_not_found (있는지 알려 주지 않음). 지금 웹 세션을 고르면 쿠키도 지움
        - 웹: HttpOnly 쿠키(SameSite=Lax). 쿠키로 상태를 바꾸는 요청에는 CSRF 토큰(로그인 뒤 GET /api/v1/auth/csrf로 받아 X-CSRF-TOKEN 헤더에 실음)
        - 데스크톱과 앱: 15분짜리 JWT 액세스 토큰과 30일짜리 갱신 토큰. 갱신 토큰은 쓸 때마다 새것으로 바뀜
          - 갱신에 쓰여 이미 교체된 토큰(replacedById가 있는 것)이 다시 오면: 교체된 지 30초 안이면 응답을 잃은 정상 재시도로 보고 거절만 함 (30초 유예는 2026-12-07 결정. 대가로 이 창 안에서는 도난을 알아채지 못함)
          - 30초가 지나서 왔고, 토큰이 아직 만료되지 않았고, 토큰의 세션이 아직 살아 있고, 토큰에 새긴 securityStamp가 사용자의 지금 값과 같을 때만 도난으로 봄. 그때는 사용자의 securityStamp를 갈아 모든 세션(웹 쿠키, 액세스 토큰, 갱신 토큰)을 끝냄. 만료되었거나 이미 끝난 세션의 토큰은 거절만 함 (오래된 토큰 하나로 사용자를 몇 번이고 로그아웃시킬 수 없게. 로그아웃이나 기기 목록에서 끊은 세션도 마찬가지라, 수상한 기기를 끊은 사용자가 그 기기의 옛 토큰으로 다른 기기까지 로그아웃당하지 않음). 첫 판정이 stamp를 바꾸므로 경보는 한 번만 울림
          - 데스크톱과 앱이 지킬 규칙: 갱신 요청이 응답 없이 실패하면 30초 안에만 재시도한다. 그 뒤에도 실패하거나 401이면 토큰을 버리고 다시 로그인한다. 실패한 갱신 토큰을 나중에 다시 쓰지 않는다 (다음 주기에 쓰면 도난으로 판정되어 웹까지 모든 세션이 끊김)
          - 로그아웃이나 비밀번호 변경으로 폐기된 토큰은 거절만 함 (오래된 기기가 깨어나도 다른 기기의 세션을 끊지 않게)
          - 갱신 토큰에 처음 로그인할 때의 securityStamp를 새기고, 갱신할 때 사용자의 지금 값과 다르면 거절함. 전체 폐기와 진행 중인 갱신이 겹쳐 폐기를 피한 토큰(PostgreSQL READ COMMITTED)도 다음 갱신에서 막힘
          - 같은 토큰으로 동시에 갱신하면 하나만 이김 (원자적으로 선점). 다른 갱신에 진 쪽은 위의 재사용 규칙을 따르고, 로그아웃이나 비밀번호 변경과 겹쳐 진 쪽은 거절만 함
          - 선점과 새 토큰 저장은 한 트랜잭션 (중간에 요청이 끊겨도 옛 토큰이 교체된 채로 남지 않게)
        - 요청마다 securityStamp와 세션을 확인하므로, 로그아웃, 비밀번호 변경, 일회용 비밀번호 재발급이 15분짜리 액세스 토큰에도 바로 반영됨
        - 쿠키 암호화 키와 JWT 서명 키는 서버 데이터 폴더(Rana:DataDirectory)에 둠. 새로 만드는 폴더는 700, 키 파일은 처음부터 600으로 임시 파일에 쓴 뒤 옮김
        - 이미 있는 데이터 폴더의 권한은 바꾸지 않음 (다른 uid 소유의 볼륨에서도 뜨게, 운영자가 준 그룹 권한을 지우지 않게). 그룹이나 다른 사용자에게 열려 있으면 시작 로그에 경고
      - /api 아래 응답은 Cache-Control: no-store (토큰, 일회용 비밀번호가 캐시에 남지 않게)
      - 필수 값이 빠졌거나 null인 요청은 400 invalid_request. JSON이 아닌 본문은 415 invalid_request
        - 로그인과 갱신에는 CSRF 토큰이 없음. HTML 폼이 보낼 수 있는 형식(text/plain 등)을 받지 않는 것과 CORS를 열지 않는 것으로 막음
      - 일회용 비밀번호: 헷갈리는 글자(0 O, 1 l I)를 뺀 16자. 이것으로 로그인한 사용자는 비밀번호를 바꾸기 전까지 다른 API를 쓸 수 없음 (/me, 비밀번호 변경, 로그아웃, 갱신만 됨. 관리자 여부도 요청마다 DB에서 읽어, 강등하면 이미 로그인한 세션에서도 바로 막힘)
    - 첫 관리자는 서버 명령으로만 만듦: Rana.Api create-admin <아이디>. 일회용 비밀번호를 터미널에 한 번 보여 줌. 웹에서 첫 관리자를 만드는 화면은 설치 직후 남이 먼저 차지할 틈이 생겨 두지 않음
    - 오류 응답은 Problem Details(RFC 9457)에 기계가 읽을 code와 params를 더한 모양. detail은 요청 언어로 만든 문구 (기술 스택의 다국어 참고)
      - 인증 미들웨어와 라우팅이 내는 오류도 같은 모양: 로그인 필요 401 unauthorized, 권한 없음 403 forbidden, 없는 경로 404 not_found, 허용하지 않는 메서드 405 method_not_allowed, 처리하지 못한 서버 오류 500 internal_error (예외 내용은 싣지 않음)
- 데이터 저장
  - sqlite로 저장하고, 사용자가 원한다면 관계형 db 연결. ORM으로 대응할 것.
  - 지원할 연결은 postgresql, ~~mysql, mariadb~~ (나중에 필요해지면)
  - 백업과 불러오기를 지원하고, 데이터 이사(db 옮기기)는 내부적으로 이 기능을 사용.
  - 기본 키는 uuidv7 사용.
  - 휴지통(소프트 삭제된 작업, 프로젝트 등) 보관 기간은 기본 7일, 프로그램 설정에서 변경. 지나면 영구 삭제. (사용자는 제외. 기록이 사용자를 가리키므로 영구 삭제하지 않음)
    - 복원과 즉시 영구 삭제는 프로젝트 관리자(소유자 포함), 관리자만
  - 테이블과 칼럼 이름은 snake_case (EFCore.NamingConventions). 열거형도 snake_case 문자열로 저장. 백엔드를 바꿔도 그대로 읽히게
  - 시간은 utc로 저장.
    - 단 시작일, 마감일처럼 날짜만 있는 값은 UTC로 바꾸지 말고 날짜 타입(DateOnly)으로 저장
- 파일 저장
  - 용도는 프로젝트 파일 및 프로젝트 지식 파일, 작업 첨부파일, 채팅 첨부파일 용도로만.
  - 로컬 저장소 기본값, s3 api 지원
  - File은 저장된 바이트만 다루고, 용도는 도메인별 조인 테이블(TaskAttachment, ProjectFile, KnowledgeFile, ChatAttachment)로 연결
  - 올리기와 내려받기는 도메인 경로로만 (예: /tasks/{id}/attachments/{fileId}). 권한 검사는 그 도메인 기준. 올리기와 연결은 한 트랜잭션
  - 파일 하나는 한 곳에서만 씀. 다른 곳에도 필요하면 복사
  - 휴지통 여부는 주인(작업, 프로젝트 등)을 따름. 어디에서도 가리키지 않는 File은 24시간 뒤 정기 작업이 저장소에서 지움
  - LLM은 파일을 데이터로만 취급하게 하는 시스템 프롬프트 필수

## 사용자는 무엇인가

---

- 관리자: 슈!퍼!어!드!민. 역할에 따른 권한 제한을 받지 않음. 여럿 둘 수 있음 (인수인계용). 마지막 관리자는 삭제하거나 강등할 수 없음. 단, 자기가 속하지 않은 채팅은 볼 수 없음.
- 일반 사용자: 역할에 따른 권한 제한을 받음

### 역할

- 무엇을 할 수 있는지(동작)를 지정하는 그룹. 권한 검사는 동작 단위로 하고, 페이지는 동작을 묶어 보여 주는 단위일 뿐
  - 예: 프로젝트 > 프로젝트 읽기 [*], 프로젝트 생성 [ ], 프로젝트 수정 [ ], ...
- 시스템 스코프: 프로젝트 생성, 설정 변경, 단체 채팅 만들기
  - 시스템 설정에서 정의
- 프로젝트 스코프: 프로젝트의 업무 상태 변경, 작성, 댓글 등
  - 프로젝트마다 따로 정의. 새 프로젝트를 만들면 기본 역할 묶음(예: 구성원, 열람자)을 복사해 넣고, 이후 프로젝트에서 고침
- 동작마다 스코프는 하나. 동작 목록은 코드에 고정
  - 2026-12-09 결정: 코드에서 시스템 동작과 프로젝트 동작을 다른 타입으로 둠 (시스템 동작을 요구하는 자리에 프로젝트 동작을 넣으면 컴파일되지 않게)
- 한 사람이 역할을 여럿 가지면 권한은 합집합 (허용 규칙만 있음)
- 2026-12-08 결정 (권한 리뷰 반영)
  - 1단계 동작 목록
    - 시스템: project.create(프로젝트 만들기), chat.create_group(단체 채팅 만들기, 2단계에서 씀)
    - 프로젝트: project.update(이름, 설명), status.manage(상태와 분류), task.create, task.update(제목, 내용, 담당자, 날짜), task.change_status(완료로 옮기기 포함), task.delete(휴지통으로), comment.create, tag.create, member_tag.create(프로젝트 구성원 태그 만들기), member_tag.assign(구성원에게 프로젝트 구성원 태그 붙이고 떼기). 두 동작은 2026-12-09 추가
    - 동작으로 두지 않는 것: 구성원 관리와 휴지통 복원, 영구 삭제는 프로젝트 관리자와 관리자만. 자기 댓글 고치기와 지우기는 늘 됨
    - 동작 키는 뜻도 스코프도 바꾸지 않음. 바꿔야 하면 새 키를 만듦 (같은 키를 다른 뜻으로 다시 쓰면 옛 역할에 남은 키가 새 권한을 주게 됨)
  - 관리자 전용 (어떤 동작으로도 열지 않음): 프로그램 설정, 역할 만들기와 고치기, 기본 역할 지정, 역할 배정. 프로그램 설정에는 휴지통 보관 기간, 웹훅 도메인 허용 목록, PAT 기간, DB 연결처럼 보안과 데이터에 닿는 것이 들어 있어, 역할로 주면 권한 상승 경로가 됨. 나중에 맡길 설정이 생기면 그것만 담은 좁은 동작을 그때 정함
  - 기본 역할: 마이그레이션 바로 뒤에 시스템 역할 하나를 심음 (이름은 서버 기본 언어, 처음 동작은 단체 채팅 만들기와 프로젝트 만들기). 새 계정에 저절로 배정하고, 관리자가 사람마다 뺄 수 있음. 위의 "단체 채팅 만들기는 기본값으로 모두 허용"을 이렇게 구현함
    - 기본 역할은 늘 정확히 하나. 지울 수 없고, 기본 표시를 직접 끌 수 없음. 다른 역할을 기본으로 지정하는 것만 됨
    - 기본을 바꿔도 이미 있는 계정의 배정은 그대로 (소급하지 않음)
    - 계정을 만들 때 역할 목록을 생략하면 기본 역할, 빈 목록이면 역할 없음, 목록을 주면 그것을 배정함
  - 역할 배정은 하나씩 더하고 뺌. 통째로 바꾸면 낡은 화면에서 저장할 때 다른 관리자가 회수한 역할이 되살아남
  - 역할의 동작 목록은 편집 화면에서 통째로 저장하되, 역할에 버전을 두어 낡은 버전으로 저장하면 거절함 (회수한 동작이 되살아나지 않게)
  - 역할을 만들 때 동작 목록을 생략하면 동작이 없는 역할로 만듦. 역할 수정에 기본 표시(isDefault)를 보내면 400 (기본은 "다른 역할을 기본으로 지정"으로만 바뀜)
  - 역할 이름은 1~64자. 앞뒤 공백을 지우고 NFC, 소문자로 맞춘 값이 같으면 같은 이름 (같은 스코프, 같은 프로젝트 안에서 중복 불가)
  - 시스템 역할 배정에는 시스템 역할만, 프로젝트 역할 배정에는 그 프로젝트의 역할만 쓸 수 있음 (DB 제약, API, 판단 로직 세 겹으로 막음)
  - 거부: 역할에 동작이 없으면 403 permission_denied이고 params에 동작 키를 담음. 역할과 상관없는 거부(관리자 API 등)는 forbidden. 다만 프로젝트 관리가 필요한 일은 403 project_admin_required, 소유권 넘기기는 403 project_owner_required로 무엇이 필요한지 알림 (2026-12-15 결정)
  - 프로젝트 판단의 결과는 셋: 허용, 거부(구성원인데 동작이 없음, 403 permission_denied), 없음(구성원이 아님, 404 project_not_found. 프로젝트가 있다는 것도 드러내지 않음). 관리자는 예외
  - 프로젝트 읽기는 동작이 아니라 구성원이면 됨. 열람자 역할은 동작이 없는 역할. 소유자는 구성원 행과 상관없이 늘 구성원이자 프로젝트 관리자 (소유권을 넘긴 뒤에야 구성원에서 뺄 수 있음)
  - 관리자는 구성원이 아니어도 모든 프로젝트 동작을 가짐. 다만 휴지통에 있는 프로젝트에는 관리자를 포함해 누구도 동작이 없음. 휴지통의 프로젝트는 복원할 수 있는 사람(프로젝트 관리자와 관리자)에게만 보이고(거부), 그 밖의 구성원에게는 없는 것(404). 복원과 영구 삭제는 따로 검사
  - 삭제된 사용자를 복구하면 예전 역할 배정도 돌아옴 (관리자 권한과 같음)
  - 권한은 요청마다 DB에서 읽음. 역할이나 배정이 바뀌면 이미 로그인한 세션에도 다음 요청부터 반영됨
  - 비밀번호 변경 대기 중인 사용자는 판단 로직이 아니라 엔드포인트 필터에서 막음. 동작 목록과 내 권한도 비밀번호를 바꾼 뒤에 볼 수 있음
  - 화면용: 동작 목록 API(역할 편집 화면), 내 권한 API(관리자 여부와 내 시스템 동작)
  - 모든 API 엔드포인트가 "익명 허용 / 비밀번호 변경 전 허용 / 인증과 필터를 가짐" 중 하나인지 테스트로 확인함 (새 엔드포인트에서 인가를 빠뜨리지 않게)
  - 프로젝트 역할의 API와 새 프로젝트에 기본 역할 묶음을 복사하는 일은 프로젝트와 함께 만듦

### 프로젝트 범위

- 프로젝트 관리자: 그 프로젝트 안에서만 역할 제한을 받지 않음. 이 문서에서 '프로젝트 관리자'라 하면 소유자를 포함함
  - 프로젝트 관리자는 프로젝트 관리자나 관리자가 임명함
  - 소유자: 권한은 프로젝트 관리자와 같고, 누가 만들었는지 구분하는 용도일 뿐. 프로젝트를 만든 사람. 양도 가능, 삭제 불가. (프로젝트 삭제하면 같이 날라감)
  - 관리자는 언제든 소유자를 바꿀 수 있음
- 프로젝트 일반 사용자: 프로젝트 역할(프로젝트 스코프 동작)에 따른 권한 제한을 받음
- 프로젝트 구성원 태그 (2026-12-09 결정): 구성원이 그 프로젝트에서 맡은 일(fe, be 등)이나 사람의 구분을 보여 주는 표시용 태그. 사람과 LLM이 작업을 나누거나 사람을 고를 때 봄
  - 그 프로젝트 안에서만 유효함. 프로젝트마다 태그 목록을 두고, 구성원에게는 그 목록에서 골라 붙임
  - 작업 태그(Tag)와 다른 목록임
  - 권한과 관계없음. 프로젝트 역할(권한 묶음)과 무관하고, 권한 판단은 이 태그를 읽지 않음
  - 태그 만들기(member_tag.create)와 구성원에게 붙이고 떼기(member_tag.assign)는 다른 동작임. 그 동작을 가진 구성원과 프로젝트 관리자가 함 (관리자도 됨)
  - 태그의 이름 바꾸기와 지우기는 동작으로 두지 않고 프로젝트 관리자와 관리자만 함
  - 태그 만들기, 고치기, 지우기, 붙이기, 떼기는 프로젝트 설정의 변경이라 감사 로그에 남김
- 2026-12-15 결정 (프로젝트 단계 설계)
  - 프로젝트 키는 1단계에서 바꿀 수 없음. 작업 본문의 작업 번호(RANA-123)가 깨지지 않게, 바꾸기는 옛 키를 별칭으로 남기는 일과 함께 나중에 함
  - 새 프로젝트에 넣는 기본 역할 묶음은 코드에 고정함 (1단계에서는 관리자가 틀을 고치지 못함). 구성원: task.create, task.update, task.change_status, task.delete, comment.create, tag.create. 열람자: 동작 없음. 이름은 서버 기본 언어로 넣고 이후 프로젝트에서 고침
  - 새 프로젝트에는 기본 상태(시작 전, 작업 중, 완료)도 함께 넣음. 상태를 고치는 API는 작업 단계에서 만듦
  - 프로젝트 역할을 만들고 고치고 지우고 배정하는 일은 동작으로 열지 않고 프로젝트 관리자와 관리자만 함 (권한을 바꾸는 일이라)
  - 휴지통 보관 기간은 프로그램 설정 기능이 생기기 전까지 설정 파일(Rana:Trash:RetentionDays, 기본 7일)로 둠. 정리 작업이 기간이 지난 프로젝트를 영구 삭제함. 즉시 영구 삭제는 휴지통에 있는 프로젝트만 됨
  - 휴지통에 있는 프로젝트는 복원과 영구 삭제 말고는 고칠 수 없음 (409 project_in_trash)
  - 구성원은 초대와 수락 없이 바로 넣음. 넣을 때 프로젝트 역할을 함께 받고, 생략하면 역할 없이 넣음 (읽기만 됨). 이미 구성원이면 409. 본인은 스스로 나갈 수 있음 (소유자는 소유권을 넘긴 뒤에만)
  - 소유권을 받는 사람은 그 프로젝트의 살아 있는 구성원이어야 함. 넘긴 사람은 구성원으로 남고 프로젝트 관리자가 됨. 소유권은 소유자와 관리자만 넘김
  - 사용자 찾기 API: 로그인한 누구나 씀. 아이디와 이름 부분 일치, 살아 있는 사람만, id와 아이디와 이름만 줌 (이메일은 주지 않음). 20개까지. 구성원을 넣을 때와 2단계 채팅의 멘션에 씀
  - 사용자를 삭제해도 구성원 행, 프로젝트 역할, 구성원 태그는 남김 (복구하면 돌아옴). 구성원 목록에는 삭제 표시와 함께 보임. 소유자가 삭제되면 관리자가 소유권을 넘겨 줌
  - 프로젝트 목록(GET /projects)은 관리자에게도 자기가 구성원인 것만 줌. 전체 목록은 관리자 API(/admin/projects)로 봄 (휴지통 포함)
  - 구성원을 넣고 뺄 때의 감사 기록 (구현 리뷰 반영): 권한이 생기고 없어지는 일은 어느 경로로 일어나든 같은 사건으로 남김 (시스템 역할과 같음)
    - project.member_added와 project.member_removed는 사람만 남김. 빠질 때 붙어 있던 구성원 태그는 수만 남김 (표시용이라)
    - 함께 생기거나 없어지는 역할은 역할마다 project_role.assigned와 project_role.unassigned로 남김 (cause added, removed, left)
    - 프로젝트 관리자 여부는 project.admin_appointed와 project.admin_dismissed로 남김 (cause added, removed, left). 소유권을 넘긴 사람이 프로젝트 관리자가 될 때도 admin_appointed (cause owner_changed)

## 프로그램 공통

---

- 실시간 푸시 알림. 얘 없으면 시체
  - 기본값은 본인의 작업이 변경, 본인에게 메시지 왔을 때

## 데스크톱

---

- 채팅, 작업, 설정 탭 3개
- 얘가 LLM이랑 통신할거임
- 맨 위에 띄우기 같은 거로 항상 상단 창으로 뜸
- 서버 연결은 아이피나 도메인 입력해서 하면 될듯?

## 웹

---

- 채팅, 작업, 설정, 대시보드 탭 4개
- 조금 더 KPI 보는 용도임
- 관리자는 전체 프로젝트 현황, 프로젝트 현황, 전체 사용자 작업 현황, 특정 사용자 현황을 보는 대시보드 제공
- 사용자는 본인 프로젝트 현황만 보는 대시보드 제공

## 앱

---

- 채팅, 작업, 설정 탭 3개
- 핵심은 채팅에 가까움
- 서버 연결은 qr 찍어서 하면 될듯?

## 사용자 LLM이 하는 거

---

- 프로젝트 조회
  - 작업 조회, 생성, 수정 (완료로 옮기기 포함), 삭제 (휴지통)
  - 작업 댓글 조회, 작성
  - 파일 읽기 (작업 첨부, 프로젝트 파일, 프로젝트 지식 파일)
- 프로젝트 생성

## 사용자 LLM이 하지 않는 거

---

- 사용자 관리
- 채팅
- 프로젝트 삭제
- 파일 올리기
- 웹훅 만들기, 고치기 (제안이나 안내만 함)
  - 제안은 값이 미리 채워진 웹훅 생성 화면의 링크로 돌려줌. 사용자가 열어 확인하고 직접 저장함

## 작업 내용

---

- 작업 내용은 Markdown (CommonMark + GFM)
  - 렌더러는 공용 Vue 패키지 하나를 웹, 데스크톱, 앱이 같이 씀. 서버에서 다룰 때는 Markdig
  - HTML은 DOMPurify로 거름. Electron은 contextIsolation, sandbox 켠 채로 유지
  - 본문의 작업 번호(RANA-123)는 작업 링크로, @이름은 멘션으로 자동 변환
- frontmatter로 작업 항목 받기
  - 받는 키: title, status, assignee, tags, start, due. 목록에 없는 키는 무시하고 응답에 경고
  - 읽은 뒤 본문에서 떼어 내 작업 항목에 넣음. 내보낼 때는 항목으로 frontmatter 다시 만들어 붙임
  - 날짜는 ISO 8601 (2026-12-10)만 받음
  - 프로젝트에 없는 상태, 담당자는 거절
  - 수정할 때 tags가 있으면 기존 태그를 통째로 교체
  - API 인자와 frontmatter가 같이 오면 API 인자를 따름
  - YAML은 크기 제한, 앨리어스 제한
  - 없는 태그는 거절하고, 오류 응답에 그 프로젝트의 기존 태그 목록을 돌려줌
    - 새 태그는 화면이나 태그 생성 API, MCP 도구로만 만듦. 태그 생성은 프로젝트 스코프 동작
    - 태그 이름은 앞뒤 공백 제거, 영문 대소문자 무시, 유니코드 NFC로 맞춘 뒤 비교
- 2026-12-16 결정 (작업 단계 설계)
  - 상태와 분류: 상태마다 분류(시작 전, 작업 중, 완료)를 하나 가짐. 완료 분류의 상태는 프로젝트마다 늘 하나이고, 시작 전과 작업 중은 여럿이어도 됨
    - 상태 이름은 프로젝트 안에서 중복 불가. 태그처럼 앞뒤 공백을 지우고 NFC, 소문자로 맞춘 값이 같으면 같은 이름
    - 완료 상태는 이름, 색, 순서만 바꿀 수 있음. 분류를 바꾸거나 다른 상태를 완료로 바꿀 수는 없음 (바꾸면 두 상태에 든 작업의 완료 시각이 한꺼번에 바뀜). 다른 상태의 분류는 시작 전과 작업 중 사이에서 바꿀 수 있음
  - 새 작업의 자리: 상태를 생략하면 기본 상태의 맨 아래. 기본 상태는 시작 전 분류의 첫 상태(열 순서)이고, 없으면 완료가 아닌 첫 상태
    - 작업을 만들 때는 task.create만 있으면 상태, 담당자, 날짜, 태그까지 정할 수 있음
  - 상태 지우기: 작업이 있는 상태는 그냥 지울 수 없음 (409 status_in_use, 남은 작업 수를 알려 줌). 요청할 때 둘 중 하나를 고르면 지움
    - 다른 상태로 옮기고 지우기 (moveTo). status.manage와 task.change_status가 모두 있어야 함
    - 작업을 휴지통으로 보내고 지우기 (trashTasks). status.manage와 task.delete가 모두 있어야 함. 영구 삭제가 아니라 보관 기간 안에 복원할 수 있고, 복원하면 새 작업이 들어가는 기본 상태로 돌아옴
    - 동작을 둘 다 요구하는 까닭: status.manage만으로 되면, 작업을 지울 권한이 없는 사람이 상태를 지워 작업까지 치울 수 있음
    - 휴지통의 작업만 남은 상태는 화면에 빈 열로 보이므로 막지 않음. 그 작업들은 기본 상태로 돌려 둠
    - 옮기거나 휴지통으로 보낸 작업마다 작업 이력을 남김 (cause status_deleted)
    - 완료 상태와, 완료가 아닌 마지막 상태는 어느 방식으로도 지울 수 없음
  - 본문 이력: 고치기 전의 본문을 통째로 저장함 (LLM이 잘못 덮어써도 되찾을 수 있게). 바뀐 부분만 저장하면 용량은 줄지만, 되찾을 때 차례로 거꾸로 적용해야 하고 기록 하나가 깨지면 그보다 오래된 판을 모두 잃음
    - 이력 목록에는 본문을 싣지 않음. 이력 하나를 읽으면 고치기 전과 후의 본문을 함께 줌 (화면에서 git diff처럼 보여 주는 데 씀). 후의 본문은 저장하지 않고 다음 본문 이력이나 지금 본문에서 가져옴
    - 본문은 65,536자까지
  - 구성원이 프로젝트에서 빠지면 그 사람이 맡은 작업을 모두 미할당으로 바꿈 (완료된 것과 휴지통의 것도). 완료된 작업을 나중에 다시 고칠 때 예전 담당자가 그대로 맡는다는 보장이 없으므로
    - 작업마다 작업 이력을 남김 (cause member_removed, 스스로 나갔으면 member_left). 다시 구성원이 되어도 예전 담당은 돌아오지 않음
    - 계정 삭제는 구성원에서 빠진 것이 아니므로 담당을 남기고 삭제 표시만 함 (복구하면 돌아옴)
    - 그래서 누가 완료했는지는 지금 담당자가 아니라 작업 이력에서 찾음. 대시보드에서 사람별 완료 수를 셀 때는 완료할 때의 담당자를 이력으로 구해야 함 (지금 담당자로 세면 빠진 사람의 실적이 0이 됨)
  - 담당자는 그 프로젝트의 살아 있는 구성원만 될 수 있음
  - 동시 수정: 작업 고치기(제목, 본문, 담당자, 날짜)는 읽은 version을 꼭 함께 보내고, 낡았으면 거절함 (409). 상태와 순서 옮기기, 태그 붙이기와 떼기는 version을 쓰지도 올리지도 않음 (긴 본문을 고치는 사이 누가 카드를 옮겨도 저장이 막히지 않게)
  - 순서: 화면은 "어느 작업 바로 아래"만 보내고 정렬 키는 서버가 계산함. 같은 열 안에서 순서만 바꾼 것은 이력에 남기지 않음
  - 완료 상태로 옮기면 완료 시각을 적고, 꺼내면 지움. 시작일이 마감일보다 늦으면 거절함
  - 작업에 태그 붙이기와 떼기는 task.update 동작. 작업 태그의 이름과 색 바꾸기, 지우기는 프로젝트 관리자와 관리자만 함 (구성원 태그와 같음)
  - 작업 태그를 지우면 감사 로그에 붙어 있던 작업 수만 남기고, 작업마다 이력을 남기지는 않음
  - 휴지통의 작업은 프로젝트 관리자와 관리자에게만 보임. 그 밖의 구성원에게는 없는 것 (404 task_not_found). 휴지통의 작업은 복원과 영구 삭제 말고는 고칠 수 없음 (409 task_in_trash)
  - 작업을 영구 삭제하면 이력도 함께 지워지므로 감사 로그에 task.purged를 남김 (작업 번호와 제목. 보관 기간이 지나 정리 작업이 지운 것도). 프로젝트를 영구 삭제할 때는 작업마다 남기지 않고 project.purged 하나만 남김
  - 작업을 가리키는 길은 둘: id와 작업 번호(RANA-123). 번호는 읽기에만 쓰고, 바꾸는 요청은 id로만 받음 (프로젝트를 영구 삭제하면 그 키를 다른 프로젝트가 다시 쓸 수 있어, 옛 번호가 다른 작업을 가리킬 수 있음)

## 봇과 웹훅 (나중에)

---

- 봇은 User의 한 종류(type = bot). 로그인하지 않고, 만든 사람을 기록
- 봇은 단체 채팅에만 들어갈 수 있음. 개인 채팅, 시스템 채팅에는 못 들어감
- 봇과 웹훅 관리는 시스템 역할 동작(bot.manage). 봇을 단체 채팅에 들이는 건 그 방의 방장
- 들어오는 웹훅 (밖에서 채팅방으로)
  - 받는 형식은 Slack 호환 ({"text": "..."})
  - 비밀 토큰 URL 필수: /hooks/{webhookId}/{token}. 토큰은 무작위 256비트, 발급할 때 한 번만 보여 주고 해시만 남김. HTTPS 필수
  - 서명 검증 선택: 없음, 라나 기본 HMAC(타임스탬프 + 본문, 5분 넘으면 거절), GitHub 형식, GitLab 형식. 서명 비밀값은 Data Protection으로 암호화해 저장
  - IP 대역(CIDR) 허용 목록 선택: 하나 또는 여럿. 리버스 프록시 뒤라면 믿을 수 있는 프록시의 X-Forwarded-For만 읽음
  - 웹훅마다 본문 크기 상한(예: 1MB)과 횟수 제한. 정해진 방 하나에만 글을 씀. 방 전체 멘션 금지
  - 내용은 채팅과 같은 Markdown, DOMPurify. 화면에 "봇" 표시. 마지막 수신 시각과 인증 실패 기록
- 나가는 웹훅 (밖으로)
  - 프로젝트 이벤트 웹훅: task.created, task.status_changed, comment.created 같은 이벤트를 보냄. 프로젝트 관리자가 만듦. 이쪽을 먼저 만듦
  - 채팅방 웹훅: 단체 채팅에서 봇 멘션이나 키워드가 나오면 보냄. 응답에 {"text": "..."}가 오면 봇이 그 방에 답함. 방장이 만듦
  - 개인 채팅, 시스템 채팅에는 걸 수 없음. 단체 채팅방에 나가는 웹훅이 있으면 구성원 모두에게 표시
  - 보내는 내용은 최소한(이벤트 종류, 대상 id, 작업 번호, 바뀐 항목). 본문이나 원문까지 보낼지는 웹훅마다 선택
  - 헤더: X-Rana-Event, X-Rana-Delivery(전송 id, 받는 쪽이 중복 거르기용), X-Rana-Timestamp, X-Rana-Signature(타임스탬프 + 본문의 HMAC-SHA256. 들어오는 rana_hmac과 같은 형식)
  - DB 전송 테이블에 쌓고 BackgroundService가 보냄. 외부 메시지 큐 없음
  - 실패하면 1분, 5분, 30분, 2시간, 6시간 간격으로 다섯 번 재시도. 연속 20번 실패하면 자동으로 끄고 만든 사람의 시스템 채팅방에 알림
  - 연결 5초, 전체 10초 제한. 응답 본문 크기 제한. 도착 순서는 보장하지 않으니 본문에 이벤트 시각을 넣음
  - 전송 기록은 7일 보관. 실패한 전송은 다시 보낼 수 있음
  - SSRF 대책
    - 목적지 도메인은 관리자가 프로그램 설정에 등록한 것만. 정확히 일치할 때만 허용하고, 하위 도메인은 *.example.com처럼 명시
    - 연결하는 순간 해석된 IP를 검사(ConnectCallback). 내부 IP와 HTTP는 "내부 주소 허용" 도메인만
    - 리다이렉트는 따라가지 않음

## 데이터 모델

---

- `*`는 필수. `date`는 날짜만, `datetime`은 UTC 시각. 기본 키는 uuidv7

### User

- id\*: uuidv7
- type\*: human | bot (봇은 로그인하지 않음)
- username\*: string(128) (입력한 그대로의 아이디. 규칙은 사용자 관리의 아이디 규칙. 삭제된 계정의 것도 예약)
- normalizedUsername\*: string(128) (중복 검사와 로그인 조회용. 소문자)
- passwordHash: string (PHC 형식. 사람은 필수, 봇은 비움)
- passwordExpiresAt: datetime (일회용 비밀번호일 때만)
- mustChangePassword\*: boolean
- isAdmin\*: boolean
- ownerId: uuidv7 (봇만. 만든 사람)
- securityStamp\*: string (비밀번호가 바뀌면 갱신해 다른 로그인 세션과 갱신 토큰을 끊음)
- failedLoginCount\*: int
- lockoutEnd: datetime
- email: string
- normalizedEmail: string (중복 검사용. 있으면 중복 불가)
- name: string(256) (비면 화면에 username 표시)
- locale: string (예: ko-KR)
- timeZone: string (IANA 이름만, 예: Asia/Seoul. Windows 식 이름은 거절)
- createdAt\*: datetime
- updatedAt\*: datetime
- deletedAt: datetime (소프트 삭제. 사용자는 휴지통 기간이 지나도 영구 삭제하지 않음)

### SystemRole (시스템 역할. 테이블은 system_roles)

- 시스템 역할과 프로젝트 역할은 테이블을 나눔 (2026-12-08 결정). 한 테이블이면 "시스템 배정에는 시스템 역할만, 프로젝트 배정에는 그 프로젝트의 역할만"을 ORM 모델로 걸 수 없어 손으로 쓴 SQL에 기대야 하고, 나중에 SQLite 마이그레이션이 테이블을 다시 만들 때 그 제약이 조용히 사라질 수 있음
- id\*: uuidv7
- name\*: string(64)
- normalizedName\*: string(64) (중복 검사용. 앞뒤 공백 제거, NFC, 소문자. 중복 불가)
- description: string(1024)
- actions\*: string[] (허용할 시스템 동작의 키만, 예: project.create)
- isDefault\*: boolean (참이면 새 계정에 저절로 배정하는 기본 역할. 늘 정확히 하나만 참이고, 지울 수 없음)
- version\*: int (동작 목록을 고칠 때 낡은 화면의 저장을 거절하려는 것)
- createdAt\*: datetime
- updatedAt\*: datetime

### ProjectRole (프로젝트 역할. 테이블은 project_roles)

- id\*: uuidv7
- projectId\*: uuidv7
- name\*: string(64)
- normalizedName\*: string(64) (같은 프로젝트 안에서 중복 불가)
- description: string(1024)
- actions\*: string[] (허용할 프로젝트 동작의 키만, 예: task.change_status)
- version\*: int
- createdAt\*: datetime
- updatedAt\*: datetime

### UserSession (로그인 세션. 테이블은 sessions)

- id\*: uuidv7 (웹 쿠키와 액세스 토큰에 sid로 들어감)
- userId\*: uuidv7
- client\*: web | desktop | app
- clientName: string(128) (예: 노트북 데스크톱. 데스크톱과 앱이 보냄)
- userAgent: string(512) (웹만. 기기 목록에 보여 줌)
- createdAt\*: datetime
- lastSeenAt\*: datetime (5분에 한 번만 새로 씀)
- expiresAt\*: datetime (웹은 쓸 때, 데스크톱과 앱은 갱신할 때 뒤로 밂)
- revokedAt: datetime

### RefreshToken (데스크톱과 앱의 갱신 토큰)

- id\*: uuidv7
- userId\*: uuidv7
- sessionId\*: uuidv7 (이 토큰이 속한 로그인 세션. 갱신으로 바뀐 토큰도 같은 세션)
- tokenHash\*: string (원문은 발급할 때만 돌려주고 해시만 남김)
- securityStamp\*: string (처음 로그인할 때의 User.securityStamp. 갱신할 때 지금 값과 다르면 거절. 갱신으로 바뀐 토큰은 부모의 값을 물려받음)
- clientName: string (예: 노트북 데스크톱)
- expiresAt\*: datetime
- createdAt\*: datetime
- revokedAt: datetime
- replacedById: uuidv7 (갱신으로 교체되었을 때 새 토큰의 id. 이 값이 있는 토큰이 다시 오면 재사용 규칙을 따름. 사용자 관리의 갱신 토큰 규칙 참고)

### UserRole (시스템 역할 배정)

- userId\*: uuidv7
- roleId\*: uuidv7 (SystemRole만 가리킴)

### PersonalAccessToken

- id\*: uuidv7
- userId\*: uuidv7
- name\*: string (사용자가 붙이는 이름, 예: 노트북 Claude Code)
- tokenPrefix\*: string (토큰 앞 몇 글자, 예: rana_pat_ab12. 목록에서 어느 토큰인지 알아보는 용도)
- tokenHash\*: string (원문은 발급할 때 한 번만 보여 주고 해시만 남김)
- actions\*: string[] (허용할 동작. 실제 권한은 사용자 권한과 이 목록의 교집합. 관리자의 토큰도 여기 적은 동작만 허용)
- projectIds: uuidv7[] (비면 사용자가 접근할 수 있는 모든 프로젝트)
- expiresAt: datetime (비면 만료 없음. 기본값과 최대 기간은 프로그램 설정)
- lastUsedAt: datetime
- revokedAt: datetime (폐기. 폐기한 토큰도 기록 보존용으로 남김)
- createdAt\*: datetime

### Project

- id\*: uuidv7
- key\*: string(32) (작업 번호 앞에 붙는 글자, 예: RANA. 대문자로 시작하는 대문자와 숫자 2~32자, 소문자로 보내면 대문자로 바꿔 받음. 휴지통에 있는 프로젝트 키와도 중복 불가. 1단계에서는 바꿀 수 없음 (2026-12-15 결정))
- name\*: string(256)
- description: string(1024) (고칠 때 감사 기록에 전과 후를 함께 남기므로 역할 설명과 같은 길이로 둠 (2026-12-15 결정))
- ownerId\*: uuidv7
- lastTaskNumber\*: int (마지막으로 매긴 작업 번호. 새 작업은 여기에 1을 더해 받음)
- createdAt\*: datetime
- updatedAt\*: datetime
- deletedAt: datetime (소프트 삭제, 휴지통)

### ProjectMember

- projectId\*: uuidv7
- userId\*: uuidv7
- isProjectAdmin\*: boolean (참이면 역할 제한 없음. 소유자는 Project.ownerId에 있고, 이 값과 상관없이 프로젝트 관리자)
- joinedAt\*: datetime

### ProjectMemberRole (프로젝트 일반 사용자에게만 의미 있음)

- projectId\*: uuidv7
- userId\*: uuidv7
- roleId\*: uuidv7 (같은 프로젝트의 ProjectRole만 가리킴. (projectId, roleId)로 ProjectRole(projectId, id)를 가리키는 복합 FK)

### ProjectMemberTag (프로젝트 구성원 태그. 표시용이고 권한과 관계없음)

- id\*: uuidv7
- projectId\*: uuidv7 (프로젝트별 목록. 작업 태그(Tag)와 다른 목록)
- name\*: string(64)
- normalizedName\*: string(64) (중복 검사용. 앞뒤 공백 제거, NFC, 소문자. 프로젝트 안에서 중복 불가)
- color: string(16) (#rrggbb, 소문자로 저장. 없으면 화면이 정함)
- createdAt\*: datetime

### ProjectMemberTagAssignment (구성원에게 붙인 프로젝트 구성원 태그)

- projectId\*: uuidv7
- userId\*: uuidv7 ((projectId, userId)로 ProjectMember를 가리킴. 구성원에서 빠지면 함께 지워짐)
- tagId\*: uuidv7 (같은 프로젝트의 ProjectMemberTag만 가리킴. (projectId, tagId)로 ProjectMemberTag(projectId, id)를 가리키는 복합 FK. 태그를 지우면 함께 지워짐)

### TaskStatus

- id\*: uuidv7
- projectId\*: uuidv7
- name\*: string(64)
- normalizedName\*: string(64) (중복 검사용. 앞뒤 공백 제거, NFC, 소문자. 프로젝트 안에서 중복 불가)
- category\*: todo | in_progress | done (done은 프로젝트마다 하나만)
- sortKey\*: string (칸반 열 순서)
- color: string
- createdAt\*: datetime
- updatedAt\*: datetime

### Task

- id\*: uuidv7
- projectId\*: uuidv7
- number\*: int (프로젝트별 순번. 작업 번호는 Project.key와 합쳐 RANA-123)
- statusId\*: uuidv7
- sortKey\*: string (칸반 열 안의 순서)
- title\*: string
- content: string(65536) (Markdown, frontmatter는 떼어 내고 저장)
- assigneeId: uuidv7 (비면 미할당)
- authorId\*: uuidv7
- startDate: date
- dueDate: date
- completedAt: datetime (완료 분류로 옮길 때 자동 기록)
- createdAt\*: datetime
- updatedAt\*: datetime
- deletedAt: datetime (소프트 삭제, 비어 있으면 살아 있음)
- version\*: int (동시 수정 충돌 확인용)

### File (저장된 바이트만 다룸. 어디에 쓰이는지는 아래 조인 테이블이 앎)

- id\*: uuidv7
- name\*: string (올린 파일 이름, 화면 표시용)
- contentType\*: string (MIME. 올린 쪽이 알려 준 값이 아니라 서버가 내용으로 다시 판별)
- size\*: int64 (바이트)
- sha256\*: string (무결성 확인용)
- storage\*: local | s3
- storageKey\*: string (저장소 안의 위치. 파일 이름이 아니라 id로 만듦)
- uploaderId\*: uuidv7
- createdAt\*: datetime

### TaskAttachment

- taskId\*: uuidv7
- fileId\*: uuidv7

### ProjectFile

- projectId\*: uuidv7
- fileId\*: uuidv7

### KnowledgeFile

- projectId\*: uuidv7
- fileId\*: uuidv7

### ChatAttachment

- messageId\*: uuidv7
- fileId\*: uuidv7

### Tag (작업 태그. 프로젝트 구성원 태그와 다른 목록)

- id\*: uuidv7
- projectId\*: uuidv7 (태그는 프로젝트별로 관리)
- name\*: string
- normalizedName\*: string (중복 검사용. 앞뒤 공백 제거, NFC, 소문자. 프로젝트 안에서 중복 불가)
- color: string
- createdAt\*: datetime

### TaskTag

- taskId\*: uuidv7
- tagId\*: uuidv7

### TaskComment

- id\*: uuidv7
- taskId\*: uuidv7
- parentId: uuidv7 (답글용, 한 단계까지만)
- authorId\*: uuidv7
- content\*: string
- highlightStart: int (렌더링된 글자 기준 위치)
- highlightEnd: int (렌더링된 글자 기준 위치)
- highlightQuote: string (선택한 글자와 앞뒤 문맥. 내용이 바뀌면 이걸로 위치를 다시 잡음)
- createdAt\*: datetime
- updatedAt\*: datetime
- deletedAt: datetime (소프트 삭제)

### TaskHistory

- 작업 내용의 변경만 남김. 프로젝트 설정의 변경은 감사 로그에 남김 (2026-12-09 결정, AuditLog 참고)
- id\*: uuidv7
- taskId\*: uuidv7
- actorId\*: uuidv7 (바꾼 사람)
- via\*: web | desktop | app | llm
- field\*: string (바뀐 항목)
- oldValue: string (본문이면 고치기 전의 본문 전체)
- newValue: string (본문이면 비움. 작업 내용의 2026-12-16 결정 참고)
  - 상태는 id, 이름, 분류를, 태그는 id와 이름을 그때의 값으로 담음 (JSON). 상태가 지워지거나 이름이 바뀌어도 읽히게, 나중에 작업에 걸린 시간을 분류로 셀 수 있게 (2026-12-16 결정). 담당자는 사용자 id (사용자는 영구 삭제하지 않음)
- cause: string (사람이 직접 고친 것이 아니라 다른 일에 딸려 바뀐 까닭. status_deleted, member_removed, member_left. 직접 고쳤으면 비움)
- changedAt\*: datetime

### AuditLog (감사 로그. 테이블은 audit_logs)

- 보안과 관리에 닿는 변경을 누가 언제 어디서 했는지 남김 (2026-12-08). TaskHistory와 따로 둠: 작업 이력은 구성원에게 보이는 제품 기능이고, 감사 로그는 관리자가 보는 보안 기록이라 보는 사람과 보관 방식이 다름
  - 2026-12-09 결정: 프로젝트의 설정을 바꾸는 일은 감사 로그에, 작업 내용을 바꾸는 일은 작업 이력(TaskHistory)에 남김
    - 프로젝트 설정: 프로젝트의 이름, 설명, 키, 구성원 넣기와 빼기, 프로젝트 관리자 임명과 해제, 소유권 넘기기, 프로젝트 역할과 그 배정, 프로젝트 구성원 태그와 그 붙이기와 떼기, 상태와 분류, 작업 태그 목록, 프로젝트 삭제와 복원과 영구 삭제
    - 작업 내용: 작업의 제목, 내용, 상태, 담당자, 날짜, 작업에 붙인 태그 등. 작업 태그 목록을 고치는 것은 설정이고, 작업에 태그를 붙이는 것은 작업 내용임
- id\*: uuidv7 (시간순이라 목록의 커서로도 씀)
- occurredAt\*: datetime
- event\*: string (사건 키, 예: user.demoted, role.assigned, auth.login_failed. 일어난 일이라 과거형으로 적음 (할 수 있는 일인 동작 키와 헷갈리지 않게, 2026-12-09 결정). 동작 키처럼 코드에 고정하고 뜻을 바꾸지 않음)
- actorKind\*: user | server_command | system | anonymous (서버 명령은 create-admin 같은 것, system은 기본 역할 심기와 보관 기간 정리처럼 서버가 스스로 하는 일, 익명은 없는 아이디로 한 로그인 시도 같은 것)
- actorId: uuidv7 (사람일 때만. users를 가리키는 FK이고 ON DELETE RESTRICT. 사용자는 영구 삭제하지 않지만, 그 규칙이 깨져도 기록이 함께 지워지지 않게)
- via: web | desktop | app | llm | cli | server
- sessionId: uuidv7 (어느 로그인 세션에서 했나. 세션은 30일 뒤 정리되므로 FK 없음)
- targetType: string (user, system_role, project, session 등)
- targetId: uuidv7 (여러 테이블을 가리키므로 FK 없음)
- projectId: uuidv7 (프로젝트 안의 사건일 때. 프로젝트는 휴지통 기간 뒤 영구 삭제되므로 FK 없음. 프로젝트 키와 이름은 details에 당시 값으로 남김)
- details: JSON (바뀐 것의 전과 후, 역할 이름의 당시 값 등. 대상이 지워지거나 이름이 바뀌어도 기록이 읽히게. 엔터티마다 담아도 되는 필드를 허용 목록으로 정함. 비밀번호 해시나 securityStamp가 섞이지 않게)
- ipAddress: string (리버스 프록시 설정을 정하기 전에는 직접 연결한 주소라, 프록시 뒤에서는 프록시 주소가 남음)
- userAgent: string(512)
- 규칙
  - 바꾸는 일과 같은 트랜잭션에서 씀 (기록 없는 변경도, 변경 없는 기록도 없게). 로그인 실패처럼 바뀌는 것이 없는 사건은 따로 씀
  - 고치거나 지우는 API는 없음. 보관 기간이 지난 것만 정리 작업이 지움
  - 비밀번호, 일회용 비밀번호, 토큰은 어떤 형태로도 남기지 않음 (해시도 남기지 않음)
  - 보안 사건의 기록은 요청이 끊겨도 남게 씀 (무작위 대입 공격자가 요청을 보내자마자 끊어도 실패와 잠김 기록이 빠지지 않게)
  - 보관 기간 (2026-12-08 결정): 영역이 아니라 양으로 가름. 양이 많은 사건(로그인 성공과 실패, 집계, 다른 기기 끊기)은 90일, 그 밖(계정과 역할 변경, 로그인 잠김, 갱신 토큰 도난 판정, 비밀번호 변경 실패)은 1년. 잠김과 도난 판정, 비밀번호 변경 실패는 드물고 사건 대응에 가장 값진 기록이라 길게 둠. 설정으로 바꿀 수 있되 90일보다 짧게는 못 함 (관리자가 보관 기간을 줄여 자기 흔적을 지우지 못하게). 정리 작업 자체도 기록으로 남김
  - 로그인 실패처럼 하나씩 남기는 인증 기록의 행위자는 그 요청을 보낸 브라우저에 로그인한 사람임 ("A가 로그인한 채로 B의 비밀번호를 시험함"도 남게, 2026-12-08 결정). 여러 사람의 시도를 모으는 집계 행은 익명
  - 바뀐 개인정보(이메일 등)도 전과 후를 남김. 삭제할 때 비운 이메일도 보관 기간 동안 감사 기록에 남음 (2026-12-08 결정)
  - 잠긴 동안의 로그인 시도와 없는 아이디의 로그인 실패는 수가 무제한이라 (1시간 구간, IP)마다 행 하나에 횟수를 모아 남김. 잠긴 계정에 대한 시도는 대상 계정도 키에 넣음 (어느 계정이 노려졌는지 남게). 검증까지 간 실패는 15분에 5번으로 묶이니 하나씩 남김 (2026-12-08 결정)
    - 집계 행은 횟수와 마지막 시도 시각이 늘어나므로 "기록은 고치지 않음"의 예외. occurredAt은 구간 시작, 마지막 시도 시각은 따로 둠. id는 첫 시도 때 정해지니 최신순 목록에서는 첫 시도 자리에 보임
    - 집계 키에는 NULL이 들어가지 않게 함 (IP가 없는 연결에서도 같은 행에 모이게)
  - 관리자 권한이나 역할은 승격과 배정 API 말고도 계정 만들기, 복구, create-admin으로 생기므로, 어느 경로든 권한이 생기거나 없어지는 사건을 함께 남김. 사용자를 삭제하면 user.demoted와 역할마다 role.unassigned를, 역할을 삭제하면 그 역할을 가졌던 사람마다 role.unassigned를 원인과 함께 남김 (2026-12-08 결정)
  - 2026-12-08 결정: 로그인 성공도 남김 (새 세션, 경로, 기기 이름, 브라우저 정보, IP). 관리자만 읽음. IP 칼럼은 지금 두고 관리자 화면에 직접 연결 기준임을 알림. 바뀐 것이 없는 수정과 멱등 배정은 남기지 않음. 없는 아이디로 한 로그인 실패의 입력값은 남기지 않음 (아이디 칸에 비밀번호를 잘못 넣으면 평문으로 쌓이므로). 스스로 하는 로그아웃은 남기지 않음
- 첫 판에 남길 사건: 계정(만들기, 수정, 관리자 권한 주고 빼기, 삭제, 복구, 일회용 비밀번호 발급, 잠금 해제, 비밀번호 변경), 인증(로그인 실패, 계정 잠김, 갱신 토큰 도난 판정, 다른 기기 끊기), 역할(만들기, 수정, 삭제, 기본 지정, 배정, 배정 해제). 프로그램 설정, PAT, 프로젝트 설정(위 2026-12-09 기준)은 그 기능과 함께

### ChatRoom (프로젝트에 묶이지 않음)

- id\*: uuidv7
- type\*: direct | group | system (system은 사용자마다 하나, 읽기 전용)
- name: string (단체 채팅만. 개인 채팅은 화면에 상대 이름을 보여 줌)
- roomKey: string (중복 불가. 개인 채팅은 두 사용자 id를 정렬해 이은 값이라 같은 두 사람 사이의 방은 하나뿐. 시스템 채팅은 그 사용자 id라 사용자마다 하나뿐. 단체 채팅은 비움)
- createdById\*: uuidv7
- lastMessageAt: datetime (채팅 목록 정렬용)
- createdAt\*: datetime
- updatedAt\*: datetime
- deletedAt: datetime (단체 채팅만, 소프트 삭제)

### ChatMember

- roomId\*: uuidv7
- userId\*: uuidv7
- isRoomAdmin\*: boolean (단체 채팅에서 초대, 내보내기, 이름 바꾸기. 만든 사람은 처음부터 참)
- lastReadMessageId: uuidv7 (어디까지 읽었는지. 안 읽은 수와 읽음 표시에 씀)
- mutedUntil: datetime (이 채팅의 알림 끄기)
- joinedAt\*: datetime
- leftAt: datetime (단체 채팅에서 나간 때)

### ChatMessage

- id\*: uuidv7 (시간순 정렬, 페이지 나누기에 그대로 씀)
- roomId\*: uuidv7
- type\*: text | system (system은 업무 변경 알림, 입장, 퇴장 같은 자동 메시지)
- senderId: uuidv7 (system이면 비어 있음)
- payload: json (system 메시지일 때 이벤트 종류와 대상 id. 글은 화면에서 사용자 언어로 만듦)
- content: string (Markdown. 작업 내용과 같은 렌더러, DOMPurify)
- replyToId: uuidv7 (답장)
- editedAt: datetime
- createdAt\*: datetime
- deletedAt: datetime (소프트 삭제. 화면에는 "삭제된 메시지")

### ChatMention

- messageId\*: uuidv7
- userId\*: uuidv7

### ChatReference (메시지가 가리키는 프로젝트, 작업)

- messageId\*: uuidv7
- targetType\*: project | task
- targetId\*: uuidv7 (프로젝트 키가 바뀌어도 링크가 깨지지 않게 id로 저장)

### IncomingWebhook (나중에)

- id\*: uuidv7
- name\*: string
- botUserId\*: uuidv7
- roomId\*: uuidv7 (단체 채팅만)
- tokenPrefix\*: string
- tokenHash\*: string
- signatureMode\*: none | rana_hmac | github | gitlab
- signingSecret: string (Data Protection으로 암호화)
- allowedCidrs: string[] (비면 IP 제한 없음)
- lastReceivedAt: datetime
- createdById\*: uuidv7
- createdAt\*: datetime
- revokedAt: datetime

### OutgoingWebhook (나중에)

- id\*: uuidv7
- name\*: string
- scope\*: project | room
- projectId: uuidv7 (scope가 project일 때)
- roomId: uuidv7 (scope가 room일 때, 단체 채팅만)
- botUserId: uuidv7 (room일 때 답장할 봇)
- events\*: string[] (project: task.created 등, room: mention, keyword)
- keywords: string[] (room의 keyword 이벤트용)
- url\*: string (허용 목록 안의 도메인만)
- signingSecret\*: string (Data Protection으로 암호화)
- includeContent\*: boolean (본문이나 원문까지 보낼지)
- isActive\*: boolean
- consecutiveFailures\*: int
- createdById\*: uuidv7
- createdAt\*: datetime
- disabledAt: datetime

### WebhookDelivery (나중에)

- id\*: uuidv7 (X-Rana-Delivery로 보냄)
- webhookId\*: uuidv7
- event\*: string
- payload\*: json
- status\*: pending | succeeded | failed
- attempts\*: int
- nextAttemptAt: datetime
- responseStatus: int
- lastError: string
- createdAt\*: datetime
- deliveredAt: datetime

### WebhookAllowedDomain (나중에, 프로그램 설정)

- domain\*: string
- allowSubdomains\*: boolean
- allowPrivateNetwork\*: boolean (내부 IP와 HTTP 허용)

## 기술 스택

---

- 다국어 (i18n)
  - 문구 원본은 저장소 루트 locales/{ko,en}.json. 웹(@rana/ui를 거쳐 vue-i18n)과 서버(실행 파일에 넣어 읽음)가 같은 파일을 씀. 자리 표시자는 {name} 하나만
  - 언어 결정: 로그인한 사용자의 Locale → Accept-Language → 서버 기본 언어(Rana:DefaultLocale, 기본 ko). 메일은 받는 사람의 Locale → 서버 기본 언어. 응답에 Content-Language를 붙임
  - 서비스는 code와 params만 돌려주고, 문구는 HTTP 층에서 요청 언어로 만듦. 오류 응답 예: {"code": "password_too_short", "params": {"min": 8}, "detail": "비밀번호는 8자 이상이어야 합니다."}
  - 지원 언어: 화면은 한국어부터, 서버 오류 문구와 서버 명령 출력은 한국어와 영어. 두 파일의 키가 같은지 테스트가 확인
  - 서버 로그와 예외 메시지는 영어로만 씀 (번역하지 않음, locales에 넣지 않음). 사용자에게 보이는 문구만 다국어로 함
  - 시각 표기는 사용자의 TimeZone을 따름. 서버 명령은 서버의 시간대
- 웹: Vue 3, TypeScript
  - 로그인 상태는 앱을 열 때 /me로 확인하고, 확인이 끝날 때까지 첫 화면을 정하지 않음. 쓰던 중 401이면 세션이 끝난 것이라 지금 경로를 돌아갈 곳으로 적어 로그인 화면으로 보냄 (돌아갈 곳은 같은 사이트의 경로만 받음)
  - 오류 문구는 code와 params로 화면 언어의 locales에서 만들고, 모르는 code면 서버의 detail을 씀
- 테스트
  - 서버: xUnit과 WebApplicationFactory (테스트마다 임시 SQLite). OpenAPI 문서가 만들어지는지와 PATCH 필드의 타입이 바르게 적히는지도 봄 (클라이언트를 이 문서에서 생성하므로)
  - 웹과 API 클라이언트: Vitest, Vue Test Utils(happy-dom). 화면은 가짜 API로 앱 전체를 메모리 라우터에 띄워 봄
  - E2E: Playwright. 실제 서버(dotnet run)와 Vite를 개발용과 다른 포트(5180, 5273)에 빈 SQLite로 띄우고, 첫 관리자는 create-admin 명령으로 만듦
- 데스크톱: Electron + Vue (웹과 화면 코드 공유)
  - IPC 서버는 Node `net` 모듈로 (유닉스 소켓, Windows 명명된 파이프)
  - 자체 서명 인증서는 `session.setCertificateVerifyProc`로 지문 고정
  - 업데이트는 electron-updater의 generic 방식으로 고객 서버에서 받음
  - 보안 지원이 최신 3개 메이저뿐이라 반년마다 Electron 올려야 함
- 앱: Capacitor + Vue (웹과 화면 코드 공유)
  - 자체 서명 인증서는 기기 신뢰 저장소에 등록해야 함 (Android는 network security config에서 사용자 CA 허용)
  - 본문 없는 푸시는 일단 고정 문구로 띄우고, 앱 열 때 내용 가져옴
- 백엔드: ASP.NET Core, EF Core, SignalR
  - EF Core 마이그레이션은 SQLite용, PostgreSQL용 따로 관리 (Rana.Data.Migrations.Sqlite, Rana.Data.Migrations.Postgres). dotnet-ef는 저장소 로컬 도구로 버전 고정
  - 엔티티는 EF 특성 없는 평범한 클래스(Rana.Core)로 두고, 매핑은 Rana.Data에서만 함
  - 코드는 층이 아니라 기능별 폴더로 나눔 (Rana.Api/Features/<기능>/). 기능 폴더 안에서 엔드포인트(…Endpoints.cs, HTTP만 다룸)와 서비스(…Service.cs, 규칙과 DB만 다룸)를 나눔
  - Repository 층은 두지 않고 서비스가 RanaDbContext를 바로 씀. 여러 기능이 함께 쓰는 것은 Auth/, Localization/ 같은 별도 폴더
  - C#은 패턴 매칭을 씀 (user is { IsAdmin: true } 등). .editorconfig에 규칙으로 둠
  - C# 클래스 이름은 TaskItem, TaskItemStatus (.NET의 Task, TaskStatus와 겹치지 않게). 테이블은 tasks, task_statuses
  - uuidv7은 `Guid.CreateVersion7()` 사용 (.NET 9 이상)
  - self-contained로 배포, Windows 서비스나 systemd로 실행
  - OpenAPI 문서에서 TypeScript API 클라이언트 생성
  - Let's Encrypt 자동 발급은 내장 안 됨. ACME 라이브러리나 리버스 프록시 필요
- 로컬 MCP 서버: TypeScript (공식 MCP TypeScript SDK)
  - Channels 공식 예제와 채널 플러그인이 TypeScript이고, Electron 데스크톱과 코드를 나눠 쓸 수 있음
  - 타입은 백엔드 OpenAPI에서 생성한 TypeScript 클라이언트를 같이 씀
  - IPC 방식용은 데스크톱에 동봉, REST 방식용은 단독 실행 파일로도 배포 (Node 단일 실행 파일(SEA)로 묶는 방법은 1단계에서 확인)
- 저장소 구성: 모노레포. Vue 공용 컴포넌트와 API 클라이언트를 패키지로 두고 웹, 데스크톱, 앱이 나눠 씀

## 버전 관리

---

- 서버, 웹, 데스크톱, 앱, MCP 서버는 같은 버전 번호(SemVer)로 함께 출시. 호환 여부는 API 버전으로 판단
- API는 경로에 버전을 붙임 (/api/v1)
  - 같은 버전 안에서는 필드, 엔드포인트를 더하기만 함. 클라이언트는 모르는 필드를 무시
  - 깨지는 변경은 /api/v2로 내고, v1은 적어도 부 버전 두 번 동안 유지
- /api/info: 서버 버전, 지원 API 버전, 클라이언트 종류별 최소 버전, 지원 기능 목록
  - 클라이언트가 최소 버전보다 낮으면 업데이트 안내
  - 앱이 서버보다 새것이면 서버에 없는 기능은 숨김
- DB는 업그레이드 전에 자동 백업, 그다음 마이그레이션. 되돌릴 때는 그 백업으로 복원 (다운그레이드 마이그레이션 없음)
- 백업 파일에 스키마 버전 기록. 옛 백업을 새 서버에 넣는 건 허용, 새 백업을 옛 서버에 넣는 건 거절
- MCP 도구도 API와 같은 규칙. 인자는 더하기만 하고, 없앨 도구는 설명에 "곧 없어짐"을 먼저 적은 뒤 다음 API 버전에서 없앰
- 푸시 중계 서버는 프로토콜 버전을 따로 두고 가장 보수적으로 바꿈

## 1차 범위와 개발 단계

---

- 0단계: PoC (2026-12-07 완료. 결과는 저장소 poc/README.md)
  - Claude Code Channels로 실행 중인 세션에 메시지 넣기. 지원 LLM 도구(Claude Code CLI, VS Code, Desktop)마다 되는지 확인
  - Codex에서 세션 푸시가 되는지 확인
  - 로컬 MCP 서버 언어 결정 → TypeScript
- 1단계: MVP (서버 + 웹 + LLM 연동)
  - 서버: ASP.NET Core, SQLite, EF Core 마이그레이션, /api/v1, /api/info
  - 계정: 관리자가 만드는 계정(세 방식), 로그인, 일회용 비밀번호, 첫 로그인 비밀번호 변경
  - 권한: 관리자와 일반 사용자, 시스템 역할, 프로젝트 관리자와 일반 사용자, 프로젝트 역할
  - 프로젝트, 작업(칸반, 목록), 상태와 분류, 태그, 댓글, 작업 이력, 휴지통
  - 작업 내용 Markdown, frontmatter
  - 웹: 작업, 설정 탭
  - LLM: PAT, 로컬 MCP 서버(REST 방식), 세션 푸시(Claude Code는 Channels, Codex는 codex queue)
  - 다국어: 화면 문자열 i18n 리소스 분리 (화면은 한국어, 서버 오류 문구는 한국어와 영어)
- 2단계: 데스크톱 + 채팅 + 알림
  - Electron 데스크톱 (항상 위, IPC 방식 MCP 연결)
  - 채팅 (개인, 단체, 시스템 채팅방), SignalR 실시간
  - 알림 (웹 푸시, 메일, 사용자별 알림 설정)
  - 캘린더 보기
- 3단계: 앱 + 파일 + 연동 + 배포 준비
  - Capacitor 앱 (Android), QR 연결, 푸시 중계 서버
  - 파일 저장 (로컬, S3), 작업 첨부, 프로젝트 파일, 지식 파일
  - Git 연동 (GitHub, GitLab)
  - 웹 대시보드 (KPI)
  - 백업과 불러오기, PostgreSQL, DB 이사
  - 서버 설치기 (Windows, Linux Docker), 인증서 설정
- 나중에: 봇과 웹훅, iOS, MySQL과 MariaDB

## 한계

---

- 공인 인증서가 없는 서버는 웹 푸시가 안 됨
- Claude Code 세션 푸시는 지금 CLI에서만 확인됨. VS Code 확장과 Desktop 앱은 개발용 채널 플래그를 넘길 방법이 없음
- Claude Code Channels는 리서치 프리뷰라 동작이나 플래그가 바뀔 수 있음

## 정해야 할 거

---

- (개발하면서 정함) MCP 도구 목록. 스코프별 동작 목록은 1단계 것을 정함 (역할 참고), 기능을 만들며 더함

## 덤

---

이름은 블루 아카이브의 **후루하타 라나**에서 따옴
