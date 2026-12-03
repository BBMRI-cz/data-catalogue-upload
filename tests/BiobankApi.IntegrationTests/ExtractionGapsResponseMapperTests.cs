using BiobankApi.Application.Abstractions.Extraction;
using BiobankApi.Application.Features.Extraction;
using BiobankApi.Web.Mapping;
using Xunit;

namespace BiobankApi.IntegrationTests;

/// <summary>
/// The gaps mapper copies the gap list by hand, so a dropped or transposed field is not a compile error -
/// it is <c>GET /admin/extraction/gaps</c> quietly misreporting what an extraction file left undone.
/// </summary>
public sealed class ExtractionGapsResponseMapperTests
{
    private static readonly DateTimeOffset Finished = new(2026, 11, 29, 17, 40, 0, TimeSpan.Zero);

    [Fact]
    public void CarriesEveryFieldOfTheGapListThroughUnchanged()
    {
        // Every value distinct, so swapping any two fields fails rather than coincidentally matching.
        var response = ExtractionGapsResponseMapper.ToResponse(new GetExtractionGapsQueryResult(
            "run-1",
            Finished,
            new ExtractionReport(
                "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08",
                "mmci",
                new ExtractionGaps(
                    ["tissue_sample.biopsy", "serum_sample.taking_date"],
                    [new ExtractionEmptyColumn("patient.accession_numbers", Records: 12, Empty: 11)]))));

        Assert.Equal("run-1", response.RunId);
        Assert.Equal(Finished, response.FinishedAt);
        Assert.Equal("mmci", response.Source);
        Assert.Equal("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08", response.FileHash);
        Assert.Equal(["tissue_sample.biopsy", "serum_sample.taking_date"], response.Undecided);
        var nothing = Assert.Single(response.FoundNothing);
        Assert.Equal("patient.accession_numbers", nothing.Column);
        Assert.Equal(12, nothing.Records);
        Assert.Equal(11, nothing.Empty);
    }
}
