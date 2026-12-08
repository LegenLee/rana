using Rana.Api.Json;

namespace Rana.Api.Features.Profiles;

/// <summary>
/// 내 프로필 수정. 보낸 필드만 바꾸고, null은 지운다 (JSON Merge Patch). 아이디와 관리자 여부는 여기서 바꿀 수 없다.
/// init 속성으로 두는 까닭은 UpdateUserRequest와 같다.
/// </summary>
public sealed record UpdateProfileRequest
{
    public Optional<string?> Name { get; init; }
    public Optional<string?> Email { get; init; }
    public Optional<string?> Locale { get; init; }
    public Optional<string?> TimeZone { get; init; }
}
