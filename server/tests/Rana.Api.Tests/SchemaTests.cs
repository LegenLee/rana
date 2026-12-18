using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Rana.Core.Entities;
using Rana.Data;

namespace Rana.Api.Tests;

/// <summary>SQLite 마이그레이션을 실제로 적용한 메모리 DB에서 스키마 규칙을 확인한다.</summary>
public sealed class SchemaTests : IDisposable
{
    private readonly string _connectionString = $"Data Source=file:schema-{Guid.NewGuid():N}?mode=memory&cache=shared";
    private readonly SqliteConnection _keepAlive;

    public SchemaTests()
    {
        // 공유 메모리 DB는 연결이 하나라도 열려 있는 동안만 살아 있다.
        _keepAlive = new SqliteConnection(_connectionString);
        _keepAlive.Open();
        using var db = CreateContext();
        db.Database.Migrate();
    }

    public void Dispose() => _keepAlive.Dispose();

    private RanaDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<RanaDbContext>();
        DataServiceCollectionExtensions.ConfigureProvider(options, "sqlite", _connectionString);
        return new RanaDbContext(options.Options);
    }

    private (User Owner, Project Project, TaskItemStatus Todo) Seed(RanaDbContext db)
    {
        var owner = new User { Username = "Owner", NormalizedUsername = "owner" };
        var project = new Project { Key = "RANA", Name = "라나", OwnerId = owner.Id };
        var todo = new TaskItemStatus { ProjectId = project.Id, Name = "시작 전", NormalizedName = "시작 전", Category = TaskStatusCategory.Todo, SortKey = "a0" };
        db.AddRange(owner, project, todo);
        db.SaveChanges();
        return (owner, project, todo);
    }

    [Fact]
    public void Tables_use_snake_case_names()
    {
        using var db = CreateContext();
        var tables = db.Database
            .SqlQueryRaw<string>("SELECT name AS \"Value\" FROM sqlite_master WHERE type = 'table'")
            .ToList();

        Assert.Contains("users", tables);
        Assert.Contains("task_statuses", tables);
        Assert.Contains("project_member_roles", tables);
    }

    [Fact]
    public void Only_one_done_status_per_project()
    {
        using var db = CreateContext();
        var (_, project, _) = Seed(db);
        db.Add(new TaskItemStatus { ProjectId = project.Id, Name = "완료", NormalizedName = "완료", Category = TaskStatusCategory.Done, SortKey = "a2" });
        db.SaveChanges();

        db.Add(new TaskItemStatus { ProjectId = project.Id, Name = "배포 완료", NormalizedName = "배포 완료", Category = TaskStatusCategory.Done, SortKey = "a3" });

        Assert.Throws<DbUpdateException>(() => db.SaveChanges());
    }

    [Fact]
    public void Enums_are_stored_as_snake_case_text()
    {
        using var db = CreateContext();
        var (_, project, _) = Seed(db);
        db.Add(new TaskItemStatus { ProjectId = project.Id, Name = "작업 중", NormalizedName = "작업 중", Category = TaskStatusCategory.InProgress, SortKey = "a1" });
        db.SaveChanges();

        var stored = db.Database
            .SqlQueryRaw<string>("SELECT category AS \"Value\" FROM task_statuses WHERE name = '작업 중'")
            .Single();

        Assert.Equal("in_progress", stored);
    }

    [Fact]
    public void Concurrent_task_edits_conflict()
    {
        Guid taskId;
        using (var db = CreateContext())
        {
            var (owner, project, todo) = Seed(db);
            var task = new TaskItem { ProjectId = project.Id, Number = 1, StatusId = todo.Id, SortKey = "a0", Title = "로그인 화면", AuthorId = owner.Id };
            db.Add(task);
            db.SaveChanges();
            taskId = task.Id;
        }

        using var first = CreateContext();
        using var second = CreateContext();
        var a = first.Tasks.Single(t => t.Id == taskId);
        var b = second.Tasks.Single(t => t.Id == taskId);

        a.Title = "사람이 고친 제목";
        first.SaveChanges();
        Assert.Equal(1, a.Version);

        b.Title = "LLM이 고친 제목";
        Assert.Throws<DbUpdateConcurrencyException>(() => second.SaveChanges());
    }

    [Fact]
    public void Times_come_back_as_utc()
    {
        using (var db = CreateContext())
        {
            Seed(db);
        }

        using var read = CreateContext();
        var user = read.Users.Single();

        Assert.Equal(DateTimeKind.Utc, user.CreatedAt.Kind);
    }
}
