using Microsoft.EntityFrameworkCore;

namespace Rana.Data;

public sealed class RanaDbContext(DbContextOptions<RanaDbContext> options) : DbContext(options)
{
}
