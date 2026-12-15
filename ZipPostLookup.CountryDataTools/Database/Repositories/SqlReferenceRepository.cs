using Dapper;
using Microsoft.Data.SqlClient;
using Z.Dapper.Plus;
using ZipPostLookup.Core;
using ZipPostLookup.CountryDataTools.Database.Sql;
using ZipPostLookup.CountryDataTools.Database.WorkDb;
using ZipPostLookup.CountryDataTools.Dsv;
using ZipPostLookup.CountryDataTools.Models.Dbo;

namespace ZipPostLookup.CountryDataTools.Database.Repositories;

/// <summary>
/// SQL Server implementation of <see cref="IReferenceRepository"/>.
///
/// Loads the embedded ZipPostLookup CSV data into <c>data.reference</c> once,
/// then serves lookups from the DB so the rest of the pipeline can query the
/// reference data with SQL rather than loading it into memory on every run.
///
/// Admin-level upserts use Dapper.Contrib against <see cref="DataAdminLevel"/>.
/// The bulk reference insert uses a TVP + MERGE (Dapper.Contrib cannot handle
/// TVP batch inserts, so raw ADO.NET is retained for that path only).
/// </summary>
public sealed class SqlReferenceRepository : IReferenceRepository
{
    private readonly IWorkDbConnectionFactory _factory;

    public SqlReferenceRepository(IWorkDbConnectionFactory factory)
        => _factory = factory;

    /// <inheritdoc/>
    public async Task<bool> HasDataAsync(string countryCode)
    {
        using var conn = _factory.CreateConnection();
        var count = await conn.ExecuteScalarAsync<int>(
            CommonQueries.HasReferenceData,
            new { CountryId = countryCode.ToUpperInvariant() });
        return count > 0;
    }

    /// <inheritdoc/>
    public async Task LoadFromEmbeddedCsvAsync(string countryCode)
    {
        await using var conn = (SqlConnection)_factory.CreateConnection();
        var rows = await BuildReferenceRowsAsync(conn, countryCode);

        RunBulkLoad(countryCode, () =>
            conn.BulkMerge(rows).AlsoBulkMerge(dataRef => dataRef.AdminReferenceList));
    }

