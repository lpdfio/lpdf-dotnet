using System.Text.Json;
using Xunit;

namespace Lpdf.Tests;

/// <summary>
/// What the engine makes of a license key. A key that comes back licensed is signed with the key this build trusts,
/// which a test has no way to make: the engine's answers here are the ones every build gives, and the paid key's report
/// is read as the engine writes it.
/// </summary>
public class LicenseCheckTests
{
    [Fact]
    public void Without_a_key_the_engine_is_not_licensed()
    {
        using var engine = L.Engine();

        var check = engine.CheckLicenseKey();

        Assert.Equal(new LicenseCheck { Status = "no_key" }, check);
        Assert.False(check.IsLicensed);
    }

    [Fact]
    public void A_key_that_is_not_a_token_is_malformed()
    {
        using var engine = L.Engine();

        Assert.Equal("malformed", engine.CheckLicenseKey("not-a-key").Status);
    }

    [Fact]
    public void A_paid_key_on_a_later_release_reports_the_end_of_its_term()
    {
        const string report = """
            {"status":"released_after_term","product":"lpdf","tier":"professional",
             "covers":"2027-03-04T00:00:00Z","license":"L-7K3M9Q","key":3}
            """;

        var check = JsonSerializer.Deserialize<LicenseCheck>(report)!;

        Assert.Equal("released_after_term", check.Status);
        Assert.Equal("2027-03-04T00:00:00Z", check.Covers);
        Assert.Null(check.Expires);
        Assert.Equal("L-7K3M9Q", check.License);
        Assert.False(check.IsLicensed);
    }
}
