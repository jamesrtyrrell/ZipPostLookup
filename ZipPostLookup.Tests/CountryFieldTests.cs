using Xunit;
using ZipPostLookup.Core;
using ZipPostLookup.ZPImage;

namespace ZipPostLookup.Tests;

/// <summary>
/// CodeEntry.Country, and the US+MX collision it resolves: both countries use 5-digit codes
/// (14k+ codes exist in both datasets), so a combined registry must let callers tell them apart
/// and GetClosest must stay US-only.
/// </summary>
public sealed class CountryFieldTests
{
    // Present in both the US and MX built-in data.
    private const string SharedCode = "01010";

    // MX-only code with no US entry.
    private const string MxOnlyCode = "20000";

    private static readonly ZipPostRegistry UsMx = new(CountryCode.US, CountryCode.MX);
    private static readonly ZipPostRegistry MxOnly = new(CountryCode.MX);

    [Theory]
    [InlineData("US", TestCodes.US.ExactCode)]
    [InlineData("CA", TestCodes.CA.ExactCode)]
    [InlineData("MX", TestCodes.MX.ExactCode)]
    public void BuiltInEntries_CarryTheirCountry(string country, string code)
    {
        var cc = new CountryCode(country);

        Assert.Equal(cc, new ZipPostRegistry(cc).GetByCode(code)!.Country);
        Assert.Equal(cc, ZpImageLookup.FromBuiltIn(cc).GetByCode(code)!.Country);
    }

    [Fact]
    public void RangeEntry_CarriesCountry()
    {
        Assert.Equal(CountryCode.CA, new ZipPostRegistry(CountryCode.CA).GetByCode(TestCodes.CA.RangeProbe)!.Country);
        Assert.Equal(CountryCode.CA, ZpImageLookup.FromBuiltIn(CountryCode.CA).GetByCode(TestCodes.CA.RangeProbe)!.Country);
    }

    [Fact]
    public void CustomSourceEntry_HasNoCountry()
    {
        var entry = new CodeEntry("09001", "APO", "Europe/Berlin", true, Array.Empty<AdminLevel>());

        Assert.Null(entry.Country);
    }

    [Fact]
    public void UsMxRegistry_SharedCode_GetAllByCode_ReturnsBothCountries()
    {
        var countries = UsMx.GetAllByCode(SharedCode).Select(e => e.Country).Distinct().ToList();

        Assert.Contains((CountryCode?)CountryCode.US, countries);
        Assert.Contains((CountryCode?)CountryCode.MX, countries);
    }

    [Fact]
    public void UsMxRegistry_GetClosest_ExactSharedCode_ReturnsUsEntry()
    {
        var entry = UsMx.GetClosest(SharedCode);

        Assert.NotNull(entry);
        Assert.Equal(SharedCode, entry!.ZpCode);
        Assert.Equal(CountryCode.US, entry.Country);
    }

    [Fact]
    public void UsMxRegistry_GetClosest_MxOnlyCode_ReturnsNearestUsCode()
    {
        var entry = UsMx.GetClosest(MxOnlyCode);

        Assert.NotNull(entry);
        Assert.NotEqual(MxOnlyCode, entry!.ZpCode);
        Assert.Equal(CountryCode.US, entry.Country);
        Assert.Equal(new ZipPostRegistry(CountryCode.US).GetClosest(MxOnlyCode)!.ZpCode, entry.ZpCode);
    }

    [Fact]
    public void MxOnly_GetClosest_ReturnsNull_RegistryAndImage()
    {
        Assert.Null(MxOnly.GetClosest(MxOnlyCode));
        Assert.Null(ZpImageLookup.FromBuiltIn(CountryCode.MX).GetClosest(MxOnlyCode));
    }
}

/// <summary>CodeEntry.GetLocalTime on entries whose data has no timezone.</summary>
public sealed class GetLocalTimeTests
{
    [Theory]
    [InlineData("")]
    [InlineData("---")]
    [InlineData("   ")]
    public void MissingTimezone_ThrowsWithCodeInMessage(string timezone)
    {
        var entry = new CodeEntry("90000", "---", timezone, true, Array.Empty<AdminLevel>());

        var ex = Assert.Throws<TimeZoneNotFoundException>(() => entry.GetLocalTime());
        Assert.Contains("90000", ex.Message);
    }

    [Fact]
    public void ValidTimezone_ReturnsLocalTime()
    {
        var entry = new CodeEntry("10001", "New York", "America/New_York", true, Array.Empty<AdminLevel>());

        var local = entry.GetLocalTime();

        Assert.Equal(TimeZoneInfo.FindSystemTimeZoneById("America/New_York").GetUtcOffset(local), local.Offset);
    }
}
