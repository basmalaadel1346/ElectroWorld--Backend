namespace UsersBL;

// Same values as CHECK constraints in the database (Users.Users)
public static class UserRoles
{
    public const string Parent = "Parent";
    public const string Child = "Child";

    // Never chosen at registration (NormalizeRole only ever yields Parent or Child):
    // Admin is set in the database, UniversityAdmin by a Platform admin.
    public const string Admin = "Admin";
    public const string UniversityAdmin = "UniversityAdmin";
}

public static class AuthProviders
{
    public const string Email = "Email";
    public const string Google = "Google";
    public const string Guest = "Guest";
}

// Same values as CK_AccountTypeChanges_Source 
public static class AccountTypeChangeSources
{
    /// <summary>The learner's own first choice: from no type, by themselves.</summary>
    public const string SelfChoice = "SelfChoice";

    /// <summary>Support's change, made by a Platform admin, with a reason.</summary>
    public const string AdminOverride = "AdminOverride";
}
