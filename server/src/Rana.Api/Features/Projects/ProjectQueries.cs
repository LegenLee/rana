using Microsoft.EntityFrameworkCore;
using Rana.Api.Features.Roles;
using Rana.Core.Entities;
using Rana.Data;

namespace Rana.Api.Features.Projects;

/// <summary>구성원 태그 하나의 id, 이름, 색. 구성원 응답과 감사 기록에 싣는다.</summary>
public sealed record MemberTagSummary(Guid Id, string Name, string? Color);

/// <summary>프로젝트 하위 기능(구성원, 프로젝트 역할, 구성원 태그)이 함께 쓰는 질의.</summary>
public static class ProjectQueries
{
    /// <summary>감사 기록에 남길 프로젝트 키. 없으면 null.</summary>
    public static Task<string?> KeyOfAsync(this RanaDbContext db, Guid projectId, CancellationToken cancellationToken) =>
        db.Projects.Where(p => p.Id == projectId).Select(p => p.Key).SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// 그 사람이 그 프로젝트의 구성원인가. 아니면 404 project_member_not_found다.
    /// 무언가를 주는 일(프로젝트 관리자 임명, 역할 배정, 태그 붙이기)은 살아 있는 사람에게만 하므로 alive를 켠다.
    /// 삭제된 사용자라면 404 user_not_found다. 빼는 일(해제, 떼기, 구성원 빼기)은 삭제된 사용자에게도 된다.
    /// </summary>
    public static async Task<ServiceError?> MemberProblemAsync(this RanaDbContext db, Guid projectId, Guid userId, bool alive, CancellationToken cancellationToken)
    {
        var member = await db.ProjectMembers
            .Where(m => m.ProjectId == projectId && m.UserId == userId)
            .Join(db.Users, m => m.UserId, u => u.Id, (m, u) => new { u.DeletedAt, u.Type })
            .SingleOrDefaultAsync(cancellationToken);
        if (member is null)
        {
            return ServiceError.NotFound("project_member_not_found");
        }

        return alive && (member.DeletedAt is not null || member.Type != UserType.Human) ? ServiceError.NotFound("user_not_found") : null;
    }

    /// <summary>그 프로젝트에서 사람마다 배정된 프로젝트 역할. 이름 순이다. userId를 주면 그 사람의 것만 읽는다.</summary>
    public static async Task<ILookup<Guid, RoleSummary>> RolesByMemberAsync(this RanaDbContext db, Guid projectId, Guid? userId, CancellationToken cancellationToken)
    {
        var rows = await db.ProjectMemberRoles
            .Where(mr => mr.ProjectId == projectId && (userId == null || mr.UserId == userId))
            .Join(db.ProjectRoles, mr => new { mr.ProjectId, Id = mr.RoleId }, r => new { r.ProjectId, r.Id }, (mr, r) => new { mr.UserId, r.Id, r.Name, r.NormalizedName })
            .OrderBy(x => x.NormalizedName)
            .ToListAsync(cancellationToken);
        return rows.ToLookup(x => x.UserId, x => new RoleSummary(x.Id, x.Name));
    }

    /// <summary>그 프로젝트에서 사람마다 붙은 구성원 태그. 이름 순이다. userId를 주면 그 사람의 것만 읽는다.</summary>
    public static async Task<ILookup<Guid, MemberTagSummary>> TagsByMemberAsync(this RanaDbContext db, Guid projectId, Guid? userId, CancellationToken cancellationToken)
    {
        var rows = await db.ProjectMemberTagAssignments
            .Where(a => a.ProjectId == projectId && (userId == null || a.UserId == userId))
            .Join(db.ProjectMemberTags, a => new { a.ProjectId, Id = a.TagId }, t => new { t.ProjectId, t.Id }, (a, t) => new { a.UserId, t.Id, t.Name, t.Color, t.NormalizedName })
            .OrderBy(x => x.NormalizedName)
            .ToListAsync(cancellationToken);
        return rows.ToLookup(x => x.UserId, x => new MemberTagSummary(x.Id, x.Name, x.Color));
    }
}
