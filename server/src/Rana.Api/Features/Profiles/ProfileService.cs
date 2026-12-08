using Microsoft.EntityFrameworkCore;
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
/// 이름, 이메일, 언어, 시간대의 규칙. 계정 생성, 관리자의 사용자 수정, 내 프로필 수정이 함께 쓴다. HTTP는 모른다.
/// </summary>
public sealed class ProfileService(RanaDbContext db)
{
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
