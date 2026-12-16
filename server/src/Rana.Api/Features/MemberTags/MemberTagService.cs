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

/// <summary>
/// 프로젝트 구성원 태그 (기획 문서 2026-12-09 결정). 표시용이고 권한과 관계없다. HTTP는 모른다.
/// <list type="bullet">
/// <item>읽기는 구성원 누구나 한다.</item>
/// <item>만들기는 member_tag.create, 붙이고 떼기는 member_tag.assign 동작이다.</item>
/// <item>이름과 색 바꾸기, 지우기는 프로젝트를 관리하는 사람(관리자, 소유자, 프로젝트 관리자)만 한다.</item>
/// </list>
/// 붙이고 떼기는 멱등이다: 이미 그렇게 되어 있으면 바꾸지도 기록하지도 않는다.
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

        var (name, color) = (Name(command.Name), Color(command.Color));
        if ((name.Error ?? color.Error) is { } problem)
        {
            return problem;
        }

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
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            db.ChangeTracker.Clear();
            return ServiceError.Conflict("member_tag_name_taken");
        }

        return tag;
    }

    /// <summary>이름과 색을 바꾼다. 바뀐 필드마다 전과 후를 남기고, 바뀐 것이 없으면 저장하지도 기록하지도 않는다.</summary>
    public async Task<ServiceResult<ProjectMemberTag>> UpdateAsync(Guid projectId, Guid tagId, UpdateMemberTagCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManage() is { } denied)
        {
            return denied;
        }

        var tag = await db.ProjectMemberTags.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.Id == tagId, cancellationToken);
        if (tag is null)
        {
            return ServiceError.NotFound("member_tag_not_found");
        }

        var name = command.Name.HasValue ? Name(command.Name.Value) : tag.Name;
        var color = command.Color.HasValue ? Color(command.Color.Value) : tag.Color;
        if ((name.Error ?? color.Error) is { } problem)
        {
            return problem;
        }

        var normalizedName = ProjectText.Normalize(name.Value!);
        if (normalizedName != tag.NormalizedName
            && await db.ProjectMemberTags.AnyAsync(t => t.ProjectId == projectId && t.NormalizedName == normalizedName && t.Id != tagId, cancellationToken))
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
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // 읽은 뒤 다른 요청이 지웠다.
            db.ChangeTracker.Clear();
            return ServiceError.NotFound("member_tag_not_found");
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            db.ChangeTracker.Clear();
            return ServiceError.Conflict("member_tag_name_taken");
        }

        return tag;
    }

    /// <summary>
    /// 태그를 지운다. 붙은 것도 함께 지워지고(FK cascade), 표시용이라 떼어진 사람마다 남기지 않고 그 수만 남긴다.
    /// 지우기와 기록을 SaveChanges 한 번에 저장한다.
    /// </summary>
    public async Task<ServiceError?> DeleteAsync(Guid projectId, Guid tagId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManage() is { } denied)
        {
            return denied;
        }

        var tag = await db.ProjectMemberTags.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.Id == tagId, cancellationToken);
        if (tag is null)
        {
            return ServiceError.NotFound("member_tag_not_found");
        }

        var unassignedFrom = await db.ProjectMemberTagAssignments.CountAsync(a => a.ProjectId == projectId && a.TagId == tagId, cancellationToken);
        var key = await db.KeyOfAsync(projectId, cancellationToken);
        db.ProjectMemberTags.Remove(tag);
        audit.Add(new AuditEntry(AuditEvents.MemberTagDeleted, AuditTargets.MemberTag, tag.Id, new { key, name = tag.Name, unassignedFrom }, ProjectId: projectId));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // 다른 요청이 먼저 지웠다. 기록도 함께 저장되지 않았다.
            db.ChangeTracker.Clear();
        }

        return null;
    }

    /// <summary>
    /// 살아 있는 구성원에게 태그를 붙인다 (member_tag.assign). 확인한 뒤 같은 것이 먼저 붙었으면 이미 된 것으로 보고,
    /// 태그가 먼저 지워졌으면 404 member_tag_not_found다.
    /// </summary>
    public async Task<ServiceError?> AssignAsync(Guid projectId, Guid userId, Guid tagId, CancellationToken cancellationToken)
    {
        var (tag, key, problem) = await FindAsync(projectId, userId, tagId, alive: true, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        if (await db.ProjectMemberTagAssignments.AnyAsync(a => a.ProjectId == projectId && a.UserId == userId && a.TagId == tagId, cancellationToken))
        {
            return null;
        }

        db.ProjectMemberTagAssignments.Add(new ProjectMemberTagAssignment { ProjectId = projectId, UserId = userId, TagId = tagId });
        audit.Add(new AuditEntry(AuditEvents.MemberTagAssigned, AuditTargets.User, userId, new { key, tagId, tagName = tag!.Name }, ProjectId: projectId));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            db.ChangeTracker.Clear();
            return null;
        }
        catch (DbUpdateException exception) when (DbErrors.IsForeignKeyViolation(exception))
        {
            // 확인한 뒤 태그나 구성원이 먼저 지워진 경우
            db.ChangeTracker.Clear();
            return await db.MemberProblemAsync(projectId, userId, alive: false, cancellationToken) ?? ServiceError.NotFound("member_tag_not_found");
        }

        return null;
    }

    /// <summary>태그를 뗀다 (member_tag.assign). 붙어 있지 않으면 아무것도 하지 않는다. 삭제된 사용자에게서도 뗄 수 있다.</summary>
    public async Task<ServiceError?> UnassignAsync(Guid projectId, Guid userId, Guid tagId, CancellationToken cancellationToken)
    {
        var (tag, key, problem) = await FindAsync(projectId, userId, tagId, alive: false, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        var assignment = await db.ProjectMemberTagAssignments.SingleOrDefaultAsync(a => a.ProjectId == projectId && a.UserId == userId && a.TagId == tagId, cancellationToken);
        if (assignment is null)
        {
            return null;
        }

        db.ProjectMemberTagAssignments.Remove(assignment);
        audit.Add(new AuditEntry(AuditEvents.MemberTagUnassigned, AuditTargets.User, userId, new { key, tagId, tagName = tag!.Name }, ProjectId: projectId));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // 다른 요청이 먼저 뗐다 (태그 삭제나 구성원 빼기의 cascade 포함). 기록도 함께 저장되지 않았다.
            db.ChangeTracker.Clear();
        }

        return null;
    }

    /// <summary>member_tag.assign 동작, 구성원, 그 프로젝트의 태그를 차례로 본다.</summary>
    private async Task<(MemberTagSummary? Tag, string? Key, ServiceError? Problem)> FindAsync(Guid projectId, Guid userId, Guid tagId, bool alive, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if ((gate.CanDo(ProjectActions.MemberTagAssign) ?? await db.MemberProblemAsync(projectId, userId, alive, cancellationToken)) is { } problem)
        {
            return (null, null, problem);
        }

        var tag = await db.ProjectMemberTags
            .Where(t => t.ProjectId == projectId && t.Id == tagId)
            .Select(t => new MemberTagSummary(t.Id, t.Name, t.Color))
            .SingleOrDefaultAsync(cancellationToken);
        return tag is null
            ? (null, null, ServiceError.NotFound("member_tag_not_found"))
            : (tag, await db.KeyOfAsync(projectId, cancellationToken), null);
    }

    private static ServiceResult<string> Name(string? name) => ProjectText.Validate(name, MemberTagRules.NameMaxLength) switch
    {
        TextValidation.Empty => ServiceError.BadRequest("member_tag_name_empty"),
        TextValidation.TooLong => ServiceError.BadRequest("member_tag_name_too_long", new Dictionary<string, object> { ["max"] = MemberTagRules.NameMaxLength }),
        _ => ProjectText.Clean(name!),
    };

    /// <summary>#rrggbb만 받고 소문자로 저장한다. null이면 없음이다.</summary>
    private static ServiceResult<string?> Color(string? color) => color switch
    {
        null => new ServiceResult<string?>(null, null),
        _ when MemberTagRules.IsColor(color) => MemberTagRules.NormalizeColor(color),
        _ => ServiceError.BadRequest("member_tag_color_invalid"),
    };
}
