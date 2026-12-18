namespace Rana.Api.Features.Projects;

// 2026-12-16 ProjectService에 있던 보관 기간을 꺼냄. 작업의 휴지통도 같은 기간을 쓴다.
/// <summary>휴지통 보관 기간 (프로젝트와 작업). 지나면 정리 작업이 영구 삭제한다. 프로그램 설정 기능이 생기기 전까지 설정 파일에서 읽는다.</summary>
public sealed class TrashPolicy(IConfiguration configuration)
{
    public static readonly TimeSpan MinRetention = TimeSpan.FromDays(1);

    public TimeSpan Retention
    {
        get
        {
            var retention = TimeSpan.FromDays(configuration.GetValue("Rana:Trash:RetentionDays", 7));
            return retention < MinRetention ? MinRetention : retention;
        }
    }
}
