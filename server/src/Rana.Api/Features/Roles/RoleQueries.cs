using Microsoft.EntityFrameworkCore;
using Rana.Data;

namespace Rana.Api.Features.Roles;

/// <summary>역할 하나의 id와 이름. 사용자 응답과 감사 기록에 싣는다.</summary>
public sealed record RoleSummary(Guid Id, string Name);

/// <summary>배정된 시스템 역할을 읽는 질의. 사용자 관리와 역할 관리가 함께 쓴다.</summary>
public static class RoleQueries
{
    /// <summary>그 사용자에게 배정된 시스템 역할. 이름 순이다.</summary>
    public static IQueryable<RoleSummary> RolesOf(this RanaDbContext db, Guid userId) =>
        db.UserRoles
            .Where(ur => ur.UserId == userId)
            .Join(db.SystemRoles, ur => ur.RoleId, r => r.Id, (ur, r) => r)
            .OrderBy(r => r.NormalizedName)
            .Select(r => new RoleSummary(r.Id, r.Name));

    /// <summary>여러 사용자의 시스템 역할을 한 번에 읽는다. 역할이 없는 사용자는 빈 목록이다.</summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<RoleSummary>>> RolesOfAsync(
        this RanaDbContext db, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var rows = await db.UserRoles
            .Where(ur => userIds.Contains(ur.UserId))
            .Join(db.SystemRoles, ur => ur.RoleId, r => r.Id, (ur, r) => new { ur.UserId, r.Id, r.Name, r.NormalizedName })
            .OrderBy(x => x.NormalizedName)
            .ToListAsync(cancellationToken);
        var byUser = rows.ToLookup(x => x.UserId, x => new RoleSummary(x.Id, x.Name));
        return userIds.Distinct().ToDictionary(id => id, id => (IReadOnlyList<RoleSummary>)[.. byUser[id]]);
    }
}
