namespace Rana.Api;

/// <summary>
/// /api/v1 그룹에 엔드포인트를 더한다. 운영에는 등록된 것이 없다.
/// 아직 쓰는 엔드포인트가 없는 검사(시스템 동작, 프로젝트 판단)를 테스트가 실제 인증, 필터, 정책 경로로 지나게 할 때 등록한다.
/// </summary>
public interface IApiEndpointExtension
{
    void Map(RouteGroupBuilder v1);
}
