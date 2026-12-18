## 데이터베이스 쓰기 작업

- DB에 쓰는 호출(`SaveChanges`, `ExecuteUpdate`, `ExecuteDelete`)이 두 번 이상인 작업만 트랜잭션으로 감쌈. 쓰기 전에 읽는 것은 세지 않음

  ```csharp
  await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
  // 쓰기 둘 이상
  await transaction.CommitAsync(cancellationToken);
  ```

  - 커밋 전에 예외가 나면 `await using`이 트랜잭션을 닫으며 되돌림. 따로 catch해서 Rollback을 부르지 않음

- 쓰기 호출이 한 번이면 감싸지 않음. 여러 문장이 되는 `SaveChanges`는 EF가 스스로 트랜잭션으로 감싸고, 문장 하나는 반만 되지 않음
- 조건에 따라서만 두 번째 쓰기를 하는 경로도 감쌈 (예: `AuditService.PurgeAsync`는 지운 것이 있을 때만 정리 기록을 씀)
- 트랜잭션을 더하기보다 `SaveChanges` 하나로 모을 수 있으면 먼저 모음. 저장하지 않고 더하기만 하는 메서드(`SessionService.Add`, `TokenService.Add`, `AuditWriter.Add`)로 쌓고, 부르는 쪽이 한 번 저장함
- 부르는 쪽 트랜잭션 안에서 여러 문장을 실행하는 도우미는 자기 트랜잭션을 열지 않음 (EF는 트랜잭션 안에서 또 여는 것을 거절함). 트랜잭션 없이 부르면 예외를 던지게 함 (예: `SessionService.RevokeAllAsync`)
- **예외: `AuditWriter.CountAsync`는 트랜잭션 밖에서만 부름. PostgreSQL에서는 트랜잭션 안의 유니크 위반이 트랜잭션 전체를 중단시켜(25P02) 다시 하는 UPDATE도 실패함**
- **예외: 로그인 시도의 선점과 반환(`AuthService.TryReserveAttemptAsync`, `ResetAttemptsAsync`)은 다른 쓰기와 묶지 않음. 선점은 다른 요청에 바로 보여야 하고, 반환은 요청이 끊겨도 남아야 함. 묶으면 SQLite에서 비밀번호 해시 동안 쓰기 잠금을 쥐어 로그인이 한 줄로 섬**
- **예외: 서로 독립인 정리 작업은 감싸지 않음. 하나만 되어도 해가 없고, 다음 정리 때 나머지를 지움 (예: `SessionService.PurgeAsync`의 오래된 세션 삭제와 만료된 갱신 토큰 삭제)**
- 격리가 목적인 트랜잭션은 이 규칙과 별개임 (예: 마지막 관리자를 지키는 Serializable 트랜잭션과 재시도)
- 프로젝트 안의 구성원, 역할, 역할 배정, 태그, 상태, 작업을 바꾸는 경로는 `WithProjectLockAsync`로 묶음. 프로젝트 행을 잠그는 경로에 `SerializableAsync`를 쓰지 않음
- 취소 토큰은 요청의 것을 넘기되, 다음은 `CancellationToken.None`을 씀
  - 보안 기록(로그인 실패, 잠김, 갱신 토큰 도난 판정)은 처음부터 끝까지. 공격자가 요청을 보내자마자 끊어 기록과 잠금을 피하지 못하게
  - 로그인 시도의 선점과 반환(`AuthService.TryReserveAttemptAsync`, `ResetAttemptsAsync`)도 처음부터 끝까지. 요청이 끊겨도 시도 횟수가 어긋나지 않게 (맞는 비밀번호 직후에 끊긴 요청이 쌓여, 공격이 아닌데 계정이 잠기는 일이 없게)
  - 사용자가 시킨 세션 끊기(`SessionService.RevokeAsync`, `RevokeDeviceAsync`)는 커밋만. 문장을 다 실행한 뒤 요청이 끊겨도(탭을 바로 닫는 등) 끊기가 되돌려지지 않게
- 여러 번 쓰는 경로에는 중간 실패를 주입해 함께 되돌려지는지 보는 테스트를 둠 (`AuditTestKit.cs`의 `FailAuditInterceptor`, `FailAddingInterceptor<T>`, `FailOnCommandInterceptor`)
