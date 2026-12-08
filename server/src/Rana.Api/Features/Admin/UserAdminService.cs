using System.Data;
using Microsoft.EntityFrameworkCore;
using Rana.Api.Features.Auth;
using Rana.Api.Features.Profiles;
using Rana.Api.Features.Sessions;
using Rana.Api.Json;
using Rana.Core.Accounts;
using Rana.Core.Entities;
using Rana.Core.Security;
using Rana.Data;

namespace Rana.Api.Features.Admin;

public sealed record CreateUserCommand(
    string Username,
    string? Password,
    string? Name,
    string? Email,
    string? Locale,
    string? TimeZone,
    bool IsAdmin);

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
        var requireChange = configuration.GetValue("Rana:Auth:RequirePasswordChangeOnFirstLogin", false);
        var user = new User
        {
            Username = command.Username,
            NormalizedUsername = normalizedUsername,
            PasswordHash = PasswordHasher.Hash(command.Password ?? oneTimePassword!),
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
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            // 위에서 확인한 뒤 같은 아이디나 이메일이 먼저 저장된 경우 (유니크 인덱스). 다른 저장 실패는 그대로 올려 보낸다.
            return ServiceError.Conflict("username_or_email_taken");
        }

        return new CreatedUser(user, oneTimePassword);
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

    /// <summary>사람 계정 하나. 삭제된 계정도 돌려준다 (삭제 표시를 보고 복구할 수 있게).</summary>
    public Task<User?> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId && u.Type == UserType.Human, cancellationToken);

    /// <summary>
    /// 프로필과 관리자 권한을 바꾼다. 하나라도 실패하면 아무것도 바뀌지 않는다.
    /// 관리자 권한을 빼면 이미 로그인한 세션에서도 다음 요청부터 관리자 API가 막힌다 (요청마다 DB에서 읽는다).
    /// </summary>
    public Task<ServiceResult<User>> UpdateAsync(Guid userId, UpdateUserCommand command, CancellationToken cancellationToken) =>
        SerializableAsync<User>(async () =>
        {
            var user = await FindLivingAsync(userId, cancellationToken);
            if (user is null)
            {
                return ServiceError.NotFound("user_not_found");
            }

            if (await profiles.ApplyAsync(user, command.Profile, cancellationToken) is { } problem)
            {
                return problem;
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

        return SerializableAsync<User>(async () =>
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

            await sessions.RevokeAllAsync(userId, except: null, cancellationToken);
            return user;
        }, cancellationToken);
    }

    /// <summary>
    /// 삭제된 사용자를 되살린다. 예전 비밀번호는 되살리지 않고 새 일회용 비밀번호를 발급한다. 잠금은 풀리고, 세션은 되살아나지 않는다.
    /// 삭제할 때 비운 이메일은 돌아오지 않는다.
    /// </summary>
    public async Task<ServiceResult<IssuedOneTimePassword>> RestoreAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId && u.Type == UserType.Human, cancellationToken);
        if (user is null)
        {
            return ServiceError.NotFound("user_not_found");
        }

        if (user.DeletedAt is null)
        {
            return ServiceError.Conflict("user_not_deleted");
        }

        user.DeletedAt = null;
        var (oneTimePassword, expiresAt) = ResetToOneTimePassword(user);
        await db.SaveChangesAsync(cancellationToken);
        return new IssuedOneTimePassword(user, oneTimePassword, expiresAt);
    }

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

        var (oneTimePassword, expiresAt) = ResetToOneTimePassword(user);
        await db.SaveChangesAsync(cancellationToken);
        await sessions.RevokeAllAsync(user.Id, except: null, cancellationToken);
        return new IssuedOneTimePassword(user, oneTimePassword, expiresAt);
    }

    /// <summary>로그인 잠금만 푼다. 비밀번호와 세션은 그대로다.</summary>
    public async Task<ServiceError?> UnlockAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await FindLivingAsync(userId, cancellationToken);
        if (user is null)
        {
            return ServiceError.NotFound("user_not_found");
        }

        user.FailedLoginCount = 0;
        user.LockoutEnd = null;
        await db.SaveChangesAsync(cancellationToken);
        return null;
    }

    private Task<User?> FindLivingAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(u => u.Id == userId && u.DeletedAt == null && u.Type == UserType.Human, cancellationToken);

    private (string OneTimePassword, DateTime ExpiresAt) ResetToOneTimePassword(User user)
    {
        var oneTimePassword = OneTimePassword.Generate();
        var expiresAt = time.GetUtcNow().UtcDateTime + OneTimePassword.Lifetime;
        user.PasswordHash = PasswordHasher.Hash(oneTimePassword);
        user.PasswordExpiresAt = expiresAt;
        user.MustChangePassword = true;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.FailedLoginCount = 0;
        user.LockoutEnd = null;
        return (oneTimePassword, expiresAt);
    }

    /// <summary>
    /// 관리자를 잃게 하는 변경(강등, 삭제)의 대상. 관리자가 아니거나, 그 사람 말고도 살아 있는 관리자가 있을 때만 걸린다.
    /// 확인과 변경을 UPDATE 한 문장으로 하므로 SQLite에서는 동시에 와도 관리자가 0명이 되지 않는다.
    /// </summary>
    private IQueryable<User> WhileAnotherAdminRemains(Guid userId) =>
        db.Users.Where(u => u.Id == userId && u.DeletedAt == null
            && (!u.IsAdmin || db.Users.Any(other => other.Id != userId && other.IsAdmin && other.DeletedAt == null && other.Type == UserType.Human)));

    /// <summary>
    /// Serializable 트랜잭션으로 돌린다. 오류를 돌려주면 되돌리고(추적 중인 변경도 버린다), 성공하면 확정한다.
    /// PostgreSQL의 READ COMMITTED에서는 두 관리자가 서로를 동시에 내리면 각 문장이 상대를 아직 관리자로 보아 둘 다 성공할 수 있다 (write skew).
    /// Serializable은 그중 하나를 직렬화 실패로 되돌리므로, 처음부터 다시 해 본다 (그때는 관리자가 하나뿐임을 본다).
    /// </summary>
    private async Task<ServiceResult<T>> SerializableAsync<T>(Func<Task<ServiceResult<T>>> work, CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                var result = await work();
                if (result.Error is null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
                else
                {
                    // 되돌린 변경이 추적 엔터티에 남아, 같은 요청에서 나중에 저장하는 코드가 생겨도 함께 저장되지 않게 한다.
                    db.ChangeTracker.Clear();
                }

                return result;
            }
            catch (Exception exception) when (attempt < maxAttempts && DbErrors.IsSerializationFailure(exception))
            {
                // 실패한 시도에서 바꾼 엔터티가 다음 시도에 섞이지 않게 비운다.
                db.ChangeTracker.Clear();
            }
        }
    }

    private static ServiceError? UsernameProblem(string username) => Username.Validate(username) switch
    {
        UsernameValidation.Empty => ServiceError.BadRequest("username_empty"),
        UsernameValidation.TooLong => ServiceError.BadRequest("username_too_long", new Dictionary<string, object> { ["max"] = Username.MaxLength }),
        UsernameValidation.InvalidFormat => ServiceError.BadRequest("username_invalid_format"),
        UsernameValidation.Reserved => ServiceError.BadRequest("username_reserved"),
        _ => null,
    };
}
