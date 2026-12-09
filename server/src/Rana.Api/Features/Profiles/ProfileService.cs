using Microsoft.EntityFrameworkCore;
using Rana.Api.Features.Audit;
using Rana.Api.Json;
using Rana.Core.Accounts;
using Rana.Core.Entities;
using Rana.Data;

namespace Rana.Api.Features.Profiles;

/// <summary>바꿀 프로필 값. 보내지 않은 필드는 그대로 두고, null은 지운다.</summary>
public sealed record ProfileChanges(
    Optional<string?> Name = default,
    Optional<string?> Email = default,
    Optional<string?> Locale = default,
    Optional<string?> TimeZone = default);

/// <summary>
/// 감사 기록에 담는 프로필 값. 허용 목록이다: 이 네 필드 말고는 담지 않는다 (비밀번호 해시나 securityStamp가 섞이지 않게).
/// </summary>
public sealed record ProfileSnapshot(string? Name, string? Email, string? Locale, string? TimeZone)
{
    public static ProfileSnapshot Of(User user) => new(user.Name, user.Email, user.Locale, user.TimeZone);

    /// <summary>바뀐 필드만 {필드: {before, after}}로 돌려준다. 바뀐 것이 없으면 빈 사전이다.</summary>
    public static Dictionary<string, object> Changes(ProfileSnapshot before, ProfileSnapshot after)
    {
        var changes = new Dictionary<string, object>();
        Compare("name", before.Name, after.Name);
        Compare("email", before.Email, after.Email);
        Compare("locale", before.Locale, after.Locale);
        Compare("timeZone", before.TimeZone, after.TimeZone);
        return changes;

        void Compare(string field, string? old, string? @new)
        {
            if (!string.Equals(old, @new, StringComparison.Ordinal))
            {
                changes[field] = new { before = old, after = @new };
            }
        }
    }
}

/// <summary>
/// 이름, 이메일, 언어, 시간대의 규칙. 계정 생성, 관리자의 사용자 수정, 내 프로필 수정이 함께 쓴다. HTTP는 모른다.
/// </summary>
public sealed class ProfileService(RanaDbContext db, AuditWriter audit)
{
    /// <summary>
    /// 내 프로필을 고치고 저장한다. 바뀐 것이 있으면 user.updated(행위자와 대상이 같은 사람)를 같은 저장에서 남긴다.
    /// 저장이 실패하면 추적 중인 변경을 버린다 (같은 요청의 나중 저장에 섞이지 않게).
    /// </summary>
    public async Task<ServiceError?> UpdateOwnAsync(User user, ProfileChanges changes, CancellationToken cancellationToken)
    {
        var before = ProfileSnapshot.Of(user);
        if (await ApplyAsync(user, changes, cancellationToken) is { } problem)
        {
            return problem;
        }

        if (ProfileSnapshot.Changes(before, ProfileSnapshot.Of(user)) is { Count: > 0 } changed)
        {
            audit.Add(new AuditEntry(AuditEvents.UserUpdated, AuditTargets.User, user.Id, new { changes = changed }));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            // 이메일을 확인한 뒤 다른 사용자가 같은 이메일을 먼저 저장한 경우
            db.ChangeTracker.Clear();
            return ServiceError.Conflict("email_taken");
        }
    }

    /// <summary>
    /// 사용자에게 바꿀 값을 적용한다. 하나라도 규칙에 어긋나면 아무것도 바꾸지 않고 오류를 돌려준다. 저장은 부르는 쪽이 한다.
    /// 이메일은 다른 사용자와 겹치면 안 된다 (자기 이메일의 대소문자만 바꾸는 것은 된다).
    /// </summary>
    public async Task<ServiceError?> ApplyAsync(User user, ProfileChanges changes, CancellationToken cancellationToken)
    {
        var name = user.Name;
        if (changes.Name is { HasValue: true, Value: var newName })
        {
            name = string.IsNullOrWhiteSpace(newName) ? null : newName.Trim();
            if (name is { Length: > Profile.NameMaxLength })
            {
                return ServiceError.BadRequest("name_too_long", new Dictionary<string, object> { ["max"] = Profile.NameMaxLength });
            }
        }

        var (email, normalizedEmail) = (user.Email, user.NormalizedEmail);
        if (changes.Email is { HasValue: true, Value: var newEmail })
        {
            if (string.IsNullOrWhiteSpace(newEmail))
            {
                (email, normalizedEmail) = (null, null);
            }
            else
            {
                if (!EmailAddress.IsValid(newEmail))
                {
                    return ServiceError.BadRequest("email_invalid");
                }

                (email, normalizedEmail) = (newEmail.Trim(), EmailAddress.Normalize(newEmail));
                if (await db.Users.AnyAsync(u => u.NormalizedEmail == normalizedEmail && u.Id != user.Id, cancellationToken))
                {
                    return ServiceError.Conflict("email_taken");
                }
            }
        }

        var locale = user.Locale;
        if (changes.Locale is { HasValue: true, Value: var newLocale })
        {
            if (newLocale is not null && !Profile.IsValidLocale(newLocale))
            {
                return ServiceError.BadRequest("locale_invalid");
            }

            locale = newLocale;
        }

        var timeZone = user.TimeZone;
        if (changes.TimeZone is { HasValue: true, Value: var newTimeZone })
        {
            if (newTimeZone is not null && !Profile.IsValidTimeZone(newTimeZone))
            {
                return ServiceError.BadRequest("time_zone_invalid");
            }

            timeZone = newTimeZone;
        }

        user.Name = name;
        user.Email = email;
        user.NormalizedEmail = normalizedEmail;
        user.Locale = locale;
        user.TimeZone = timeZone;
        return null;
    }
}
