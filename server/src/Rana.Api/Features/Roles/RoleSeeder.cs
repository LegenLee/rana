using Microsoft.EntityFrameworkCore;
using Rana.Api.Features.Audit;
using Rana.Api.Localization;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using Rana.Data;

namespace Rana.Api.Features.Roles;

/// <summary>
/// 기본 역할을 심는다. 마이그레이션 바로 뒤, 다른 일(create-admin 포함)보다 먼저 부른다.
/// 기본 역할은 지울 수 없으므로 한 번 심으면 늘 있다. 이름을 바꾸거나 다른 역할로 기본을 옮긴 뒤에도 다시 심지 않는다.
/// </summary>
public static class RoleSeeder
{
    /// <summary>처음 심는 기본 역할의 동작. 새 계정이 받는다.</summary>
    public static readonly string[] DefaultActions = [SystemActions.ProjectCreate.Key, SystemActions.ChatCreateGroup.Key];

    /// <summary>
    /// 기본 역할이 없으면 서버 기본 언어의 이름(roles.defaultName)으로 만든다. 기록은 서버가 스스로 한 일로 남는다.
    /// 여러 서버가 동시에 처음 켜져 다른 쪽이 먼저 심었으면(유니크 위반) 넘어가고, 끝에 기본이 정확히 하나인지 다시 본다.
    /// </summary>
    public static async Task SeedDefaultRoleAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RanaDbContext>();
        if (!await db.SystemRoles.AnyAsync(r => r.IsDefault, cancellationToken))
        {
            var catalog = scope.ServiceProvider.GetRequiredService<MessageCatalog>();
            var audit = scope.ServiceProvider.GetRequiredService<AuditWriter>();
            audit.RunAs(AuditActor.System, AuditVia.Server);

            var name = catalog.Get(catalog.DefaultLocale, "roles.defaultName");
            var role = new SystemRole
            {
                Name = RoleName.Clean(name),
                NormalizedName = RoleName.Normalize(name),
                Actions = DefaultActions,
                IsDefault = true,
            };
            db.SystemRoles.Add(role);
            audit.Add(new AuditEntry(AuditEvents.RoleCreated, AuditTargets.Role, role.Id, new { name = role.Name, actions = role.Actions, isDefault = true }));
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
            {
                db.ChangeTracker.Clear();
            }
        }

        var defaults = await db.SystemRoles.CountAsync(r => r.IsDefault, cancellationToken);
        if (defaults != 1)
        {
            // 기본이 없으면 같은 이름의 역할이 이미 있어 심지 못한 것이다 (DB를 직접 고치지 않았다면 생기지 않는다).
            throw new InvalidOperationException($"Expected exactly one default system role but found {defaults}. Check the system_roles table.");
        }
    }
}
