using Microsoft.AspNetCore.Authorization;

namespace Rana.Api.Auth;

/// <summary>시스템 관리자만. 관리자 여부는 토큰에 넣지 않고 매번 DB에서 확인한다 (강등이 바로 반영되게).</summary>
public sealed class AdminRequirement : IAuthorizationRequirement;

public sealed class AdminRequirementHandler(CurrentUser currentUser) : AuthorizationHandler<AdminRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminRequirement requirement)
    {
        var user = await currentUser.GetAsync();
        if (user is { IsAdmin: true })
        {
            context.Succeed(requirement);
        }
    }
}
