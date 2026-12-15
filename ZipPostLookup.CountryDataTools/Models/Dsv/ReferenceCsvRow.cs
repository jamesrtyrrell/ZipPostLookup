using ZipPostLookup.Core;
using ZipPostLookup.CountryDataTools.Models.Enums;

namespace ZipPostLookup.CountryDataTools.Models.Dsv;

/// <summary>
/// One row of a country's reference archive (<c>Data/{cc}/{cc}.csv.tar.gz</c>, written by
/// <c>export --target ref</c>) as read by <c>EmbeddedCsvLoader</c>: the library-shaped
/// <see cref="Entry"/> plus the curation columns a <see cref="CodeEntry"/> cannot hold, so
/// <c>importref</c> restores them instead of resetting them.
/// </summary>
/// <param name="Entry">Code, name, timezone, default flag and admin levels.</param>
/// <param name="Lat">Latitude, or <c>"---"</c> when absent.</param>
/// <param name="Lng">Longitude, or <c>"---"</c> when absent.</param>
/// <param name="TimezoneChecked"><c>null</c> when the archive has no such column.</param>
/// <param name="NameChecked"><c>null</c> when the archive has no such column.</param>
/// <param name="AltNameOf">Canonical place name this row is an alias of; <c>null</c> for a canonical row.</param>
/// <param name="Flagged"><c>null</c> when the archive has no such column (archives exported before 2026-12-15).</param>
internal sealed record ReferenceCsvRow(
    CodeEntry Entry,
    string Lat,
    string Lng,
    bool? TimezoneChecked,
    bool? NameChecked,
    string? AltNameOf,
    DataFlagReasonType? Flagged);
