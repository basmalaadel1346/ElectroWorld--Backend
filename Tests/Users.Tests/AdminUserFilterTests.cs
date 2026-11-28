using UsersBL.DTOs;
using UsersBL.Services;

namespace Users.Tests;

/// <summary>
/// GET /api/admin/users — reading the query. A value that is not a value is refused (an
/// admin who typed "student" should be told, not shown an empty page); paging out of
/// range is clamped, like every other paged endpoint here.
/// </summary>
public class AdminUserFilterTests
{
    private static AdminUserFilter Parse(AdminUserQuery query)
    {
        var result = AdminUserFilter.From(query);
        Assert.True(result.IsSuccess, result.Error);
        return result.Value!;
    }

    private static string Refused(AdminUserQuery query)
    {
        var result = AdminUserFilter.From(query);
        Assert.False(result.IsSuccess);
        return result.Error!;
    }

    [Fact]
    public void NoQuery_MeansEveryAccount_FirstPageOf20()
    {
        var filter = AdminUserFilter.From(null).Value!;

        Assert.Null(filter.AccountType);
        Assert.False(filter.WithoutAccountType);
        Assert.Null(filter.Role);
        Assert.Null(filter.Search);
        Assert.Null(filter.IsActive);
        Assert.Equal(1, filter.Page);
        Assert.Equal(20, filter.PageSize);
    }

    [Theory]
    [InlineData("Child", "Child")]
    [InlineData("child", "Child")]
    [InlineData("UNIVERSITYSTUDENT", "UniversityStudent")]
    [InlineData(" UniversityStudent ", "UniversityStudent")]
    public void TheAccountType_IsReadCaseInsensitively(string sent, string expected)
    {
        var filter = Parse(new AdminUserQuery { AccountType = sent });

        Assert.Equal(expected, filter.AccountType);
        Assert.False(filter.WithoutAccountType);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("NONE")]
    [InlineData(" None ")]
    public void None_AsksForAccountsWithoutAType(string sent)
    {
        var filter = Parse(new AdminUserQuery { AccountType = sent });

        Assert.True(filter.WithoutAccountType);
        Assert.Null(filter.AccountType);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankAccountType_IsNoFilter(string sent)
    {
        var filter = Parse(new AdminUserQuery { AccountType = sent });

        Assert.Null(filter.AccountType);
        Assert.False(filter.WithoutAccountType);
    }

    [Theory]
    [InlineData("student")]
    [InlineData("Kid")]
    [InlineData("null")]
    public void AnUnknownAccountType_IsRefused_WithTheAllowedValues(string sent) =>
        Assert.Contains("Child | UniversityStudent | none", Refused(new AdminUserQuery { AccountType = sent }));

    [Theory]
    [InlineData("parent", "Parent")]
    [InlineData("CHILD", "Child")]
    [InlineData("admin", "Admin")]
    [InlineData("universityadmin", "UniversityAdmin")]
    public void TheRole_IsReadCaseInsensitively(string sent, string expected) =>
        Assert.Equal(expected, Parse(new AdminUserQuery { Role = sent }).Role);

    [Theory]
    [InlineData("teacher")]
    [InlineData("Admins")]
    public void AnUnknownRole_IsRefused(string sent) =>
        Assert.Contains("Parent | Child | Admin | UniversityAdmin", Refused(new AdminUserQuery { Role = sent }));

    [Fact]
    public void TheSearch_IsTrimmed_AndABlankOneIsNoFilter()
    {
        Assert.Equal("sara", Parse(new AdminUserQuery { Search = "  sara  " }).Search);
        Assert.Null(Parse(new AdminUserQuery { Search = "   " }).Search);
    }

    [Fact]
    public void TheSearch_IsCappedAt100Characters()
    {
        Assert.Equal(100, Parse(new AdminUserQuery { Search = new string('a', 100) }).Search!.Length);
        Refused(new AdminUserQuery { Search = new string('a', 101) });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IsActive_PassesThrough(bool isActive) =>
        Assert.Equal(isActive, Parse(new AdminUserQuery { IsActive = isActive }).IsActive);

    [Theory]
    [InlineData(1, 20, 1, 20)]
    [InlineData(0, 20, 1, 20)]
    [InlineData(-5, 20, 1, 20)]
    [InlineData(3, 0, 3, 1)]
    [InlineData(3, -1, 3, 1)]
    [InlineData(2, 100, 2, 100)]
    [InlineData(2, 101, 2, 100)]
    [InlineData(2, 5000, 2, 100)]
    public void Paging_IsClampedNotRefused(int page, int pageSize, int expectedPage, int expectedPageSize)
    {
        var filter = Parse(new AdminUserQuery { Page = page, PageSize = pageSize });

        Assert.Equal(expectedPage, filter.Page);
        Assert.Equal(expectedPageSize, filter.PageSize);
    }

    [Fact]
    public void FiltersCombine()
    {
        var filter = Parse(new AdminUserQuery
        {
            AccountType = "none", Role = "child", Search = "@school.test", IsActive = true, Page = 2, PageSize = 50
        });

        Assert.True(filter.WithoutAccountType);
        Assert.Equal("Child", filter.Role);
        Assert.Equal("@school.test", filter.Search);
        Assert.True(filter.IsActive);
        Assert.Equal(2, filter.Page);
        Assert.Equal(50, filter.PageSize);
    }
}
