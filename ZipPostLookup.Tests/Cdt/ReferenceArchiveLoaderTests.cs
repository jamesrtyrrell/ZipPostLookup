using Xunit;
using ZipPostLookup.CountryDataTools.Commands.Handlers;
using ZipPostLookup.CountryDataTools.Dsv;
using ZipPostLookup.CountryDataTools.Models.Enums;

namespace ZipPostLookup.Tests.Cdt;

/// <summary>
/// Tests that change the process working directory. EmbeddedCsvLoader resolves
/// <c>{cwd}/ZipPostLookup.CountryDataTools/Data</c>, so these must never run in parallel.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WorkingDirectoryCollection
{
    public const string Name = "WorkingDirectorySensitive";

    /// <summary>Runs <paramref name="action"/> with the working directory set to the repo root.</summary>
    public static T AtRepoRoot<T>(Func<T> action)
    {
        var previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(LocateRepoRoot());
        try
        {
            return action();
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
        }
    }

    /// <summary>Async form — the working directory is restored only after the task completes.</summary>
    public static async Task AtRepoRootAsync(Func<Task> action)
    {
        var previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(LocateRepoRoot());
        try
        {
            await action();
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
        }
    }

    public static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "ZipPostLookup.CountryDataTools", "Data")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repo root above the test directory.");
    }
}

/// <summary>
/// The reference archive written by <c>export --target ref</c> must load back with all of its
/// curation columns — previously every row parsed as empty (ZpCode/PlaceName headers), and once
/// parsed, coordinates, checked flags and AltNameOf were dropped and blank-timezone rows skipped.
/// </summary>
[Collection(WorkingDirectoryCollection.Name)]
public sealed class ReferenceArchiveLoaderTests
{
    [Fact]
    public void Load_US_RestoresCurationColumns()
    {
        var rows = WorkingDirectoryCollection.AtRepoRoot(() => EmbeddedCsvLoader.Load("US"));

        Assert.True(rows.Count > 60_000, $"Expected >60k rows, loaded {rows.Count}.");

        var holtsville = rows.First(r => r.Entry.ZpCode == "00501" && r.Entry.IsDefault);
        Assert.Equal("Holtsville", holtsville.Entry.PlaceName);
        Assert.Equal("40.922300", holtsville.Lat);
        Assert.Equal("-72.637100", holtsville.Lng);
        Assert.True(holtsville.TimezoneChecked);
        Assert.True(holtsville.NameChecked);
        Assert.Null(holtsville.AltNameOf);

        Assert.Contains(rows, r => r.AltNameOf is not null);
        Assert.Contains(rows, r => r.Entry.Timezone.Length == 0); // blank-timezone rows are kept
        Assert.All(rows, r => Assert.False(string.IsNullOrWhiteSpace(r.Lat)));

        // Flagged is carried by the archive; every blank-timezone row is flagged for review.
        Assert.All(rows, r => Assert.NotNull(r.Flagged));
        Assert.Equal(DataFlagReasonType.Valid, holtsville.Flagged);
        Assert.All(rows.Where(r => r.Entry.Timezone.Length == 0),
            r => Assert.NotEqual(DataFlagReasonType.Valid, r.Flagged));
    }
}

/// <summary><c>integrity cdt-db --all --output</c> naming.</summary>
public sealed class IntegrityOutputPathTests
{
    [Fact]
    public void FilePath_GetsCountrySuffixBeforeExtension()
    {
        var path = Path.Combine("reports", "integrity.md");

        Assert.Equal(Path.Combine("reports", "integrity-us.md"), CdtDbIntegrityCommand.PerCountryOutput(path, "US"));
        Assert.Equal(Path.Combine("reports", "integrity-mx.md"), CdtDbIntegrityCommand.PerCountryOutput(path, "MX"));
    }

    [Fact]
    public void Folder_And_Missing_ArePassedThrough()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Assert.Equal(folder, CdtDbIntegrityCommand.PerCountryOutput(folder, "CA"));
            Assert.Equal("out" + Path.DirectorySeparatorChar, CdtDbIntegrityCommand.PerCountryOutput("out" + Path.DirectorySeparatorChar, "CA"));
            Assert.Null(CdtDbIntegrityCommand.PerCountryOutput(null, "CA"));
        }
        finally
        {
            Directory.Delete(folder);
        }
    }
}
