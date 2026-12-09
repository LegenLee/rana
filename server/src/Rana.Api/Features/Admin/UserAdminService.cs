using Microsoft.EntityFrameworkCore;
using Rana.Api.Auth;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Auth;
using Rana.Api.Features.Profiles;
using Rana.Api.Features.Roles;
using Rana.Api.Features.Sessions;
using Rana.Api.Json;
using Rana.Core.Accounts;
using Rana.Core.Entities;
using Rana.Core.Security;
using Rana.Data;

namespace Rana.Api.Features.Admin;

/// <summary>RoleIds가 null이면 기본 역할을 배정하고, 비었으면 아무것도 배정하지 않는다.</summary>
public sealed record CreateUserCommand(
    string Username,
    string? Password,
    string? Name,
    string? Email,
    string? Locale,
    string? TimeZone,
    bool IsAdmin,
    IReadOnlyList<Guid>? RoleIds = null);

/// <summary>만든 사용자와, 일회용 비밀번호로 만들었다면 그 원문 (이때 한 번만 돌려준다).</summary>
public sealed record CreatedUser(User User, string? OneTimePassword);

/// <summary>관리자의 사용자 수정. 보내지 않은 필드는 그대로 둔다. 아이디는 바꿀 수 없다.</summary>
public sealed record UpdateUserCommand(ProfileChanges Profile, Optional<bool> IsAdmin);

public sealed record UserQuery(string? Search, bool IncludeDeleted, int Limit, int Offset)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
}

public sealed record UserPage(IReadOnlyList<User> Users, int Total);

/// <summary>새로 발급한 일회용 비밀번호. 원문은 이때 한 번만 돌려준다.</summary>
public sealed record IssuedOneTimePassword(User User, string OneTimePassword, DateTime ExpiresAt);

