using Microsoft.EntityFrameworkCore;
using Rana.Api.Auth;
using Rana.Api.Features.Audit;
using Rana.Api.Features.ProjectMembers;
using Rana.Api.Json;
using Rana.Api.Localization;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using Rana.Core.Projects;
using Rana.Data;

namespace Rana.Api.Features.Projects;

public sealed record CreateProjectCommand(string? Key, string? Name, string? Description);

/// <summary>보낸 것만 바꾼다. 키는 바꿀 수 없다 (엔드포인트가 거절한다).</summary>
public sealed record UpdateProjectCommand(Optional<string?> Name, Optional<string?> Description);

/// <summary>프로젝트와 그 소유자.</summary>
public sealed record ProjectRow(Project Project, User Owner);

/// <summary>요청한 사람이 보는 프로젝트 하나와 그 안에서의 자리.</summary>
public sealed record ProjectView(Project Project, User Owner, ProjectGate Gate);

/// <summary>관리자의 전체 목록. Trashed가 null이면 휴지통 안팎을 모두 준다.</summary>
public sealed record ProjectQuery(string? Search, bool? Trashed, int Limit, int Offset)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
}

public sealed record ProjectPage(IReadOnlyList<ProjectRow> Projects, int Total);

/// <summary>
/// 프로젝트 만들기, 읽기, 고치기, 휴지통, 소유권 넘기기. HTTP는 모른다. 권한은 PermissionService.ProjectAsync의 ProjectGate로 본다.
/// 휴지통에 있는 프로젝트는 복원과 영구 삭제만 된다. 영구 삭제는 휴지통에 있는 것만 되고, 딸린 것(구성원, 역할, 상태, 작업 등)은 DB가 cascade로 지운다.
/// </summary>
public sealed class ProjectService(
    RanaDbContext db,
    PermissionService permissions,
    CurrentUser currentUser,
    AuditWriter audit,
    MessageCatalog catalog,
    TimeProvider time,
    IConfiguration configuration)
{
    public static readonly TimeSpan MinTrashRetention = TimeSpan.FromDays(1);

    /// <summary>휴지통 보관 기간. 지나면 정리 작업이 영구 삭제한다. 프로그램 설정 기능이 생기기 전까지 설정 파일에서 읽는다.</summary>
    public TimeSpan TrashRetention
    {
        get
        {
            var retention = TimeSpan.FromDays(configuration.GetValue("Rana:Trash:RetentionDays", 7));
            return retention < MinTrashRetention ? MinTrashRetention : retention;
        }
    }

    /// <summary>
    /// 만든 사람이 소유자이자 구성원이 된다. 기본 역할과 상태(ProjectDefaults)를 서버 기본 언어의 이름으로 함께 넣는다.
    /// 프로젝트, 구성원, 역할, 상태, 감사 기록을 SaveChanges 한 번에 저장한다.
    /// </summary>
    public async Task<ServiceResult<ProjectView>> CreateAsync(CreateProjectCommand command, CancellationToken cancellationToken)
    {
        if (await currentUser.GetAsync(cancellationToken) is not { } user)
        {
            return ServiceError.Unauthorized("unauthorized");
        }

        var (key, name, description) = (Key(command.Key), Name(command.Name), Description(command.Description));
        if ((key.Error ?? name.Error ?? description.Error) is { } problem)
        {
            return problem;
        }

        // 휴지통에 있는 프로젝트의 키와도 겹칠 수 없다.
        if (await db.Projects.AnyAsync(p => p.Key == key.Value, cancellationToken))
        {
            return ServiceError.Conflict("project_key_taken");
        }

        var now = time.GetUtcNow().UtcDateTime;
        var project = new Project { Key = key.Value!, Name = name.Value!, Description = description.Value, OwnerId = user.Id };
        db.Projects.Add(project);
        db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = user.Id, JoinedAt = now });
        var roles = ProjectDefaults.Roles.Select(r =>
        {
            var roleName = catalog.Get(catalog.DefaultLocale, r.NameKey);
            return new ProjectRole
            {
                ProjectId = project.Id,
                Name = RoleName.Clean(roleName),
                NormalizedName = RoleName.Normalize(roleName),
                Actions = [.. r.Actions.Select(a => a.Key)],
            };
        }).ToList();
        db.ProjectRoles.AddRange(roles);
        var statuses = ProjectDefaults.Statuses.Select(s => new TaskItemStatus
        {
            ProjectId = project.Id,
            Name = ProjectText.Clean(catalog.Get(catalog.DefaultLocale, s.NameKey)),
            Category = s.Category,
            SortKey = s.SortKey,
        }).ToList();
        db.TaskStatuses.AddRange(statuses);
        audit.Add(new AuditEntry(
            AuditEvents.ProjectCreated,
            AuditTargets.Project,
            project.Id,
            new { key = project.Key, name = project.Name, roles = roles.Select(r => r.Name), statuses = statuses.Select(s => s.Name) },
            ProjectId: project.Id));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            // 확인한 뒤 같은 키가 먼저 저장된 경우
            db.ChangeTracker.Clear();
            return ServiceError.Conflict("project_key_taken");
        }

        return await GetAsync(project.Id, cancellationToken);
    }

    /// <summary>
    /// 내가 구성원(소유자 포함)인 프로젝트. 관리자에게도 자기 것만 준다 (전체는 AdminListAsync).
    /// trashed면 휴지통에서 내가 복원할 수 있는 것(소유자이거나 프로젝트 관리자)을 준다. 키 순이다.
    /// </summary>
    public async Task<List<ProjectRow>> ListMineAsync(bool trashed, CancellationToken cancellationToken)
    {
        if (await currentUser.GetAsync(cancellationToken) is not { } user)
        {
            return [];
        }

        var projects = trashed
            ? db.Projects.Where(p => p.DeletedAt != null
                && (p.OwnerId == user.Id || db.ProjectMembers.Any(m => m.ProjectId == p.Id && m.UserId == user.Id && m.IsProjectAdmin)))
            : db.Projects.Where(p => p.DeletedAt == null
                && (p.OwnerId == user.Id || db.ProjectMembers.Any(m => m.ProjectId == p.Id && m.UserId == user.Id)));
        return await WithOwner(projects).ToListAsync(cancellationToken);
    }

    /// <summary>모든 프로젝트 (관리자 전용). 키와 이름으로 찾는다. 키 순이다.</summary>
    public async Task<ProjectPage> AdminListAsync(ProjectQuery query, CancellationToken cancellationToken)
    {
        var projects = db.Projects.AsQueryable();
        if (query.Trashed is { } trashed)
        {
            projects = trashed ? projects.Where(p => p.DeletedAt != null) : projects.Where(p => p.DeletedAt == null);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            // 키는 대문자로 저장한다. 이름은 소문자로 바꿔 비교한다 (SQLite의 lower는 ASCII만 바꾼다).
            var term = query.Search.Trim().Normalize(System.Text.NormalizationForm.FormC);
            var upper = term.ToUpperInvariant();
            var lower = term.ToLowerInvariant();
            projects = projects.Where(p => p.Key.Contains(upper) || p.Name.ToLower().Contains(lower));
        }

        var total = await projects.CountAsync(cancellationToken);
        var page = await WithOwner(projects).Skip(query.Offset).Take(query.Limit).ToListAsync(cancellationToken);
        return new ProjectPage(page, total);
    }

    /// <summary>프로젝트 하나. 휴지통에 있으면 관리하는 사람에게만 보인다.</summary>
    public async Task<ServiceResult<ProjectView>> GetAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanSee() is { } problem)
        {
            return problem;
        }

        var row = await WithOwner(db.Projects.Where(p => p.Id == projectId)).SingleOrDefaultAsync(cancellationToken);
        return row is null ? ServiceError.NotFound("project_not_found") : new ProjectView(row.Project, row.Owner, gate);
    }

    /// <summary>이름과 설명을 바꾼다 (project.update). 바뀐 필드마다 전과 후를 남기고, 바뀐 것이 없으면 저장하지도 기록하지도 않는다.</summary>
    public async Task<ServiceResult<ProjectView>> UpdateAsync(Guid projectId, UpdateProjectCommand command, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanDo(ProjectActions.ProjectUpdate) is { } denied)
        {
            return denied;
        }

        var project = await db.Projects.SingleOrDefaultAsync(p => p.Id == projectId, cancellationToken);
        if (project is null)
        {
            return ServiceError.NotFound("project_not_found");
        }

        if (project.DeletedAt is not null)
        {
            return ServiceError.Conflict("project_in_trash");
        }

        var name = command.Name.HasValue ? Name(command.Name.Value) : project.Name;
        var description = command.Description.HasValue ? Description(command.Description.Value) : project.Description;
        if ((name.Error ?? description.Error) is { } problem)
        {
            return problem;
        }

        var changes = new Dictionary<string, object>();
        if (name.Value != project.Name)
        {
            changes["name"] = new { before = project.Name, after = name.Value };
        }

        if (description.Value != project.Description)
        {
            changes["description"] = new { before = project.Description, after = description.Value };
        }

        if (changes.Count > 0)
        {
            project.Name = name.Value!;
            project.Description = description.Value;
            // 이름은 바뀌었으면 changes에 있으므로 키만 남긴다 (details 길이 상한 안에 전과 후가 다 들어가게).
            audit.Add(new AuditEntry(AuditEvents.ProjectUpdated, AuditTargets.Project, project.Id, new { key = project.Key, changes }, ProjectId: project.Id));
            await db.SaveChangesAsync(cancellationToken);
        }

        var owner = await db.Users.AsNoTracking().SingleAsync(u => u.Id == project.OwnerId, cancellationToken);
        return new ProjectView(project, owner, gate);
    }

    /// <summary>휴지통으로 옮긴다 (프로젝트 관리). 옮기는 문장은 휴지통 밖인 것만 바꾸므로, 동시에 둘이 옮겨도 기록은 하나다.</summary>
    public async Task<ServiceError?> TrashAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManage() is { } denied)
        {
            return denied;
        }

        var now = time.GetUtcNow().UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var project = await db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => new { p.Key, p.Name }).SingleOrDefaultAsync(cancellationToken);
        if (project is null)
        {
            // 그사이 영구 삭제되었다.
            return ServiceError.NotFound("project_not_found");
        }

        var moved = await db.Projects.Where(p => p.Id == projectId && p.DeletedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, now).SetProperty(p => p.UpdatedAt, now), cancellationToken);
        if (moved == 0)
        {
            return ServiceError.Conflict("project_in_trash");
        }

        await audit.WriteAsync(new AuditEntry(AuditEvents.ProjectDeleted, AuditTargets.Project, projectId, new { key = project.Key, name = project.Name }, ProjectId: projectId), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    /// <summary>휴지통에서 꺼낸다. 키는 휴지통에 있는 동안에도 예약되어 있으므로 겹치지 않는다.</summary>
    public async Task<ServiceError?> RestoreAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanManageTrash() is { } denied)
        {
            return denied;
        }

        var now = time.GetUtcNow().UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var project = await db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => new { p.Key, p.Name }).SingleOrDefaultAsync(cancellationToken);
        if (project is null)
        {
            // 그사이 영구 삭제되었다.
            return ServiceError.NotFound("project_not_found");
        }

        var restored = await db.Projects.Where(p => p.Id == projectId && p.DeletedAt != null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, (DateTime?)null).SetProperty(p => p.UpdatedAt, now), cancellationToken);
        if (restored == 0)
        {
            return ServiceError.Conflict("project_not_in_trash");
        }

        await audit.WriteAsync(new AuditEntry(AuditEvents.ProjectRestored, AuditTargets.Project, projectId, new { key = project.Key, name = project.Name }, ProjectId: projectId), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    /// <summary>휴지통에 있는 프로젝트를 바로 영구 삭제한다 (프로젝트 관리). 되돌릴 수 없다.</summary>
    public async Task<ServiceError?> PurgeAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        return gate.CanManageTrash() ?? await PurgeOneAsync(projectId, "purged", null, cancellationToken);
    }

    /// <summary>
    /// 휴지통 보관 기간이 지난 프로젝트를 영구 삭제한다 (TrashCleanupService). 서버가 스스로 한 일로 남긴다.
    /// 프로젝트마다 따로 확정하므로, 중간에 실패해도 앞의 것은 지워진 채로 남고 나머지는 다음 정리 때 지운다.
    /// </summary>
    public async Task<int> PurgeExpiredAsync(CancellationToken cancellationToken)
    {
        var before = time.GetUtcNow().UtcDateTime - TrashRetention;
        var expired = await db.Projects.Where(p => p.DeletedAt != null && p.DeletedAt < before).Select(p => p.Id).ToListAsync(cancellationToken);
        audit.RunAs(AuditActor.System, AuditVia.Server);
        var purged = 0;
        foreach (var projectId in expired)
        {
            // 그사이 복원되었거나, 복원했다가 다시 휴지통에 넣어 보관 기간이 새로 시작되었으면 넘어간다.
            if (await PurgeOneAsync(projectId, "retention", before, cancellationToken) is null)
            {
                purged++;
            }
        }

        return purged;
    }

    /// <summary>
    /// 소유권을 넘긴다. 받는 사람은 그 프로젝트의 살아 있는 구성원이어야 한다. 넘긴 사람은 구성원으로 남고 프로젝트 관리자가 된다
    /// (project.admin_appointed, cause owner_changed). 소유자인지는 트랜잭션 안에서 새로 읽은 값으로 다시 본다.
    /// 받는 사람이 구성원인지 본 뒤 빠지면 구성원이 아닌 소유자가 생기므로, 읽기부터 저장까지를 Serializable로 묶는다.
    /// 이미 소유자면 바꾸지도 기록하지도 않는다.
    /// </summary>
    public async Task<ServiceError?> TransferOwnerAsync(Guid projectId, Guid newOwnerId, CancellationToken cancellationToken)
    {
        var gate = await permissions.ProjectAsync(projectId, cancellationToken);
        if (gate.CanTransfer() is { } denied)
        {
            return denied;
        }

        var result = await db.SerializableAsync<bool>(async () =>
        {
            var project = await db.Projects.SingleOrDefaultAsync(p => p.Id == projectId, cancellationToken);
            if (project is null)
            {
                return ServiceError.NotFound("project_not_found");
            }

            if (project.DeletedAt is not null)
            {
                return ServiceError.Conflict("project_in_trash");
            }

            // 트랜잭션 전에 본 소유자는 그사이 바뀌었을 수 있다 (관리자가 먼저 넘김). 새로 읽은 소유자로 다시 본다.
            if (!gate.User.IsAdmin && project.OwnerId != gate.User.Id)
            {
                return ServiceError.Forbidden("project_owner_required");
            }

            if (project.OwnerId == newOwnerId)
            {
                return false;
            }

            var receiverIsMember = await db.ProjectMembers
                .Where(m => m.ProjectId == projectId && m.UserId == newOwnerId)
                .Join(db.Users.Where(u => u.DeletedAt == null && u.Type == UserType.Human), m => m.UserId, u => u.Id, (m, u) => u.Id)
                .AnyAsync(cancellationToken);
            if (!receiverIsMember)
            {
                return ServiceError.BadRequest("project_owner_not_member");
            }

            var previousOwnerId = project.OwnerId;
            var previous = await db.ProjectMembers.SingleOrDefaultAsync(m => m.ProjectId == projectId && m.UserId == previousOwnerId, cancellationToken);
            if (previous is not { IsProjectAdmin: true })
            {
                // 넘긴 사람이 프로젝트 관리자가 되는 것도 임명이다. 어느 경로로 생겼든 admin_appointed만 골라 봐도 빠지지 않게 남긴다.
                audit.Add(ProjectMemberService.AdminAppointed(projectId, project.Key, previousOwnerId, "owner_changed"));
            }

            if (previous is null)
            {
                db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = previousOwnerId, IsProjectAdmin = true, JoinedAt = time.GetUtcNow().UtcDateTime });
            }
            else
            {
                previous.IsProjectAdmin = true;
            }

            project.OwnerId = newOwnerId;
            audit.Add(new AuditEntry(
                AuditEvents.ProjectOwnerChanged,
                AuditTargets.Project,
                projectId,
                new { key = project.Key, previousOwnerId, ownerId = newOwnerId },
                ProjectId: projectId));
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }

    /// <summary>
    /// 휴지통에 있는 것만 지운다. 지우는 문장과 기록을 한 트랜잭션으로 묶는다. 그사이 복원되었으면 409 project_not_in_trash다.
    /// trashedBefore를 주면(정리 작업) 그 시각 전에 휴지통에 들어간 것만 지운다. 목록을 읽은 뒤 복원했다가 다시 넣은 것은 보관 기간이 새로 시작되었기 때문이다.
    /// </summary>
    private async Task<ServiceError?> PurgeOneAsync(Guid projectId, string cause, DateTime? trashedBefore, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var project = await db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => new { p.Key, p.Name }).SingleOrDefaultAsync(cancellationToken);
        if (project is null)
        {
            return ServiceError.NotFound("project_not_found");
        }

        var deleted = await db.Projects
            .Where(p => p.Id == projectId && p.DeletedAt != null && (trashedBefore == null || p.DeletedAt < trashedBefore))
            .ExecuteDeleteAsync(cancellationToken);
        if (deleted == 0)
        {
            return ServiceError.Conflict("project_not_in_trash");
        }

        await audit.WriteAsync(new AuditEntry(AuditEvents.ProjectPurged, AuditTargets.Project, projectId, new { key = project.Key, name = project.Name, cause }, ProjectId: projectId), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    /// <summary>소유자를 붙인다. 키 순이다.</summary>
    private IQueryable<ProjectRow> WithOwner(IQueryable<Project> projects) =>
        from p in projects.AsNoTracking()
        join u in db.Users on p.OwnerId equals u.Id
        orderby p.Key
        select new ProjectRow(p, u);

    private static ServiceResult<string> Key(string? key) => ProjectKey.Validate(key) switch
    {
        ProjectKeyValidation.Empty => ServiceError.BadRequest("project_key_empty"),
        ProjectKeyValidation.Invalid => ServiceError.BadRequest("project_key_invalid", new Dictionary<string, object> { ["min"] = ProjectKey.MinLength, ["max"] = ProjectKey.MaxLength }),
        _ => ProjectKey.Normalize(key!),
    };

    private static ServiceResult<string> Name(string? name) => ProjectText.Validate(name, ProjectText.NameMaxLength) switch
    {
        TextValidation.Empty => ServiceError.BadRequest("project_name_empty"),
        TextValidation.TooLong => ServiceError.BadRequest("project_name_too_long", new Dictionary<string, object> { ["max"] = ProjectText.NameMaxLength }),
        _ => ProjectText.Clean(name!),
    };

    /// <summary>비면 없음(null)이다.</summary>
    private static ServiceResult<string?> Description(string? description) => ProjectText.Validate(description, ProjectText.DescriptionMaxLength) switch
    {
        TextValidation.Empty => new ServiceResult<string?>(null, null),
        TextValidation.TooLong => ServiceError.BadRequest("project_description_too_long", new Dictionary<string, object> { ["max"] = ProjectText.DescriptionMaxLength }),
        _ => ProjectText.Clean(description!),
    };
}
