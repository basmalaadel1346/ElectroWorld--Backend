using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using UsersBL.Interfaces;
using UsersBL.Services;
using UsersDA;
using UsersDA.Context;
using UsersDA.Interfaces;
using UsersDA.Repositories;

namespace UsersBL;

public static class UsersModule
{
    public static IServiceCollection AddUsersModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<UsersDbContext>(options =>
            options.UseSqlServer(configuration.GetConnectionString("DefaultConnection")));

        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IPasswordResetOtpRepository, PasswordResetOtpRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IUserService, UserService>();

        // كانت موجودة كملف بس مش متسجّلة - محتاجاها QuizAttemptService و HintService.
        services.AddScoped<Shared.Users.ILearnerProfile, LearnerProfileService>();

        // Validated when the host starts, not at the first request that reads them: an age
        // gap between the account types would otherwise ship and strand learners silently.
        services.AddOptions<UsersSettings>()
            .Bind(configuration.GetSection(UsersSettings.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<UsersSettings>, UsersSettingsValidator>());

        // The account type (Child | University Student) and the university admins —
        // both read by the Content module through these contracts.
        services.AddScoped<Shared.Users.ILearnerAccount, LearnerAccountService>();
        services.AddScoped<Shared.Users.IAdminDirectory, AdminDirectoryService>();

        // Every account-type write (first choice and admin override) and its history row
        // (migration 013), and the Platform admin's list and history views.
        services.AddScoped<AccountTypeWriter>();
        services.AddScoped<IAdminUserService, AdminUserService>();

        // Learners' own AI keys (Pro mode). The same instance is the AI routing's key store.
        // The API host registers a persisted key ring first (Program.cs). A host that does
        // not — a test, a tool — gets an in-memory one: keys saved there are unreadable after
        // a restart, which the key store reports as "no key" (the free route answers).
        services.TryAddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(
            _ => new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        services.AddScoped<UserAiKeyService>();
        services.AddScoped<Shared.Users.IUserAiKeyStore>(sp => sp.GetRequiredService<UserAiKeyService>());

        return services;
    }
}
