using Microsoft.EntityFrameworkCore;
using Rana.Core.Entities;
using Rana.Data;

namespace Rana.Api.Features.Users;

/// <summary>
/// 로그인한 누구나 쓰는 사용자 찾기 (기획 문서 2026-12-15 결정). 구성원을 넣을 때와 2단계 채팅의 멘션에 쓴다.
/// 관리자 API와 달리 살아 있는 사람만, 아이디와 이름으로만 찾고, 이메일은 주지도 찾지도 않는다.
/// </summary>
public sealed class UserDirectoryService(RanaDbContext db)
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 20;

    /// <summary>아이디 순이다. 찾을 말이 비면 처음부터 limit개다.</summary>
    public async Task<List<User>> SearchAsync(string? search, int limit, CancellationToken cancellationToken)
    {
        var users = db.Users.AsNoTracking().Where(u => u.Type == UserType.Human && u.DeletedAt == null);
        if (!string.IsNullOrWhiteSpace(search))
        {
            // 아이디는 소문자로 정규화한 칼럼과 비교한다. 이름은 소문자로 바꿔 비교한다 (SQLite의 lower는 ASCII만 바꾼다).
            var term = search.Trim().Normalize(System.Text.NormalizationForm.FormC).ToLowerInvariant();
            users = users.Where(u => u.NormalizedUsername.Contains(term) || (u.Name != null && u.Name.ToLower().Contains(term)));
        }

        return await users.OrderBy(u => u.NormalizedUsername).Take(limit).ToListAsync(cancellationToken);
    }
}
