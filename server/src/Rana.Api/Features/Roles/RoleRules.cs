using Rana.Core.Permissions;

namespace Rana.Api.Features.Roles;

// 2026-12-15 RoleService에 있던 이름, 설명, 동작 검사를 꺼냄. 프로젝트 역할(ProjectRoleService)도 같은 규칙과 오류 코드를 쓴다.
/// <summary>시스템 역할과 프로젝트 역할이 함께 쓰는 입력 검사. 오류 코드도 같다 (role_*, action_*).</summary>
public static class RoleRules
{
    public static ServiceResult<string> Name(string? name) => RoleName.Validate(name) switch
    {
        RoleNameValidation.Empty => ServiceError.BadRequest("role_name_empty"),
        RoleNameValidation.TooLong => ServiceError.BadRequest("role_name_too_long", new Dictionary<string, object> { ["max"] = RoleName.MaxLength }),
        _ => RoleName.Clean(name!),
    };

    /// <summary>앞뒤 공백을 지우고 NFC로 맞춘다. 비면 없음(null)이다.</summary>
    public static ServiceResult<string?> Description(string? description) =>
        description?.Trim().Normalize(System.Text.NormalizationForm.FormC) switch
        {
            null or "" => new ServiceResult<string?>(null, null),
            { Length: > RoleName.DescriptionMaxLength } => ServiceError.BadRequest("role_description_too_long", new Dictionary<string, object> { ["max"] = RoleName.DescriptionMaxLength }),
            var cleaned => cleaned,
        };

    /// <summary>
    /// 그 스코프의 동작만 받는다. 겹친 것은 하나로 하고, 동작 목록에 정의한 순서로 맞춘다 (바뀌었는지 비교하기 쉽게).
    /// 모르는 키는 action_unknown, 다른 스코프의 키는 action_wrong_scope다.
    /// </summary>
    public static ServiceResult<string[]> Actions(IReadOnlyList<string?>? actions, ActionScope scope)
    {
        if (actions is null || actions.Any(a => a is null))
        {
            return ServiceError.BadRequest("invalid_request");
        }

        foreach (var action in actions)
        {
            var actionScope = ActionCatalog.ScopeOf(action);
            if (actionScope is null)
            {
                return ServiceError.BadRequest("action_unknown", new Dictionary<string, object> { ["action"] = action! });
            }

            if (actionScope != scope)
            {
                return ServiceError.BadRequest("action_wrong_scope", new Dictionary<string, object> { ["action"] = action! });
            }
        }

        return ActionCatalog.All.Where(a => a.Scope == scope).Select(a => a.Key).Where(actions.Contains).ToArray();
    }
}
