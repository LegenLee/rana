using Microsoft.EntityFrameworkCore;
using Rana.Api.Features.Auth;
using Rana.Api.Features.Sessions;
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

/// <summary>관리자가 계정을 만들고 일회용 비밀번호를 재발급한다. HTTP는 모른다.</summary>
public sealed class UserAdminService(RanaDbContext db, SessionService sessions, TimeProvider time, IConfiguration configuration)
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

        string? normalizedEmail = null;
        if (!string.IsNullOrWhiteSpace(command.Email))
        {
            if (!EmailAddress.IsValid(command.Email))
            {
                return ServiceError.BadRequest("email_invalid");
            }

            normalizedEmail = EmailAddress.Normalize(command.Email);
            if (await db.Users.AnyAsync(u => u.NormalizedEmail == normalizedEmail, cancellationToken))
            {
                return ServiceError.Conflict("email_taken");
            }
        }

        if (command.Password is { } password && AuthService.PasswordProblem(password) is { } passwordProblem)
        {
            return passwordProblem;
        }

        // DB 칼럼 길이를 넘는 값은 저장할 때 오류가 나므로 먼저 거른다.
        var name = string.IsNullOrWhiteSpace(command.Name) ? null : command.Name.Trim();
        if (name is { Length: > Profile.NameMaxLength })
        {
            return ServiceError.BadRequest("name_too_long", new Dictionary<string, object> { ["max"] = Profile.NameMaxLength });
        }

        if (command.Locale is { } locale && !Profile.IsValidLocale(locale))
        {
            return ServiceError.BadRequest("locale_invalid");
        }

        if (command.TimeZone is { } timeZone && !Profile.IsValidTimeZone(timeZone))
        {
            return ServiceError.BadRequest("time_zone_invalid");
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
            Email = string.IsNullOrWhiteSpace(command.Email) ? null : command.Email.Trim(),
            NormalizedEmail = normalizedEmail,
            Name = name,
            Locale = command.Locale,
            TimeZone = command.TimeZone,
        };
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

    /// <summary>
    /// 비밀번호를 잊은 사용자에게 새 일회용 비밀번호를 발급한다. 다른 기기의 세션과 갱신 토큰은 모두 끊고, 잠금도 푼다.
    /// </summary>
    public async Task<ServiceResult<(string OneTimePassword, DateTime ExpiresAt)>> IssueOneTimePasswordAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleOrDefaultAsync(
            u => u.Id == userId && u.DeletedAt == null && u.Type == UserType.Human,
            cancellationToken);
        if (user is null)
        {
            return ServiceError.NotFound("user_not_found");
        }

        var oneTimePassword = OneTimePassword.Generate();
        var expiresAt = time.GetUtcNow().UtcDateTime + OneTimePassword.Lifetime;
        user.PasswordHash = PasswordHasher.Hash(oneTimePassword);
        user.PasswordExpiresAt = expiresAt;
        user.MustChangePassword = true;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.FailedLoginCount = 0;
        user.LockoutEnd = null;
        await db.SaveChangesAsync(cancellationToken);
        await sessions.RevokeAllAsync(user.Id, except: null, cancellationToken);
        return (oneTimePassword, expiresAt);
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
