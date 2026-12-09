namespace Rana.Core.Entities;

public enum AuditActorKind
{
    /// <summary>로그인한 사람</summary>
    User,

    /// <summary>서버 명령 (create-admin 등)</summary>
    ServerCommand,

    /// <summary>서버가 스스로 하는 일 (기본 역할 심기, 보관 기간 정리)</summary>
    System,

    /// <summary>누군지 모름 (없는 아이디로 한 로그인, 훔친 갱신 토큰을 낸 쪽)</summary>
    Anonymous,
}

/// <summary>사건이 어디서 왔나. 작업 이력의 ChangeVia에 서버 명령(cli)과 서버(server)를 더한 것이다.</summary>
public enum AuditVia
{
    Web,
    Desktop,
    App,
    Llm,
    Cli,
    Server,
}

/// <summary>
/// 감사 기록. 보안과 관리에 닿는 변경을 누가 언제 어디서 했는지 남긴다. 관리자만 읽는다.
/// 고치지 않는다. 예외는 집계 행(AggregateKey가 있는 행)으로, 같은 구간의 시도가 오면 Count와 LastOccurredAt이 늘어난다.
/// 사용자 말고는 FK를 걸지 않는다: 프로젝트와 세션은 기록보다 먼저 지워지기 때문이다.
/// </summary>
public sealed class AuditLog
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>사건 시각. 집계 행은 구간의 시작이다.</summary>
    public DateTime OccurredAt { get; set; }

    /// <summary>사건 키 (AuditEvents). 뜻을 바꾸지 않는다.</summary>
    public required string Event { get; set; }

    public AuditActorKind ActorKind { get; set; }

    /// <summary>사람일 때만. users를 가리키고 ON DELETE RESTRICT다.</summary>
    public Guid? ActorId { get; set; }

    public AuditVia? Via { get; set; }

    /// <summary>어느 로그인 세션에서 했나. 세션은 정리되므로 FK가 없다.</summary>
    public Guid? SessionId { get; set; }

    public string? TargetType { get; set; }
    public Guid? TargetId { get; set; }

    /// <summary>프로젝트 안의 사건일 때. 프로젝트는 영구 삭제되므로 FK가 없다.</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>JSON. 엔터티마다 허용한 필드만 담는다 (비밀번호 해시나 securityStamp가 섞이지 않게).</summary>
    public string? Details { get; set; }

    /// <summary>리버스 프록시 설정을 정하기 전에는 직접 연결한 주소다.</summary>
    public string? IpAddress { get; set; }

    public string? UserAgent { get; set; }

    /// <summary>집계 행의 키 (사건, 1시간 구간, IP, 대상). 집계 행이 아니면 null. NULL이 섞이지 않게 만든다.</summary>
    public string? AggregateKey { get; set; }

    /// <summary>집계 행이면 그 구간의 시도 수. 아니면 1.</summary>
    public int Count { get; set; } = 1;

    /// <summary>집계 행의 마지막 시도 시각</summary>
    public DateTime? LastOccurredAt { get; set; }
}