/// <summary>
/// 관리자의 사용자 관리: 만들기, 목록과 조회, 수정, 관리자 권한 주고 빼기, 삭제와 복구, 일회용 비밀번호 재발급, 잠금 해제. HTTP는 모른다.
/// 마지막 관리자는 강등하거나 삭제할 수 없다.
/// </summary>
public sealed class UserAdminService(
    RanaDbContext db,
    SessionService sessions,
    ProfileService profiles,
    AuditWriter audit,
    PasswordHashGate hashGate,
    TimeProvider time,
    IConfiguration configuration)
{
    /// <summary>
    /// 가입은 관리자가 계정을 만들어 주는 방식만 있다. 요청에 담긴 것으로 방식이 갈린다.
    /// 비밀번호가 없으면 일회용 비밀번호를 만들고, 비밀번호만 있으면 프로필은 사용자가 채우고, 이름까지 있으면 바로 쓴다.
    /// </summary>
    public async Task<ServiceResult<CreatedUser>> CreateAsync(CreateUserCommand command, CancellationToken cancellationToken)
    {
        if (UsernameProblem(command.Username) is { } usernameProblem)
        {
            return usernameProblem;
        }

        var normalizedUsername = Username.Normalize(command.Username);
        // 삭제된 계정의 아이디도 예약되어 있으므로 DeletedAt과 상관없이 찾는다.
        if (await db.Users.AnyAsync(u => u.NormalizedUsername == normalizedUsername, cancellationToken))
        {
            return ServiceError.Conflict("username_taken");
        }

        if (command.Password is { } password && AuthService.PasswordProblem(password) is { } passwordProblem)
        {
            return passwordProblem;
        }

        var oneTimePassword = command.Password is null ? OneTimePassword.Generate() : null;
        if (await HashAsync(command.Password ?? oneTimePassword!, cancellationToken) is not { } passwordHash)
        {
            return AuthService.TooBusy;
        }

        var requireChange = configuration.GetValue("Rana:Auth:RequirePasswordChangeOnFirstLogin", false);
        // 역할을 읽고 배정하는 사이에 기본이 바뀌거나 그 역할이 지워지면, 다시 해서 바뀐 것을 보게 Serializable로 묶는다.
        return await db.SerializableAsync<CreatedUser>(async () =>
        {
            var user = new User
            {
                Username = command.Username,
                NormalizedUsername = normalizedUsername,
                PasswordHash = passwordHash,
                PasswordExpiresAt = oneTimePassword is null ? null : time.GetUtcNow().UtcDateTime + OneTimePassword.Lifetime,
                MustChangePassword = oneTimePassword is not null || requireChange,
                IsAdmin = command.IsAdmin,
            };

            var profile = new ProfileChanges(new(command.Name), new(command.Email), new(command.Locale), new(command.TimeZone));
            if (await profiles.ApplyAsync(user, profile, cancellationToken) is { } profileProblem)
            {
                return profileProblem;
            }

            db.Users.Add(user);
            var created = ProfileSnapshot.Of(user);
            audit.Add(new AuditEntry(AuditEvents.UserCreated, AuditTargets.User, user.Id, new
            {
                username = user.Username,
                created.Name,
                created.Email,
                created.Locale,
                created.TimeZone,
                isAdmin = user.IsAdmin,
                oneTimePassword = oneTimePassword is not null,
            }));
            // 관리자 권한은 어느 경로로 생기든 user.promoted로 남긴다 (승격만 보고 걸러도 빠지지 않게).
            if (user.IsAdmin)
            {
                audit.Add(new AuditEntry(AuditEvents.UserPromoted, AuditTargets.User, user.Id, new { cause = "created" }));
            }

            var roleIds = command.RoleIds ?? await db.SystemRoles.Where(r => r.IsDefault).Select(r => r.Id).ToListAsync(cancellationToken);
            if (await AddRolesAsync(user.Id, roleIds, cancellationToken) is { } roleProblem)
            {
                return roleProblem;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
            {
                // 위에서 확인한 뒤 같은 아이디나 이메일이 먼저 저장된 경우 (유니크 인덱스). 다른 저장 실패는 그대로 올려 보낸다.
                return ServiceError.Conflict("username_or_email_taken");
            }
            catch (DbUpdateException exception) when (DbErrors.IsForeignKeyViolation(exception))
            {
                // 확인한 뒤 역할이 먼저 지워진 경우. Serializable이 직렬화 실패로 먼저 잡으므로 대비일 뿐이다.
                return ServiceError.BadRequest("role_unknown");
            }

            return new CreatedUser(user, oneTimePassword);
        }, cancellationToken);
    }

    /// <summary>
    /// 역할 배정과 그 기록을 더한다 (겹친 id는 하나로). 없는 역할이 섞였으면 아무것도 더하지 않고 400이다. 저장은 부르는 쪽이 한다.
    /// 기본 역할로 배정할 때는 기본 역할의 id를 넘긴다 (기본이 없으면 빈 목록이라 아무것도 배정하지 않는다).
    /// </summary>
    private async Task<ServiceError?> AddRolesAsync(Guid userId, IReadOnlyList<Guid> roleIds, CancellationToken cancellationToken)
    {
        var wanted = roleIds.Distinct().ToList();
        var roles = await db.SystemRoles.AsNoTracking()
            .Where(r => wanted.Contains(r.Id))
            .Select(r => new RoleSummary(r.Id, r.Name))
            .ToListAsync(cancellationToken);
        if (wanted.Where(id => roles.All(r => r.Id != id)).Select(id => (Guid?)id).FirstOrDefault() is { } unknown)
        {
            return ServiceError.BadRequest("role_unknown", new Dictionary<string, object> { ["roleId"] = unknown });
        }

        foreach (var role in roles)
        {
            db.UserRoles.Add(new UserRole { UserId = userId, RoleId = role.Id });
            audit.Add(RoleService.Assigned(userId, role, "created"));
        }

        return null;
    }

    /// <summary>사람 계정 목록. 아이디 순이다. 검색어는 아이디, 이름, 이메일에 부분 일치하고 대소문자를 무시한다.</summary>
    public async Task<UserPage> ListAsync(UserQuery query, CancellationToken cancellationToken)
    {
        var users = db.Users.AsNoTracking().Where(u => u.Type == UserType.Human);
        if (!query.IncludeDeleted)
        {
            users = users.Where(u => u.DeletedAt == null);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            // 아이디와 이메일은 소문자로 정규화한 칼럼과 비교한다. 이름은 소문자로 바꿔 비교한다 (SQLite의 lower는 ASCII만 바꾼다).
            var term = query.Search.Trim().Normalize(System.Text.NormalizationForm.FormC).ToLowerInvariant();
            users = users.Where(u =>
                u.NormalizedUsername.Contains(term)
                || (u.NormalizedEmail != null && u.NormalizedEmail.Contains(term))
                || (u.Name != null && u.Name.ToLower().Contains(term)));
        }

        var total = await users.CountAsync(cancellationToken);
        var page = await users
            .OrderBy(u => u.NormalizedUsername)
            .Skip(query.Offset)
            .Take(query.Limit)
            .ToListAsync(cancellationToken);
        return new UserPage(page, total);
    }

    /// <summary>사용자들에게 배정된 시스템 역할. 응답에 싣는다.</summary>
    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<RoleSummary>>> RolesOfAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        db.RolesOfAsync(userIds, cancellationToken);

    /// <summary>사람 계정 하나. 삭제된 계정도 돌려준다 (삭제 표시를 보고 복구할 수 있게).</summary>
    public Task<User?> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId && u.Type == UserType.Human, cancellationToken);

    /// <summary>
    /// 프로필과 관리자 권한을 바꾼다. 하나라도 실패하면 아무것도 바뀌지 않는다.
    /// 관리자 권한을 빼면 이미 로그인한 세션에서도 다음 요청부터 관리자 API가 막힌다 (요청마다 DB에서 읽는다).
    /// </summary>
    public Task<ServiceResult<User>> UpdateAsync(Guid userId, UpdateUserCommand command, CancellationToken cancellationToken) =>
        db.SerializableAsync<User>(async () =>
        {
            var user = await FindLivingAsync(userId, cancellationToken);
            if (user is null)
            {
                return ServiceError.NotFound("user_not_found");
            }

            var before = ProfileSnapshot.Of(user);
            if (await profiles.ApplyAsync(user, command.Profile, cancellationToken) is { } problem)
            {
                return problem;
            }

            // 바뀐 것만 남긴다. 같은 값을 다시 보낸 수정은 기록하지 않는다.
            if (ProfileSnapshot.Changes(before, ProfileSnapshot.Of(user)) is { Count: > 0 } changed)
            {
                audit.Add(new AuditEntry(AuditEvents.UserUpdated, AuditTargets.User, user.Id, new { changes = changed }));
            }

            if (command.IsAdmin is { HasValue: true, Value: var wantsAdmin } && wantsAdmin != user.IsAdmin)
            {
                audit.Add(new AuditEntry(wantsAdmin ? AuditEvents.UserPromoted : AuditEvents.UserDemoted, AuditTargets.User, user.Id, new { cause = wantsAdmin ? "promoted" : "demoted" }));
            }

            if (command.IsAdmin is { HasValue: true, Value: false } && user.IsAdmin)
            {
                var now = time.GetUtcNow().UtcDateTime;
                var demoted = await WhileAnotherAdminRemains(userId)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsAdmin, false).SetProperty(u => u.UpdatedAt, now), cancellationToken);
                if (demoted == 0)
                {
                    return ServiceError.Conflict("last_admin");
                }
            }

            if (command.IsAdmin is { HasValue: true, Value: var isAdmin })
            {
                user.IsAdmin = isAdmin;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
            {
                // 이메일을 확인한 뒤 다른 사용자가 같은 이메일을 먼저 저장한 경우
                return ServiceError.Conflict("email_taken");
            }

            return user;
        }, cancellationToken);

    /// <summary>
    /// 소프트 삭제. 그 사용자의 세션과 갱신 토큰을 모두 끊는다. 아이디는 계속 예약되고, 이메일은 비워 다른 계정이 쓸 수 있게 한다.
    /// 자기 자신과 마지막 관리자는 삭제할 수 없다.
    /// </summary>
    public Task<ServiceResult<User>> DeleteAsync(Guid actorId, Guid userId, CancellationToken cancellationToken)
    {
        if (actorId == userId)
        {
            return Task.FromResult<ServiceResult<User>>(ServiceError.Conflict("cannot_delete_self"));
        }

        return db.SerializableAsync<User>(async () =>
        {
            var user = await FindLivingAsync(userId, cancellationToken);
            if (user is null)
            {
                return ServiceError.NotFound("user_not_found");
            }

            var now = time.GetUtcNow().UtcDateTime;
            var stamp = Guid.NewGuid().ToString("N");
            var deleted = await WhileAnotherAdminRemains(userId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.DeletedAt, now)
                    .SetProperty(u => u.UpdatedAt, now)
                    .SetProperty(u => u.Email, (string?)null)
                    .SetProperty(u => u.NormalizedEmail, (string?)null)
                    .SetProperty(u => u.SecurityStamp, stamp), cancellationToken);
            if (deleted == 0)
            {
                return ServiceError.Conflict("last_admin");
            }

            var ended = await sessions.RevokeAllAsync(userId, except: null, cancellationToken);
            // 2026-12-08 삭제할 때 비운 이메일도 기록에는 보관 기간 동안 남김.
            audit.Add(new AuditEntry(AuditEvents.UserDeleted, AuditTargets.User, userId, new { username = user.Username, email = user.Email, endedSessions = ended }));
            // 관리자 접근을 잃는 것도 user.demoted로 남긴다 (복구할 때의 user.promoted와 짝).
            if (user.IsAdmin)
            {
                audit.Add(new AuditEntry(AuditEvents.UserDemoted, AuditTargets.User, userId, new { cause = "deleted" }));
            }

            // 배정은 지우지 않고 남겨 복구할 때 돌아오게 하지만, 삭제된 동안은 아무 권한도 없으므로 잃는 것으로 남긴다.
            foreach (var role in await db.RolesOf(userId).ToListAsync(cancellationToken))
            {
                audit.Add(RoleService.Unassigned(userId, role, "deleted"));
            }

            await db.SaveChangesAsync(cancellationToken);
            return user;
        }, cancellationToken);
    }

    /// <summary>
    /// 삭제된 사용자를 되살린다. 예전 비밀번호는 되살리지 않고 새 일회용 비밀번호를 발급한다. 잠금은 풀리고, 세션은 되살아나지 않는다.
    /// 삭제할 때 비운 이메일은 돌아오지 않는다. 역할 배정은 삭제할 때 남겨 둔 것이 돌아온다 (그사이 지워진 역할은 빼고).
    /// </summary>
    public async Task<ServiceResult<IssuedOneTimePassword>> RestoreAsync(Guid userId, CancellationToken cancellationToken)
    {
        // 해시는 무거우므로 되살릴 수 없는 요청은 먼저 돌려보내고, 트랜잭션 밖에서 한 번만 한다.
        if (RestoreProblem(await FindHumanAsync(db.Users.AsNoTracking(), userId, cancellationToken)) is { } problem)
        {
            return problem;
        }

        if (await NewOneTimePasswordAsync(cancellationToken) is not { } issued)
        {
            return AuthService.TooBusy;
        }

        // 돌아올 역할을 읽은 뒤 그 역할이 지워지면 없는 역할을 되찾았다는 기록이 남으므로, 읽기부터 저장까지 Serializable로 묶는다.
        return await db.SerializableAsync<IssuedOneTimePassword>(async () =>
        {
            var user = await FindHumanAsync(db.Users, userId, cancellationToken);
            if (RestoreProblem(user) is { } changed)
            {
                return changed;
            }

            user!.DeletedAt = null;
            var expiresAt = ApplyOneTimePassword(user, issued.Hash);
            audit.Add(new AuditEntry(AuditEvents.UserRestored, AuditTargets.User, user.Id, new { username = user.Username }));
            if (user.IsAdmin)
            {
                audit.Add(new AuditEntry(AuditEvents.UserPromoted, AuditTargets.User, user.Id, new { cause = "restored" }));
            }

            foreach (var role in await db.RolesOf(user.Id).ToListAsync(cancellationToken))
            {
                audit.Add(RoleService.Assigned(user.Id, role, "restored"));
            }

            await db.SaveChangesAsync(cancellationToken);
            return new IssuedOneTimePassword(user, issued.Password, expiresAt);
        }, cancellationToken);
    }

    private static Task<User?> FindHumanAsync(IQueryable<User> users, Guid userId, CancellationToken cancellationToken) =>
        users.SingleOrDefaultAsync(u => u.Id == userId && u.Type == UserType.Human, cancellationToken);

    /// <summary>되살릴 수 없으면 그 까닭. 없는 사람 계정이면 404, 삭제되지 않았으면 409다.</summary>
    private static ServiceError? RestoreProblem(User? user) => user switch
    {
        null => ServiceError.NotFound("user_not_found"),
        { DeletedAt: null } => ServiceError.Conflict("user_not_deleted"),
        _ => null,
    };

    /// <summary>
    /// 비밀번호를 잊은 사용자에게 새 일회용 비밀번호를 발급한다. 다른 기기의 세션과 갱신 토큰은 모두 끊고, 잠금도 푼다.
    /// </summary>
    public async Task<ServiceResult<IssuedOneTimePassword>> IssueOneTimePasswordAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await FindLivingAsync(userId, cancellationToken);
        if (user is null)
        {
            return ServiceError.NotFound("user_not_found");
        }

        if (await NewOneTimePasswordAsync(cancellationToken) is not { } issued)
        {
            return AuthService.TooBusy;
        }

        // 비밀번호 저장, 세션 폐기, 감사 기록은 한 트랜잭션이다.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var ended = await sessions.RevokeAllAsync(user.Id, except: null, cancellationToken);
        var expiresAt = ApplyOneTimePassword(user, issued.Hash);
        audit.Add(new AuditEntry(AuditEvents.UserOneTimePasswordIssued, AuditTargets.User, user.Id, new { endedSessions = ended }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new IssuedOneTimePassword(user, issued.Password, expiresAt);
    }

    /// <summary>로그인 잠금만 푼다. 비밀번호와 세션은 그대로다.</summary>
    public async Task<ServiceError?> UnlockAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await FindLivingAsync(userId, cancellationToken);
        if (user is null)
        {
            return ServiceError.NotFound("user_not_found");
        }

        // 잠겨 있지도, 실패가 쌓여 있지도 않으면 바뀌는 것이 없으니 기록하지 않는다.
        var now = time.GetUtcNow().UtcDateTime;
        if (user is { FailedLoginCount: 0 } && !(user.LockoutEnd > now))
        {
            return null;
        }

        audit.Add(new AuditEntry(AuditEvents.UserUnlocked, AuditTargets.User, user.Id, new
        {
            lockedUntil = user.LockoutEnd > now ? user.LockoutEnd : null,
            failedAttempts = user.FailedLoginCount,
        }));
        user.FailedLoginCount = 0;
        user.LockoutEnd = null;
        await db.SaveChangesAsync(cancellationToken);
        return null;
    }

    private Task<User?> FindLivingAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(u => u.Id == userId && u.DeletedAt == null && u.Type == UserType.Human, cancellationToken);

    /// <summary>해시 자리를 얻어 해시한다. 기다리는 요청이 너무 많으면 null (429).</summary>
    private async Task<string?> HashAsync(string password, CancellationToken cancellationToken)
    {
        using var slot = await hashGate.EnterAsync(cancellationToken);
        return slot is null ? null : PasswordHasher.Hash(password);
    }

    private async Task<(string Password, string Hash)?> NewOneTimePasswordAsync(CancellationToken cancellationToken)
    {
        var password = OneTimePassword.Generate();
        return await HashAsync(password, cancellationToken) is { } hash ? (password, hash) : null;
    }

    /// <summary>일회용 비밀번호로 바꾸고, 다른 세션을 끊으려고 stamp를 갈고, 잠금을 푼다. 만료 시각을 돌려준다.</summary>
    private DateTime ApplyOneTimePassword(User user, string hash)
    {
        var expiresAt = time.GetUtcNow().UtcDateTime + OneTimePassword.Lifetime;
        user.PasswordHash = hash;
        user.PasswordExpiresAt = expiresAt;
        user.MustChangePassword = true;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.FailedLoginCount = 0;
        user.LockoutEnd = null;
        return expiresAt;
    }

    /// <summary>
    /// 관리자를 잃게 하는 변경(강등, 삭제)의 대상. 관리자가 아니거나, 그 사람 말고도 살아 있는 관리자가 있을 때만 걸린다.
    /// 확인과 변경을 UPDATE 한 문장으로 하므로 SQLite에서는 동시에 와도 관리자가 0명이 되지 않는다.
    /// </summary>
    private IQueryable<User> WhileAnotherAdminRemains(Guid userId) =>
        db.Users.Where(u => u.Id == userId && u.DeletedAt == null
            && (!u.IsAdmin || db.Users.Any(other => other.Id != userId && other.IsAdmin && other.DeletedAt == null && other.Type == UserType.Human)));

    private static ServiceError? UsernameProblem(string username) => Username.Validate(username) switch
    {
        UsernameValidation.Empty => ServiceError.BadRequest("username_empty"),
        UsernameValidation.TooLong => ServiceError.BadRequest("username_too_long", new Dictionary<string, object> { ["max"] = Username.MaxLength }),
        UsernameValidation.InvalidFormat => ServiceError.BadRequest("username_invalid_format"),
        UsernameValidation.Reserved => ServiceError.BadRequest("username_reserved"),
        _ => null,
    };
}
