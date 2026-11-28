using Microsoft.EntityFrameworkCore;
using UsersDA.Entities;

namespace UsersDA.Context;

public partial class UsersDbContext
{
    public virtual DbSet<UserAiKey> UserAiKeys { get; set; } = null!;

    public virtual DbSet<UserAiTaskRoute> UserAiTaskRoutes { get; set; } = null!;
}
