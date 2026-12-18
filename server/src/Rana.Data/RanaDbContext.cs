using Microsoft.EntityFrameworkCore;
using Rana.Core.Entities;
using Rana.Core.Projects;

namespace Rana.Data;

/// <summary>
/// 테이블과 칼럼 이름은 snake_case다 (DataServiceCollectionExtensions.ConfigureProvider).
/// 필터와 체크 제약의 SQL은 SQLite와 PostgreSQL이 같은 문법으로 읽는 것만 쓴다.
/// </summary>
public sealed class RanaDbContext(DbContextOptions<RanaDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<UserSession> Sessions => Set<UserSession>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PersonalAccessToken> PersonalAccessTokens => Set<PersonalAccessToken>();
    public DbSet<SystemRole> SystemRoles => Set<SystemRole>();
    public DbSet<ProjectRole> ProjectRoles => Set<ProjectRole>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<ProjectMemberRole> ProjectMemberRoles => Set<ProjectMemberRole>();
    public DbSet<ProjectMemberTag> ProjectMemberTags => Set<ProjectMemberTag>();
    public DbSet<ProjectMemberTagAssignment> ProjectMemberTagAssignments => Set<ProjectMemberTagAssignment>();
    public DbSet<TaskItemStatus> TaskStatuses => Set<TaskItemStatus>();
    public DbSet<TaskItem> Tasks => Set<TaskItem>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<TaskTag> TaskTags => Set<TaskTag>();
    public DbSet<TaskComment> TaskComments => Set<TaskComment>();
    public DbSet<TaskHistory> TaskHistory => Set<TaskHistory>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<UserType>().HaveConversion<SnakeCaseEnumConverter<UserType>>().HaveMaxLength(16);
        configurationBuilder.Properties<TaskStatusCategory>().HaveConversion<SnakeCaseEnumConverter<TaskStatusCategory>>().HaveMaxLength(16);
        configurationBuilder.Properties<ChangeVia>().HaveConversion<SnakeCaseEnumConverter<ChangeVia>>().HaveMaxLength(16);
        configurationBuilder.Properties<ClientKind>().HaveConversion<SnakeCaseEnumConverter<ClientKind>>().HaveMaxLength(16);
        configurationBuilder.Properties<AuditActorKind>().HaveConversion<SnakeCaseEnumConverter<AuditActorKind>>().HaveMaxLength(16);
        configurationBuilder.Properties<AuditVia>().HaveConversion<SnakeCaseEnumConverter<AuditVia>>().HaveMaxLength(16);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(b =>
        {
            b.Property(x => x.Username).HasMaxLength(128);
            b.Property(x => x.NormalizedUsername).HasMaxLength(128);
            b.Property(x => x.SecurityStamp).HasMaxLength(64);
            b.Property(x => x.Email).HasMaxLength(320);
            b.Property(x => x.NormalizedEmail).HasMaxLength(320);
            b.Property(x => x.Name).HasMaxLength(256);
            b.Property(x => x.Locale).HasMaxLength(35);
            b.Property(x => x.TimeZone).HasMaxLength(64);
            b.HasIndex(x => x.NormalizedUsername).IsUnique();
            b.HasIndex(x => x.NormalizedEmail).IsUnique();
            b.HasOne<User>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UserSession>(b =>
        {
            b.Property(x => x.ClientName).HasMaxLength(128);
            b.Property(x => x.UserAgent).HasMaxLength(512);
            b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.UserId, x.RevokedAt });
        });

        modelBuilder.Entity<AuditLog>(b =>
        {
            b.Property(x => x.Event).HasMaxLength(64);
            b.Property(x => x.TargetType).HasMaxLength(32);
            b.Property(x => x.IpAddress).HasMaxLength(45);
            b.Property(x => x.UserAgent).HasMaxLength(512);
            b.Property(x => x.AggregateKey).HasMaxLength(256);
            // 사용자는 영구 삭제하지 않지만, 그 규칙이 깨져도 감사 기록이 함께 지워지지 않게 RESTRICT로 둔다.
            b.HasOne<User>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.OccurredAt);
            b.HasIndex(x => new { x.TargetType, x.TargetId });
            b.HasIndex(x => x.Event);
            b.HasIndex(x => x.AggregateKey).IsUnique().HasFilter("aggregate_key IS NOT NULL");
        });

        modelBuilder.Entity<RefreshToken>(b =>
        {
            b.HasOne<UserSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.TokenHash).HasMaxLength(128);
            b.Property(x => x.SecurityStamp).HasMaxLength(64);
            b.Property(x => x.ClientName).HasMaxLength(128);
            b.HasIndex(x => x.TokenHash).IsUnique();
            b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PersonalAccessToken>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(128);
            b.Property(x => x.TokenPrefix).HasMaxLength(32);
            b.Property(x => x.TokenHash).HasMaxLength(128);
            b.HasIndex(x => x.TokenHash).IsUnique();
            b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SystemRole>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(64);
            b.Property(x => x.NormalizedName).HasMaxLength(64);
            b.Property(x => x.Description).HasMaxLength(1024);
            b.Property(x => x.Version).IsConcurrencyToken();
            b.HasIndex(x => x.NormalizedName).IsUnique();
            // 기본 역할은 하나만. 동시에 둘을 기본으로 지정해도 하나는 실패한다.
            b.HasIndex(x => x.IsDefault).IsUnique().HasFilter("is_default");
        });

        modelBuilder.Entity<ProjectRole>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(64);
            b.Property(x => x.NormalizedName).HasMaxLength(64);
            b.Property(x => x.Description).HasMaxLength(1024);
            b.Property(x => x.Version).IsConcurrencyToken();
            b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.ProjectId, x.NormalizedName }).IsUnique();
            // 배정이 같은 프로젝트의 역할만 가리키게 하는 복합 FK의 대상
            b.HasAlternateKey(x => new { x.ProjectId, x.Id });
        });

        modelBuilder.Entity<UserRole>(b =>
        {
            b.HasKey(x => new { x.UserId, x.RoleId });
            b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<SystemRole>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Project>(b =>
        {
            b.Property(x => x.Key).HasMaxLength(32);
            b.Property(x => x.Name).HasMaxLength(256);
            b.Property(x => x.Description).HasMaxLength(1024);
            b.HasIndex(x => x.Key).IsUnique();
            b.HasOne<User>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProjectMember>(b =>
        {
            b.HasKey(x => new { x.ProjectId, x.UserId });
            b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProjectMemberRole>(b =>
        {
            b.HasKey(x => new { x.ProjectId, x.UserId, x.RoleId });
            b.HasOne<ProjectMember>().WithMany().HasForeignKey(x => new { x.ProjectId, x.UserId }).OnDelete(DeleteBehavior.Cascade);
            // 다른 프로젝트의 역할은 가리킬 수 없다 (프로젝트 id까지 함께 맞아야 한다).
            b.HasOne<ProjectRole>().WithMany()
                .HasForeignKey(x => new { x.ProjectId, x.RoleId })
                .HasPrincipalKey(r => new { r.ProjectId, r.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProjectMemberTag>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(64);
            b.Property(x => x.NormalizedName).HasMaxLength(64);
            b.Property(x => x.Color).HasMaxLength(16);
            b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.ProjectId, x.NormalizedName }).IsUnique();
            // 붙인 태그가 같은 프로젝트의 것만 가리키게 하는 복합 FK의 대상
            b.HasAlternateKey(x => new { x.ProjectId, x.Id });
        });

        modelBuilder.Entity<ProjectMemberTagAssignment>(b =>
        {
            b.HasKey(x => new { x.ProjectId, x.UserId, x.TagId });
            b.HasOne<ProjectMember>().WithMany().HasForeignKey(x => new { x.ProjectId, x.UserId }).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<ProjectMemberTag>().WithMany()
                .HasForeignKey(x => new { x.ProjectId, x.TagId })
                .HasPrincipalKey(t => new { t.ProjectId, t.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });

        // PostgreSQL의 기본 정렬은 언어 규칙을 따라 대소문자를 섞으므로, 정렬 키는 바이트 순으로 못 박는다 (SortKeys). SQLite는 원래 바이트 순이다.
        var sortKeyCollation = Database.IsNpgsql() ? "C" : null;

        modelBuilder.Entity<TaskItemStatus>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(TaskRules.NameMaxLength);
            b.Property(x => x.NormalizedName).HasMaxLength(TaskRules.NameMaxLength);
            b.Property(x => x.SortKey).HasMaxLength(SortKeys.MaxLength).UseCollation(sortKeyCollation);
            b.Property(x => x.Color).HasMaxLength(16);
            b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.ProjectId, x.NormalizedName }).IsUnique();
            // 작업이 같은 프로젝트의 상태만 가리키게 하는 복합 FK의 대상
            b.HasAlternateKey(x => new { x.ProjectId, x.Id });
            // 완료 분류는 프로젝트마다 하나만
            b.HasIndex(x => x.ProjectId).IsUnique().HasFilter("category = 'done'").HasDatabaseName("ix_task_statuses_project_id_done");
        });

        modelBuilder.Entity<TaskItem>(b =>
        {
            b.Property(x => x.SortKey).HasMaxLength(SortKeys.MaxLength).UseCollation(sortKeyCollation);
            b.Property(x => x.Title).HasMaxLength(TaskRules.TitleMaxLength);
            b.Property(x => x.Content).HasMaxLength(TaskRules.ContentMaxLength);
            b.Property(x => x.Version).IsConcurrencyToken();
            b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            // 2026-12-15 RESTRICT를 NO ACTION으로 바꿈. 프로젝트를 영구 삭제하면 상태와 작업이 함께 cascade로 지워지는데,
            // RESTRICT는 행마다 바로 확인해 지우는 순서에 따라 실패한다. NO ACTION은 문장이 끝날 때 확인한다.
            // 작업이 남은 상태는 지울 수 없다 (먼저 다른 상태로 옮긴다)
            b.HasOne<TaskItemStatus>().WithMany()
                .HasForeignKey(x => new { x.ProjectId, x.StatusId })
                .HasPrincipalKey(s => new { s.ProjectId, s.Id })
                .OnDelete(DeleteBehavior.NoAction);
            // 담당자는 그 프로젝트의 구성원만 된다. 구성원을 빼기 전에 담당을 비운다 (ProjectMemberService.RemoveAsync)
            b.HasOne<ProjectMember>().WithMany().HasForeignKey(x => new { x.ProjectId, x.AssigneeId }).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<User>().WithMany().HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Restrict);
            // 붙인 태그가 같은 프로젝트의 작업만 가리키게 하는 복합 FK의 대상
            b.HasAlternateKey(x => new { x.ProjectId, x.Id });
            b.HasIndex(x => new { x.ProjectId, x.Number }).IsUnique();
            b.HasIndex(x => new { x.ProjectId, x.StatusId, x.SortKey });
        });

        modelBuilder.Entity<Tag>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(TaskRules.NameMaxLength);
            b.Property(x => x.NormalizedName).HasMaxLength(TaskRules.NameMaxLength);
            b.Property(x => x.Color).HasMaxLength(16);
            b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.ProjectId, x.NormalizedName }).IsUnique();
            b.HasAlternateKey(x => new { x.ProjectId, x.Id });
        });

        modelBuilder.Entity<TaskTag>(b =>
        {
            b.HasKey(x => new { x.TaskId, x.TagId });
            b.HasOne<TaskItem>().WithMany()
                .HasForeignKey(x => new { x.ProjectId, x.TaskId })
                .HasPrincipalKey(t => new { t.ProjectId, t.Id })
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Tag>().WithMany()
                .HasForeignKey(x => new { x.ProjectId, x.TagId })
                .HasPrincipalKey(t => new { t.ProjectId, t.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TaskComment>(b =>
        {
            b.HasOne<TaskItem>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
            // 2026-12-15 RESTRICT를 NO ACTION으로 바꿈 (TaskItem.StatusId와 같은 까닭. 작업을 지우면 답글과 원글이 함께 지워진다).
            b.HasOne<TaskComment>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<User>().WithMany().HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TaskId, x.CreatedAt });
        });

        modelBuilder.Entity<TaskHistory>(b =>
        {
            b.Property(x => x.Field).HasMaxLength(64);
            b.Property(x => x.Cause).HasMaxLength(32);
            b.HasOne<TaskItem>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<User>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TaskId, x.ChangedAt });
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        Stamp();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        Stamp();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    // 2026-12-16 먼저 정한 작성 시각은 덮어쓰지 않음.
    /// <summary>
    /// 작성·수정 시각을 채우고, 버전이 있는 엔티티는 수정할 때마다 버전을 올린다.
    /// 작성 시각을 먼저 정해 두었으면 그대로 쓴다 (완료 상태로 만든 작업의 완료 시각이 작성 시각보다 이르지 않게, TaskService.CreateAsync).
    /// </summary>
    private void Stamp()
    {
        var now = DateTime.UtcNow;
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.Entity is ITimestamped timestamped)
            {
                if (entry.State == EntityState.Added)
                {
                    timestamped.CreatedAt = timestamped.CreatedAt == default ? now : timestamped.CreatedAt;
                    timestamped.UpdatedAt = timestamped.CreatedAt;
                }
                else if (entry.State == EntityState.Modified)
                {
                    timestamped.UpdatedAt = now;
                }
            }

            if (entry.Entity is IVersioned versioned && entry.State == EntityState.Modified)
            {
                versioned.Version++;
            }
        }
    }
}
