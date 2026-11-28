using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shared.Tutoring;
using TutoringBL;
using TutoringBL.DTOs;
using TutoringBL.Services;
using TutoringBL.Services.CircuitLab;

namespace Tutoring.Tests;

/// <summary>
/// The circuit catalogue as data: the seed the migration writes, the in-memory cache in
/// front of the table, the concept check on circuit-hints, and how a request's codes are
/// split into known and unknown.
/// </summary>
public class CircuitCatalogueTests
{
    // ------------------------------------------------------------ seed parity

    [Fact]
    public void Migration015SeedsTheBuiltInCatalogueWordForWord()
    {
        // The hard-coded list is the fallback when the table cannot be read. If the seed and
        // the fallback differed, an outage would silently change what learners are told.
        var sql = File.ReadAllText(Path.Combine(RepositoryRoot(), "db", "migrations", "015_circuit_lab_v2.sql"));

        foreach (var e in CircuitErrorCatalogue.All)
        {
            var tuple = $"(N'{Sql(e.Code)}',\\s*N'{Sql(e.ModelDescription)}',\\s*N'{Sql(e.LabelAr)}',\\s*N'{Sql(e.LabelEn)}',\\s*N'{Sql(e.Concept)}', N'{Sql(e.Severity)}')";
            Assert.Matches(new Regex(tuple), sql);
        }

        Assert.Equal(14, CircuitErrorCatalogue.All.Count);
        Assert.Equal(14, Regex.Matches(sql, @"^\s*\(N'[a-z_]+',\s*$", RegexOptions.Multiline).Count);
    }

