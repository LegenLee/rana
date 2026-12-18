using Microsoft.EntityFrameworkCore;
using Rana.Api.Auth;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Projects;
using Rana.Api.Json;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using Rana.Core.Projects;
using Rana.Data;

namespace Rana.Api.Features.Tags;

/// <summary>색은 생략하거나 null이면 없음이다.</summary>
public sealed record CreateTagCommand(string? Name, string? Color);

/// <summary>보낸 것만 바꾼다. 색에 null을 보내면 지운다.</summary>
public sealed record UpdateTagCommand(Optional<string?> Name, Optional<string?> Color);

/// <summary>
/// 작업 태그 목록. 프로젝트 구성원 태그(MemberTagService)와 다른 목록이다. HTTP는 모른다.
/// <list type="bullet">
/// <item>읽기는 구성원 누구나, 만들기는 tag.create 동작이다.</item>
/// <item>이름과 색 바꾸기, 지우기는 프로젝트를 관리하는 사람(관리자, 소유자, 프로젝트 관리자)만 한다.</item>
/// <item>작업에 붙이고 떼기는 작업 내용의 변경이라 TaskService가 한다 (task.update).</item>
/// </list>
/// 바꾸는 일은 모두 프로젝트를 잠그고 한다 (ProjectLock). 작업을 만들거나 태그를 붙이는 동안 그 태그가 지워지지 않게 하려는 것이다.
/// </summary>
public sealed class TagService(RanaDbContext db, PermissionService permissions, AuditWriter audit, TimeProvider time)
{
    /// <summary>이름 순이다.</summary>
    public async Task<ServiceResult<List<Tag>>> ListAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        return gate.CanRead() is { } problem
            ? problem
            : await db.Tags.AsNoTracking().Where(t => t.ProjectId == projectId).OrderBy(t => t.NormalizedName).ToListAsync(cancellationToken);
    }

    public async Task<ServiceResult<Tag>> CreateAsync(Guid projectId, CreateTagCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanDo(ProjectActions.TagCreate) is { } denied)
        {
            return denied;
        }

        var (name, color) = (Name(command.Name), ColorInput.Parse(command.Color));
        if ((name.Error ?? color.Error) is { } problem)
        {
            return problem;
        }

        return await db.WithProjectLockAsync<Tag>(projectId, async () =>
        {
            var normalizedName = ProjectText.Normalize(name.Value!);
            if (await db.Tags.AnyAsync(t => t.ProjectId == projectId && t.NormalizedName == normalizedName, cancellationToken))
            {
                return ServiceError.Conflict("tag_name_taken");
            }

            var tag = new Tag
            {
                ProjectId = projectId,
                Name = name.Value!,
                NormalizedName = normalizedName,
                Color = color.Value,
                CreatedAt = time.GetUtcNow().UtcDateTime,
            };
            db.Tags.Add(tag);
            var key = await db.KeyOfAsync(projectId, cancellationToken);
            audit.Add(new AuditEntry(AuditEvents.TagCreated, AuditTargets.Tag, tag.Id, new { key, name = tag.Name, color = tag.Color }, ProjectId: projectId));
            await db.SaveChangesAsync(cancellationToken);
            return tag;
        }, cancellationToken);
    }

    /// <summary>이름과 색을 바꾼다. 바뀐 필드마다 전과 후를 남기고, 바뀐 것이 없으면 저장하지도 기록하지도 않는다.</summary>
    public async Task<ServiceResult<Tag>> UpdateAsync(Guid projectId, Guid tagId, UpdateTagCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManage() is { } denied)
        {
            return denied;
        }

        return await db.WithProjectLockAsync<Tag>(projectId, async () =>
        {
            var tag = await db.Tags.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.Id == tagId, cancellationToken);
            if (tag is null)
            {
                return ServiceError.NotFound("tag_not_found");
            }

            var name = command.Name.HasValue ? Name(command.Name.Value) : tag.Name;
            var color = command.Color.HasValue ? ColorInput.Parse(command.Color.Value) : tag.Color;
            if ((name.Error ?? color.Error) is { } problem)
            {
                return problem;
            }

            var normalizedName = ProjectText.Normalize(name.Value!);
            if (normalizedName != tag.NormalizedName
                && await db.Tags.AnyAsync(t => t.ProjectId == projectId && t.NormalizedName == normalizedName && t.Id != tagId, cancellationToken))
            {
                return ServiceError.Conflict("tag_name_taken");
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

            tag.Name = name.Value!;
            tag.NormalizedName = normalizedName;
            tag.Color = color.Value;
            var key = await db.KeyOfAsync(projectId, cancellationToken);
            audit.Add(new AuditEntry(AuditEvents.TagUpdated, AuditTargets.Tag, tag.Id, new { key, name = tag.Name, changes }, ProjectId: projectId));
            await db.SaveChangesAsync(cancellationToken);
            return tag;
        }, cancellationToken);
    }

    /// <summary>
    /// 태그를 지운다. 작업에 붙은 것도 함께 지워지고(FK cascade), 붙어 있던 작업의 수만 남긴다 (작업마다 이력을 남기지는 않는다).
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
            var tag = await db.Tags.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.Id == tagId, cancellationToken);
            if (tag is null)
            {
                return ServiceError.NotFound("tag_not_found");
            }

            var removedFrom = await db.TaskTags.CountAsync(tt => tt.ProjectId == projectId && tt.TagId == tagId, cancellationToken);
            var key = await db.KeyOfAsync(projectId, cancellationToken);
            db.Tags.Remove(tag);
            audit.Add(new AuditEntry(AuditEvents.TagDeleted, AuditTargets.Tag, tag.Id, new { key, name = tag.Name, removedFrom }, ProjectId: projectId));
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }

    private static ServiceResult<string> Name(string? name) => ProjectText.Validate(name, TaskRules.NameMaxLength) switch
    {
        TextValidation.Empty => ServiceError.BadRequest("tag_name_empty"),
        TextValidation.TooLong => ServiceError.BadRequest("tag_name_too_long", new Dictionary<string, object> { ["max"] = TaskRules.NameMaxLength }),
        _ => ProjectText.Clean(name!),
    };
}