    /// <inheritdoc/>
    public async Task ReplaceFromEmbeddedCsvAsync(string countryCode)
    {
        var countryId = countryCode.ToUpperInvariant();

        await using var conn = (SqlConnection)_factory.CreateConnection();

        // Build (and fully validate) the new rows before touching the table, so a bad CSV
        // never gets as far as the delete.
        var rows = await BuildReferenceRowsAsync(conn, countryCode);

        await using var tx = conn.BeginTransaction();
        try
        {
            await conn.ExecuteAsync(
                CommonQueries.RevokeAllGoldCodesForCountryIfPresent, new { CountryId = countryId }, tx);
            await conn.ExecuteAsync(
                CommonQueries.DeleteReferenceData, new { CountryId = countryId }, tx);
            await conn.ExecuteAsync(
                CommonQueries.ResetCountryCodeCount, new { CountryId = countryId }, tx);

            RunBulkLoad(countryCode, () =>
                tx.BulkMerge(rows).AlsoBulkMerge(dataRef => dataRef.AdminReferenceList));

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    /// <summary>
    /// Converts the embedded CSV into <see cref="DataReference"/> rows. Throws if the CSV is
    /// missing or if any row cannot be converted — a partial reference set is never loaded.
    /// </summary>
    private static async Task<List<DataReference>> BuildReferenceRowsAsync(
        SqlConnection conn, string countryCode)
    {
        // CountryDataTools is the source of truth — read from its own embedded CSV,
        // not from the ZipPostLookup consumer library.
        var entries = EmbeddedCsvLoader.Load(countryCode);

        if (entries.Count == 0)
        {
            throw new InvalidOperationException(
                $"No embedded CSV data found for country '{countryCode}'. " +
                $"Ensure Data/{countryCode.ToLower()}/{countryCode.ToLower()}.csv " +
                $"is marked as EmbeddedResource in the CountryDataTools .csproj.");
        }

        var countryInfo = CountryInfoRegistry.TryGet(countryCode);
        var isCurated = countryInfo?.DataCurated ?? false;

        // Resolve admin level PKs so DataReference can store correct FKs into
        // data.reference_admins (AdminLevelId references data.admin_levels PK).
        var adminLevelRows = await SqlMapper.QueryAsync<(int LevelNumber, int AdminLevelId)>(
            conn,
            CommonQueries.GetAdminLevels,
            new { CountryId = countryCode.ToUpperInvariant() });

        var adminLevelIds = adminLevelRows.ToDictionary(r => r.LevelNumber, r => r.AdminLevelId);

        Console.WriteLine($"Loading {entries.Count} entries for country '{countryCode}'...");
        Console.WriteLine($"  Is curated    : {isCurated}");
        Console.WriteLine($"  Admin levels  : {adminLevelIds.Count} found in data.admin_levels");

        var rows = new List<DataReference>(entries.Count);
        var failures = new List<string>();

        foreach (var csvRow in entries)
        {
            try
            {
                var row = new DataReference(countryCode, csvRow.Entry, isCurated, adminLevelIds)
                {
                    // Restore the curation state the reference archive carries instead of
                    // resetting it: without coordinates no code re-qualifies for gold, and
                    // without AltNameOf every alias row comes back as an ordinary place name.
                    Lat       = csvRow.Lat,
                    Lng       = csvRow.Lng,
                    AltNameOf = csvRow.AltNameOf,
                };
                row.TimezoneChecked = csvRow.TimezoneChecked ?? row.TimezoneChecked;
                row.NameChecked     = csvRow.NameChecked ?? row.NameChecked;
                row.Flagged         = csvRow.Flagged ?? row.Flagged;
                rows.Add(row);
            }
            catch (Exception ex)
            {
                failures.Add($"{csvRow.Entry.ZpCode}: {ex.Message}");
            }
        }

        if (failures.Count > 0)
        {
            const int maxShown = 10;
            foreach (var failure in failures.Take(maxShown))
            {
                Console.WriteLine($"  Error processing entry {failure}");
            }

            if (failures.Count > maxShown)
            {
                Console.WriteLine($"  … and {failures.Count - maxShown:N0} more.");
            }

            throw new InvalidOperationException(
                $"{failures.Count:N0} of {entries.Count:N0} CSV entries for '{countryCode}' could not be " +
                "converted; nothing was loaded. Fix the source CSV and re-run.");
        }

        // Enforce the lat/lng pairing rule: a row may never persist one coordinate
        // without the other (both are blanked to "---" if the pair is incomplete).
        foreach (var row in rows)
        {
            row.NormalizeCoordinatePair();
        }

        return rows;
    }

    private static void RunBulkLoad(string countryCode, Action bulkLoad)
    {
        try
        {
            bulkLoad();
        }
        catch (SqlException sqlEx)
        {
            var errorDetails = string.Join(" | ", sqlEx.Errors
                .Cast<SqlError>()
                .Select(e => $"[{e.Number}] Severity {e.Class} State {e.State}: {e.Message}" +
                             $" (Proc: {e.Procedure}, Line: {e.LineNumber})"));

            Console.WriteLine($"Failed to load CSV data for {countryCode}. SQL error: {errorDetails}");
            throw;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to load CSV data for {countryCode}. Error: {ex.Message}");
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<int> GetCountAsync(string countryCode)
    {
        using var conn = _factory.CreateConnection();
        return await conn.ExecuteScalarAsync<int>(
            CommonQueries.HasReferenceData,
            new { CountryId = countryCode.ToUpperInvariant() });
    }

    /// <inheritdoc/>
    public async Task DeleteAllAsync(string countryCode)
    {
        await using var conn = (SqlConnection)_factory.CreateConnection();
        await using var tx = conn.BeginTransaction();
        try
        {
            await conn.ExecuteAsync(
                CommonQueries.DeleteReferenceData,
                new { CountryId = countryCode.ToUpperInvariant() }, tx);

            await conn.ExecuteAsync(
                CommonQueries.ResetCountryCodeCount,
                new { CountryId = countryCode.ToUpperInvariant() }, tx);

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }
}