    private static string Sql(string value) => Regex.Escape(value.Replace("'", "''"));

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "db", "migrations")))
                return dir.FullName;

        throw new InvalidOperationException("Repository root not found.");
    }

    // ------------------------------------------------------------ snapshot

    [Fact]
    public void TheVersionDependsOnContentOnly_NotOnOrder()
    {
        var forward = new CircuitCatalogueSnapshot(CircuitErrorCatalogue.All, isFallback: false);
        var backward = new CircuitCatalogueSnapshot(CircuitErrorCatalogue.All.Reverse(), isFallback: false);

        Assert.Equal(forward.Version, backward.Version);
        Assert.Equal(forward.Version, CircuitCatalogueSnapshot.Fallback().Version);
        Assert.Equal(16, forward.Version.Length);
    }

    [Fact]
    public void AnyEditChangesTheVersion()
    {
        var edited = CircuitErrorCatalogue.All
            .Select(e => e.Code == "open_circuit" ? e with { LabelAr = e.LabelAr + "!" } : e);

        Assert.NotEqual(
            CircuitCatalogueSnapshot.Fallback().Version,
            new CircuitCatalogueSnapshot(edited, isFallback: false).Version);
    }

    [Fact]
    public void ConceptsMatchLoosely_AndReturnTheCataloguesSpelling()
    {
        var snapshot = CircuitCatalogueSnapshot.Fallback();

        Assert.Equal("closed loop", snapshot.FindConcept("Closed_Loop"));
        Assert.Equal("series and parallel", snapshot.FindConcept("  SERIES   and-parallel "));
        Assert.Null(snapshot.FindConcept("my LED project"));
        Assert.Null(snapshot.FindConcept(null));
    }

    // ------------------------------------------------------------ cache

    private sealed class FakeSource : ICircuitCatalogueSource
    {
        public List<CircuitErrorDefinition> Rows { get; set; } = CircuitErrorCatalogue.All.ToList();
        public int TotalRows { get; set; } = -1;
        public bool Fail { get; set; }
        public int Reads { get; private set; }

        public Task<CircuitCatalogueLoad> LoadAsync(CancellationToken cancellationToken)
        {
            Reads++;

            if (Fail)
                throw new InvalidOperationException("database down");

            return Task.FromResult(new CircuitCatalogueLoad(Rows.ToList(), TotalRows < 0 ? Rows.Count : TotalRows));
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        public long Ticks { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
        public void Advance(TimeSpan by) => Ticks += by.Ticks;
    }

    private static CircuitCatalogueCache Cache(FakeSource source, ManualTime? time = null, int seconds = 300)
    {
        var services = new ServiceCollection();
        services.AddScoped<ICircuitCatalogueSource>(_ => source);
        var provider = services.BuildServiceProvider();

        return new CircuitCatalogueCache(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new TutoringSettings { CircuitCatalogueCacheSeconds = seconds }),
            NullLogger<CircuitCatalogueCache>.Instance,
            time ?? new ManualTime());
    }

    private static CircuitErrorDefinition NewCode(string code = "led_too_bright") =>
        new(code, "An LED is driven too hard.", "اللمبة منوّرة زيادة", "The LED is too bright.", "current limiting", CircuitErrorSeverities.High);

    [Fact]
    public async Task TheTableIsReadOnce_ThenServedFromMemory()
    {
        var source = new FakeSource();
        var cache = Cache(source);

        var first = await cache.GetAsync();
        var second = await cache.GetAsync();

        Assert.Same(first, second);
        Assert.Equal(1, source.Reads);
        Assert.False(first.IsFallback);
    }

    [Fact]
    public async Task AnAdminEditIsServedAtOnceAfterInvalidation()
    {
        var source = new FakeSource();
        var cache = Cache(source);
        var before = await cache.GetAsync();

        source.Rows.Add(NewCode());
        Assert.Null((await cache.GetAsync()).Find("led_too_bright"));   // still cached

        cache.Invalidate();
        var after = await cache.GetAsync();

        Assert.NotNull(after.Find("LED-Too-Bright"));
        Assert.NotEqual(before.Version, after.Version);
        Assert.Equal(2, source.Reads);
    }

    [Fact]
    public async Task OtherInstancesCatchUpWhenTheCachePeriodEnds()
    {
        var source = new FakeSource();
        var time = new ManualTime();
        var cache = Cache(source, time, seconds: 60);
        await cache.GetAsync();

        time.Advance(TimeSpan.FromSeconds(59));
        await cache.GetAsync();
        Assert.Equal(1, source.Reads);

        time.Advance(TimeSpan.FromSeconds(2));
        await cache.GetAsync();
        Assert.Equal(2, source.Reads);
    }

    [Fact]
    public async Task AFailedReadServesTheBuiltInCatalogue_AndRetriesSoon()
    {
        var source = new FakeSource { Fail = true };
        var time = new ManualTime();
        var cache = Cache(source, time);

        var snapshot = await cache.GetAsync();
        Assert.True(snapshot.IsFallback);
        Assert.NotNull(snapshot.Find("open_circuit"));

        source.Fail = false;
        time.Advance(TimeSpan.FromSeconds(31));   // well inside the 300 s period

        Assert.False((await cache.GetAsync()).IsFallback);
        Assert.Equal(2, source.Reads);
    }

    [Fact]
    public async Task AnEmptyTableMeansNotMigrated_SoTheBuiltInCatalogueIsServed()
    {
        var cache = Cache(new FakeSource { Rows = [] });

        var snapshot = await cache.GetAsync();

        Assert.True(snapshot.IsFallback);
        Assert.Equal(14, snapshot.Entries.Count);
    }

    [Fact]
    public async Task EverythingDeactivatedIsAnEmptyCatalogue_NotAFallback()
    {
        // Rows exist, none active: the admin's decision, honoured.
        var cache = Cache(new FakeSource { Rows = [], TotalRows = 14 });

        var snapshot = await cache.GetAsync();

        Assert.False(snapshot.IsFallback);
        Assert.Empty(snapshot.Entries);
    }

    // ------------------------------------------------------------ partition

    [Fact]
    public void RequestCodesSplitIntoKnownAndUnknown_EachOnceAndNormalized()
    {
        var snapshot = new CircuitCatalogueSnapshot(CircuitErrorCatalogue.All.Append(NewCode()), isFallback: false);

        var (known, unknown) = PracticeHelpService.Partition(
            [
                new CircuitErrorDto { Code = "Reversed-Polarity" },
                new CircuitErrorDto { Code = "LED too bright" },
                new CircuitErrorDto { Code = "reversed_polarity" },
                new CircuitErrorDto { Code = "Sparkles!!" },
                new CircuitErrorDto { Code = "sparkles" },
                new CircuitErrorDto { Code = "   " },
                null
            ],
            snapshot);

        Assert.Equal(["reversed_polarity", "led_too_bright"], known.Select(k => k.Code));
        Assert.Equal(["sparkles"], unknown);
    }

    [Fact]
    public void ADeactivatedCodeCountsAsUnknown()
    {
        var withoutSwitch = new CircuitCatalogueSnapshot(
            CircuitErrorCatalogue.All.Where(e => e.Code != "switch_open"), isFallback: false);

        var (known, unknown) = PracticeHelpService.Partition([new CircuitErrorDto { Code = "switch_open" }], withoutSwitch);

        Assert.Empty(known);
        Assert.Equal(["switch_open"], unknown);
    }

    [Fact]
    public void AtMostTwentyKnownAndTwentyUnknownAreKept()
    {
        var errors = Enumerable.Range(0, 60)
            .Select(i => new CircuitErrorDto { Code = $"made_up_{i}" })
            .Concat(CircuitErrorCatalogue.All.Select(e => new CircuitErrorDto { Code = e.Code }))
            .ToList();

        var (known, unknown) = PracticeHelpService.Partition(errors, CircuitCatalogueSnapshot.Fallback());

        Assert.Equal(20, unknown.Count);
        Assert.Equal(14, known.Count);
    }

    // ------------------------------------------------------------ client version

    [Theory]
    [InlineData("sim-2.4.1", "sim-2.4.1")]
    [InlineData("  v3.0.0+build.7 ", "v3.0.0+build.7")]
    [InlineData("<script>1.0", "script1.0")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void TheClientVersionIsReducedToSafeCharacters(string? raw, string? expected) =>
        Assert.Equal(expected, CircuitClientVersion.Normalize(raw));

    [Fact]
    public void TheClientVersionIsCappedAtFiftyCharacters() =>
        Assert.Equal(50, CircuitClientVersion.Normalize(new string('9', 80))!.Length);
}
