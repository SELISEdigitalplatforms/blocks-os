using DataGateway.DomainService.Services;
using FluentAssertions;

namespace DataGateway.DomainService.Tests.Services;

/// <summary>
/// The compare JSON size budget (#132 §6.3, C2-C5): per side at most 1 MiB, included sides of a preview at most 5 MiB,
/// caps inclusive, rows in file order, a row that does not fit is left out whole and later rows are still considered.
/// </summary>
public class SchemaImportCompareJsonTests
{
    private static (bool[] Included, SchemaImportCompareJsonSummary Summary) Plan(params (long Current, long Incoming)[] sizes) =>
        SchemaImportCompareJson.Plan(sizes);

    [Fact]
    public void Caps_AreOneMebibytePerSide_AndTheImportFileLimitInTotal()
    {
        SchemaImportCompareJson.SideMaxBytes.Should().Be(1_048_576);
        SchemaImportCompareJson.TotalMaxBytes.Should().Be(5_242_880).And.Be(SchemaImportFileReader.MaxFileBytes);
    }

    [Fact]
    public void Example1_IncludesACDAndF_OmitsBAndE()
    {
        var (included, summary) = Plan(
            (400_000, 400_000),     // A
            (1_048_577, 10),        // B: one side over the cap, uses nothing
            (1_000_000, 1_000_000), // C
            (1_048_576, 1_000_000), // D: an exact 1 MiB side fits
            (300_000, 200_000),     // E: 5,348,576 > 5,242,880
            (200_000, 194_304));    // F: exactly 5,242,880

        included.Should().Equal(true, false, true, true, false, true);
        summary.Should().Be(new SchemaImportCompareJsonSummary(4, 2, 5_242_880));
    }

    [Theory]
    [InlineData(1_048_577, 1)]
    [InlineData(1, 1_048_577)]
    public void ASideOverTheCap_WithATinyPartner_IsOmitted_AndUsesNoBudget_C2(long current, long incoming)
    {
        var (included, summary) = Plan((current, incoming), (5, 5));

        included.Should().Equal(false, true);
        summary.Should().Be(new SchemaImportCompareJsonSummary(1, 1, 10));
    }

    [Fact]
    public void ExactlyOneMebibytePerSide_IsIncluded_C3()
    {
        var (included, summary) = Plan((1_048_576, 1_048_576));

        included.Should().Equal(true);
        summary.UsedBytes.Should().Be(2_097_152);
    }

    [Fact]
    public void ExactlyTheTotal_IsIncluded_AndOneMoreByteIsNot_C4_C5()
    {
        Plan((1_048_576, 1_048_576), (1_048_576, 1_048_576), (1_048_576, 0)).Included.Should().Equal(true, true, true);
        var (included, summary) = Plan((1_048_576, 1_048_576), (1_048_576, 1_048_576), (1_048_576, 1), (0, 0));

        included.Should().Equal(true, true, false, true);
        summary.Should().Be(new SchemaImportCompareJsonSummary(3, 1, 4_194_304));
    }

    [Fact]
    public void ARowThatDoesNotFit_IsLeftOutWhole_NeverOneSide_AndTheTotalIsNeverExceeded_C5()
    {
        var sizes = Enumerable.Range(0, 40).Select(i => ((long)(i * 37_123 % 1_048_577), (long)(i * 91_237 % 1_048_577))).ToArray();
        var (included, summary) = SchemaImportCompareJson.Plan(sizes);

        var used = sizes.Where((_, i) => included[i]).Sum(s => s.Item1 + s.Item2);
        used.Should().Be(summary.UsedBytes).And.BeLessThanOrEqualTo(SchemaImportCompareJson.TotalMaxBytes);
        summary.Included.Should().Be(included.Count(i => i));
        summary.Omitted.Should().Be(sizes.Length - summary.Included);
        summary.Omitted.Should().BePositive("the sizes are well over the total");
    }

    [Fact]
    public void NoRows_UseNothing()
    {
        var (included, summary) = Plan();

        included.Should().BeEmpty();
        summary.Should().Be(default(SchemaImportCompareJsonSummary));
    }
}
