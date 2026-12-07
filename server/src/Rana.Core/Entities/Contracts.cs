namespace Rana.Core.Entities;

/// <summary>저장할 때 작성 시각과 수정 시각을 자동으로 채운다.</summary>
public interface ITimestamped
{
    DateTime CreatedAt { get; set; }
    DateTime UpdatedAt { get; set; }
}

/// <summary>소프트 삭제. 값이 있으면 휴지통에 있는 것이다.</summary>
public interface ISoftDeletable
{
    DateTime? DeletedAt { get; set; }
}

/// <summary>동시 수정 충돌 확인용 버전. 저장할 때마다 1씩 오른다.</summary>
public interface IVersioned
{
    int Version { get; set; }
}
