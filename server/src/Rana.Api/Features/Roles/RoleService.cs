using Microsoft.EntityFrameworkCore;
using Rana.Api.Features.Audit;
using Rana.Api.Json;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using Rana.Data;

namespace Rana.Api.Features.Roles;

/// <summary>동작은 생략하면 빈 목록이다.</summary>
public sealed record CreateRoleCommand(string Name, string? Description, IReadOnlyList<string?> Actions);

/// <summary>보낸 것만 바꾼다. 동작은 보내면 통째로 바꾼다. Version은 고치기 전에 읽은 값이다.</summary>
public sealed record UpdateRoleCommand(Optional<string?> Name, Optional<string?> Description, Optional<string?[]?> Actions, int Version);

/// <summary>
/// 시스템 역할 관리(관리자 전용)와 사용자에게 배정하고 빼기. HTTP는 모른다.
/// 기본 역할은 정확히 하나다. 지울 수 없고, 다른 역할을 기본으로 지정해야만 바뀐다.
/// 배정과 배정 해제는 멱등이다: 이미 그렇게 되어 있으면 바꾸지도 기록하지도 않는다.
/// </summary>
public sealed class RoleService(RanaDbContext db, AuditWriter audit, TimeProvider time)
{
    /// <summary>이름 순이다.</summary>
    public Task<List<SystemRole>> ListAsync(CancellationToken cancellationToken) =>
        db.SystemRoles.AsNoTracking().OrderBy(r => r.NormalizedName).ToListAsync(cancellationToken);

    public Task<SystemRole?> GetAsync(Guid roleId, CancellationToken cancellationToken) =>
        db.SystemRoles.AsNoTracking().SingleOrDefaultAsync(r => r.Id == roleId, cancellationToken);

    public async Task<ServiceResult<SystemRole>> CreateAsync(CreateRoleCommand command, CancellationToken cancellationToken)
    {
        var (name, description, actions) = (Name(command.Name), Description(command.Description), CleanActions(command.Actions));
        if ((name.Error ?? description.Error ?? actions.Error) is { } problem)
        {
            return problem;
        }

        var normalizedName = RoleName.Normalize(name.Value!);
        if (await db.SystemRoles.AnyAsync(r => r.NormalizedName == normalizedName, cancellationToken))
        {
            return ServiceError.Conflict("role_name_taken");
        }

        var role = new SystemRole { Name = name.Value!, NormalizedName = normalizedName, Description = description.Value, Actions = actions.Value! };
        db.SystemRoles.Add(role);
        audit.Add(new AuditEntry(AuditEvents.RoleCreated, AuditTargets.Role, role.Id, new { name = role.Name, actions = role.Actions, isDefault = false }));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            // 확인한 뒤 같은 이름이 먼저 저장된 경우 (대소문자만 다른 이름을 동시에 만들 때 등)
            db.ChangeTracker.Clear();
            return ServiceError.Conflict("role_name_taken");
        }

