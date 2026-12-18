using Microsoft.EntityFrameworkCore;
using Rana.Api.Auth;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Projects;
using Rana.Api.Json;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using Rana.Core.Projects;
using Rana.Data;

namespace Rana.Api.Features.MemberTags;

/// <summary>색은 생략하거나 null이면 없음이다.</summary>
public sealed record CreateMemberTagCommand(string? Name, string? Color);

/// <summary>보낸 것만 바꾼다. 색에 null을 보내면 지운다.</summary>
public sealed record UpdateMemberTagCommand(Optional<string?> Name, Optional<string?> Color);

// 2026-12-16 바꾸는 일을 모두 프로젝트 잠금으로 묶음 (ProjectMemberService와 같은 까닭).
/// <summary>
/// 프로젝트 구성원 태그 (기획 문서 2026-12-09 결정). 표시용이고 권한과 관계없다. HTTP는 모른다.
/// <list type="bullet">
/// <item>읽기는 구성원 누구나 한다.</item>
/// <item>만들기는 member_tag.create, 붙이고 떼기는 member_tag.assign 동작이다.</item>
/// <item>이름과 색 바꾸기, 지우기는 프로젝트를 관리하는 사람(관리자, 소유자, 프로젝트 관리자)만 한다.</item>
/// </list>
/// 붙이고 떼기는 멱등이다: 이미 그렇게 되어 있으면 바꾸지도 기록하지도 않는다.
/// 바꾸는 일은 모두 프로젝트를 잠그고 하므로(ProjectLock), 확인한 것은 저장할 때까지 그대로다. 이름의 유니크 인덱스는 마지막 방어다.
/// </summary>
public sealed class MemberTagService(RanaDbContext db, PermissionService permissions, AuditWriter audit, TimeProvider time)
{
    /// <summary>이름 순이다.</summary>
    public async Task<ServiceResult<List<ProjectMemberTag>>> ListAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanRead() is { } problem)
        {
            return problem;
        }

        return await db.ProjectMemberTags.AsNoTracking().Where(t => t.ProjectId == projectId).OrderBy(t => t.NormalizedName).ToListAsync(cancellationToken);
    }

    public async Task<ServiceResult<ProjectMemberTag>> CreateAsync(Guid projectId, CreateMemberTagCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanDo(ProjectActions.MemberTagCreate) is { } denied)
        {
            return denied;
        }

        var (name, color) = (Name(command.Name), ColorInput.Parse(command.Color));
        if ((name.Error ?? color.Error) is { } problem)
        {
            return problem;
        }

        return await db.WithProjectLockAsync<ProjectMemberTag>(projectId, async () =>
        {
            var normalizedName = ProjectText.Normalize(name.Value!);
            if (await db.ProjectMemberTags.AnyAsync(t => t.ProjectId == projectId && t.NormalizedName == normalizedName, cancellationToken))
            {
                return ServiceError.Conflict("member_tag_name_taken");
            }

            var key = await db.KeyOfAsync(projectId, cancellationToken);
            var tag = new ProjectMemberTag
            {
                ProjectId = projectId,
                Name = name.Value!,
                NormalizedName = normalizedName,
                Color = color.Value,
                CreatedAt = time.GetUtcNow().UtcDateTime,
            };
            db.ProjectMemberTags.Add(tag);
            audit.Add(new AuditEntry(AuditEvents.MemberTagCreated, AuditTargets.MemberTag, tag.Id, new { key, name = tag.Name, color = tag.Color }, ProjectId: projectId));
            await db.SaveChangesAsync(cancellationToken);
            return tag;
        }, cancellationToken);
    }

    /// <summary>이름과 색을 바꾼다. 바뀐 필드마다 전과 후를 남기고, 바뀐 것이 없으면 저장하지도 기록하지도 않는다.</summary>
    public async Task<ServiceResult<ProjectMemberTag>> UpdateAsync(Guid projectId, Guid tagId, UpdateMemberTagCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManage() is { } denied)
        {
            return denied;
        }

        return await db.WithProjectLockAsync<ProjectMemberTag>(projectId, async () =>
        {
            var tag = await db.ProjectMemberTags.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.Id == tagId, cancellationToken);
            if (tag is null)
            {
                return ServiceError.NotFound("member_tag_not_found");
            }

            var name = command.Name.HasValue ? Name(command.Name.Value) : tag.Name;
            var color = command.Color.HasValue ? ColorInput.Parse(command.Color.Value) : tag.Color;
            if ((name.Error ?? color.Error) is { } problem)
            {
                return problem;
            }

            var normalizedName = ProjectText.Normalize(name.Value!);
            if (await db.ProjectMemberTags.AnyAsync(t => t.ProjectId == projectId && t.NormalizedName == normalizedName && t.Id != tagId, cancellationToken))
            {
                return ServiceError.Conflict("member_tag_name_taken");
            }

            var changes = new Dictionary<string, object>();
            if (name.Value != tag.Name)
            {
                changes["name"] = new { before = tag.Name, after = name.Value };
            }

            if (color.Value != tag.Color)
            {
                changes["color"] = new { before = tag.Color, after = color.Value };
            }

            if (changes.Count == 0)
            {
                return tag;
            }

            var key = await db.KeyOfAsync(projectId, cancellationToken);
            tag.Name = name.Value!;
            tag.NormalizedName = normalizedName;
            tag.Color = color.Value;
            audit.Add(new AuditEntry(AuditEvents.MemberTagUpdated, AuditTargets.MemberTag, tag.Id, new { key, name = tag.Name, changes }, ProjectId: projectId));
            await db.SaveChangesAsync(cancellationToken);
            return tag;
        }, cancellationToken);
    }

    /// <summary>
    /// 태그를 지운다. 붙은 것도 함께 지워지고(FK cascade), 표시용이라 떼어진 사람마다 남기지 않고 그 수만 남긴다.
    /// </summary>
    public async Task<ServiceError?> DeleteAsync(Guid projectId, Guid tagId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManage() is { } denied)
        {
            return denied;
        }

        var result = await db.WithProjectLockAsync<bool>(projectId, async () =>
        {
            var tag = await db.ProjectMemberTags.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.Id == tagId, cancellationToken);
            if (tag is null)
            {
                return ServiceError.NotFound("member_tag_not_found");
            }

            var unassignedFrom = await db.ProjectMemberTagAssignments.CountAsync(a => a.ProjectId == projectId && a.TagId == tagId, cancellationToken);
            var key = await db.KeyOfAsync(projectId, cancellationToken);
            db.ProjectMemberTags.Remove(tag);
            audit.Add(new AuditEntry(AuditEvents.MemberTagDeleted, AuditTargets.MemberTag, tag.Id, new { key, name = tag.Name, unassignedFrom }, ProjectId: projectId));
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }

    /// <summary>살아 있는 구성원에게 태그를 붙인다 (member_tag.assign). 이미 붙어 있으면 아무것도 하지 않는다.</summary>
    public Task<ServiceError?> AssignAsync(Guid projectId, Guid userId, Guid tagId, CancellationToken cancellationToken) =>
        ChangeAsync(projectId, userId, tagId, assign: true, cancellationToken);

    /// <summary>태그를 뗀다 (member_tag.assign). 붙어 있지 않으면 아무것도 하지 않는다. 삭제된 사용자에게서도 뗄 수 있다.</summary>
    public Task<ServiceError?> UnassignAsync(Guid projectId, Guid userId, Guid tagId, CancellationToken cancellationToken) =>
        ChangeAsync(projectId, userId, tagId, assign: false, cancellationToken);

    private async Task<ServiceError?> ChangeAsync(Guid projectId, Guid userId, Guid tagId, bool assign, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanDo(ProjectActions.MemberTagAssign) is { } denied)
        {
            return denied;
        }

        var result = await db.WithProjectLockAsync<bool>(projectId, async () =>
        {
            if (await db.MemberProblemAsync(projectId, userId, alive: assign, cancellationToken) is { } problem)
            {
                return problem;
            }

            var tagName = await db.ProjectMemberTags.Where(t => t.ProjectId == projectId && t.Id == tagId).Select(t => t.Name).SingleOrDefaultAsync(cancellationToken);
            if (tagName is null)
            {
                return ServiceError.NotFound("member_tag_not_found");
            }

            var existing = await db.ProjectMemberTagAssignments.SingleOrDefaultAsync(a => a.ProjectId == projectId && a.UserId == userId && a.TagId == tagId, cancellationToken);
            if (existing is not null == assign)
            {
                return false;
            }

            if (assign)
            {
                db.ProjectMemberTagAssignments.Add(new ProjectMemberTagAssignment { ProjectId = projectId, UserId = userId, TagId = tagId });
            }
            else
            {
                db.ProjectMemberTagAssignments.Remove(existing!);
            }

            var key = await db.KeyOfAsync(projectId, cancellationToken);
            audit.Add(new AuditEntry(assign ? AuditEvents.MemberTagAssigned : AuditEvents.MemberTagUnassigned, AuditTargets.User, userId, new { key, tagId, tagName }, ProjectId: projectId));
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }

    private static ServiceResult<string> Name(string? name) => ProjectText.Validate(name, MemberTagRules.NameMaxLength) switch
    {
        TextValidation.Empty => ServiceError.BadRequest("member_tag_name_empty"),
        TextValidation.TooLong => ServiceError.BadRequest("member_tag_name_too_long", new Dictionary<string, object> { ["max"] = MemberTagRules.NameMaxLength }),
        _ => ProjectText.Clean(name!),
    };
}