        return role;
    }

    /// <summary>
    /// 이름, 설명, 동작을 바꾼다. 기록에는 바뀐 필드마다 전과 후를 남긴다. 읽은 뒤 다른 곳에서 고쳤으면(Version이 다르면) 409 role_changed이고 아무것도 바뀌지 않는다.
    /// 확인과 저장은 조건부 UPDATE 한 문장이다 (WHERE version = 읽은 값). 같은 Version으로 동시에 와도 하나만 된다.
    /// 바뀐 것이 없으면 저장하지도 기록하지도 않는다.
    /// </summary>
    public async Task<ServiceResult<SystemRole>> UpdateAsync(Guid roleId, UpdateRoleCommand command, CancellationToken cancellationToken)
    {
        var role = await db.SystemRoles.SingleOrDefaultAsync(r => r.Id == roleId, cancellationToken);
        if (role is null)
        {
            return ServiceError.NotFound("role_not_found");
        }

        if (role.Version != command.Version)
        {
            return ServiceError.Conflict("role_changed");
        }

        var name = command.Name.HasValue ? Name(command.Name.Value) : role.Name;
        var description = command.Description.HasValue ? Description(command.Description.Value) : role.Description;
        var actions = command.Actions.HasValue ? CleanActions(command.Actions.Value) : role.Actions;
        if ((name.Error ?? description.Error ?? actions.Error) is { } problem)
        {
            return problem;
        }

        var normalizedName = RoleName.Normalize(name.Value!);
        if (normalizedName != role.NormalizedName
            && await db.SystemRoles.AnyAsync(r => r.NormalizedName == normalizedName && r.Id != roleId, cancellationToken))
        {
            return ServiceError.Conflict("role_name_taken");
        }

        var changes = new Dictionary<string, object>();
        if (name.Value != role.Name)
        {
            changes["name"] = new { before = role.Name, after = name.Value };
        }

        if (!actions.Value!.SequenceEqual(role.Actions))
        {
            changes["actions"] = new { before = role.Actions, after = actions.Value };
        }

        if (description.Value != role.Description)
        {
            changes["description"] = new { before = role.Description, after = description.Value };
        }

        if (changes.Count == 0)
        {
            return role;
        }

        role.Name = name.Value!;
        role.NormalizedName = normalizedName;
        role.Description = description.Value;
        role.Actions = actions.Value!;
        audit.Add(new AuditEntry(AuditEvents.RoleUpdated, AuditTargets.Role, role.Id, new { name = role.Name, changes }));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // 읽은 뒤 다른 요청이 먼저 고쳤거나 지웠다 (조건부 UPDATE가 0행).
            db.ChangeTracker.Clear();
            return ServiceError.Conflict("role_changed");
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            db.ChangeTracker.Clear();
            return ServiceError.Conflict("role_name_taken");
        }

        return role;
    }

    /// <summary>
    /// 역할을 지운다. 배정도 함께 지워지고(FK cascade), 잃는 사람마다 role.unassigned를 남긴다. 기본 역할은 지울 수 없다.
    /// 잃는 사람을 읽은 뒤 배정이 더해지면 기록에서 빠지므로, 읽기부터 지우기까지를 Serializable로 묶는다.
    /// </summary>
    public Task<ServiceResult<SystemRole>> DeleteAsync(Guid roleId, CancellationToken cancellationToken) =>
        db.SerializableAsync<SystemRole>(async () =>
        {
            var role = await db.SystemRoles.AsNoTracking().SingleOrDefaultAsync(r => r.Id == roleId, cancellationToken);
            if (role is null)
            {
                return ServiceError.NotFound("role_not_found");
            }

            if (role.IsDefault)
            {
                return ServiceError.Conflict("role_is_default");
            }

            // 삭제된 사용자는 삭제할 때 이미 role.unassigned(cause deleted)를 남겼으므로 뺀다.
            var holders = await db.UserRoles
                .Where(ur => ur.RoleId == roleId)
                .Join(db.Users.Where(u => u.DeletedAt == null), ur => ur.UserId, u => u.Id, (ur, u) => u.Id)
                .ToListAsync(cancellationToken);

            // 읽은 뒤 기본으로 지정되었으면 지우지 않는다.
            var deleted = await db.SystemRoles.Where(r => r.Id == roleId && !r.IsDefault).ExecuteDeleteAsync(cancellationToken);
            if (deleted == 0)
            {
                return ServiceError.Conflict("role_changed");
            }

            audit.Add(new AuditEntry(AuditEvents.RoleDeleted, AuditTargets.Role, roleId, new { name = role.Name, actions = role.Actions, unassignedFrom = holders.Count }));
            foreach (var userId in holders)
            {
                audit.Add(Unassigned(userId, new RoleSummary(role.Id, role.Name), "role_deleted"));
            }

            await db.SaveChangesAsync(cancellationToken);
            return role;
        }, cancellationToken);

    /// <summary>
    /// 그 역할을 기본으로 한다. 옛 기본을 끄고 새 기본을 켜는 두 문장이다. 이미 기본이면 바꾸지도 기록하지도 않는다.
    /// 켤 대상이 그사이 지워졌으면(0행) 끈 것도 되돌리고 404다. 이미 있는 계정의 배정은 그대로다.
    /// </summary>
    public Task<ServiceResult<SystemRole>> SetDefaultAsync(Guid roleId, CancellationToken cancellationToken) =>
        db.SerializableAsync<SystemRole>(async () =>
        {
            var role = await db.SystemRoles.AsNoTracking().SingleOrDefaultAsync(r => r.Id == roleId, cancellationToken);
            if (role is null)
            {
                return ServiceError.NotFound("role_not_found");
            }

            if (role.IsDefault)
            {
                return role;
            }

            var previous = await db.SystemRoles.AsNoTracking()
                .Where(r => r.IsDefault)
                .Select(r => new RoleSummary(r.Id, r.Name))
                .SingleOrDefaultAsync(cancellationToken);
            var now = time.GetUtcNow().UtcDateTime;
            try
            {
                await db.SystemRoles.Where(r => r.IsDefault)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsDefault, false).SetProperty(r => r.UpdatedAt, now), cancellationToken);
                var set = await db.SystemRoles.Where(r => r.Id == roleId)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsDefault, true).SetProperty(r => r.UpdatedAt, now), cancellationToken);
                if (set == 0)
                {
                    return ServiceError.NotFound("role_not_found");
                }
            }
            catch (Exception exception) when (DbErrors.IsUniqueViolation(exception))
            {
                // 다른 요청이 그사이 다른 역할을 기본으로 켰다 (기본은 하나뿐이라는 유니크 인덱스).
                return ServiceError.Conflict("role_changed");
            }

            audit.Add(new AuditEntry(AuditEvents.RoleMadeDefault, AuditTargets.Role, roleId, new { name = role.Name, previous }));
            await db.SaveChangesAsync(cancellationToken);
            role.IsDefault = true;
            return role;
        }, cancellationToken);

    /// <summary>
    /// 사용자에게 역할을 배정한다. 삭제된 사용자와 봇에게는 배정하지 않는다 (404 user_not_found).
    /// 확인한 뒤 같은 배정이 먼저 저장되었으면 이미 된 것으로 보고, 역할이 먼저 지워졌으면 404 role_not_found다.
    /// </summary>
    public async Task<ServiceError?> AssignAsync(Guid userId, Guid roleId, CancellationToken cancellationToken)
    {
        var (role, problem) = await FindAsync(userId, roleId, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        if (await db.UserRoles.AnyAsync(ur => ur.UserId == userId && ur.RoleId == roleId, cancellationToken))
        {
            return null;
        }

        db.UserRoles.Add(new UserRole { UserId = userId, RoleId = roleId });
        audit.Add(Assigned(userId, role!, "assigned"));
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
            db.ChangeTracker.Clear();
            return ServiceError.NotFound("role_not_found");
        }

        return null;
    }

    /// <summary>배정을 뺀다. 배정이 없으면(그사이 빠졌어도) 아무것도 하지 않는다.</summary>
    public async Task<ServiceError?> UnassignAsync(Guid userId, Guid roleId, CancellationToken cancellationToken)
    {
        var (role, problem) = await FindAsync(userId, roleId, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        var assignment = await db.UserRoles.SingleOrDefaultAsync(ur => ur.UserId == userId && ur.RoleId == roleId, cancellationToken);
        if (assignment is null)
        {
            return null;
        }

        db.UserRoles.Remove(assignment);
        audit.Add(Unassigned(userId, role!, "unassigned"));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // 다른 요청이 먼저 뺐다 (역할 삭제의 cascade 포함). 기록도 함께 저장되지 않았다.
            db.ChangeTracker.Clear();
        }

        return null;
    }

    /// <summary>role.assigned 기록. 대상은 사용자이고, 역할은 그때의 이름과 함께 남긴다.</summary>
    public static AuditEntry Assigned(Guid userId, RoleSummary role, string cause) =>
        new(AuditEvents.RoleAssigned, AuditTargets.User, userId, new { roleId = role.Id, roleName = role.Name, cause });

    /// <summary>role.unassigned 기록. 대상은 사용자이고, 역할은 그때의 이름과 함께 남긴다.</summary>
    public static AuditEntry Unassigned(Guid userId, RoleSummary role, string cause) =>
        new(AuditEvents.RoleUnassigned, AuditTargets.User, userId, new { roleId = role.Id, roleName = role.Name, cause });

    /// <summary>배정할 수 있는 사용자(살아 있는 사람)와 역할을 찾는다.</summary>
    private async Task<(RoleSummary? Role, ServiceError? Problem)> FindAsync(Guid userId, Guid roleId, CancellationToken cancellationToken)
    {
        if (!await db.Users.AnyAsync(u => u.Id == userId && u.DeletedAt == null && u.Type == UserType.Human, cancellationToken))
        {
            return (null, ServiceError.NotFound("user_not_found"));
        }

        var role = await db.SystemRoles.Where(r => r.Id == roleId).Select(r => new RoleSummary(r.Id, r.Name)).SingleOrDefaultAsync(cancellationToken);
        return role is null ? (null, ServiceError.NotFound("role_not_found")) : (role, null);
    }

    private static ServiceResult<string> Name(string? name) => RoleName.Validate(name) switch
    {
        RoleNameValidation.Empty => ServiceError.BadRequest("role_name_empty"),
        RoleNameValidation.TooLong => ServiceError.BadRequest("role_name_too_long", new Dictionary<string, object> { ["max"] = RoleName.MaxLength }),
        _ => RoleName.Clean(name!),
    };

    /// <summary>앞뒤 공백을 지우고 NFC로 맞춘다. 비면 없음(null)이다.</summary>
    private static ServiceResult<string?> Description(string? description) =>
        description?.Trim().Normalize(System.Text.NormalizationForm.FormC) switch
        {
            null or "" => new ServiceResult<string?>(null, null),
            { Length: > RoleName.DescriptionMaxLength } => ServiceError.BadRequest("role_description_too_long", new Dictionary<string, object> { ["max"] = RoleName.DescriptionMaxLength }),
            var cleaned => cleaned,
        };

    /// <summary>시스템 동작만 받는다. 겹친 것은 하나로 하고, 동작 목록에 정의한 순서로 맞춘다 (바뀌었는지 비교하기 쉽게).</summary>
    private static ServiceResult<string[]> CleanActions(IReadOnlyList<string?>? actions)
    {
        if (actions is null || actions.Any(a => a is null))
        {
            return ServiceError.BadRequest("invalid_request");
        }

        foreach (var action in actions)
        {
            switch (ActionCatalog.ScopeOf(action))
            {
                case null:
                    return ServiceError.BadRequest("action_unknown", new Dictionary<string, object> { ["action"] = action! });
                case ActionScope.Project:
                    return ServiceError.BadRequest("action_wrong_scope", new Dictionary<string, object> { ["action"] = action! });
            }
        }

        return SystemActions.All.Select(a => a.Key).Where(actions.Contains).ToArray();
    }
}
