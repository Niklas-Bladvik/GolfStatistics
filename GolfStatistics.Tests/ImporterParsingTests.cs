using System.Globalization;
using Google.Apis.Sheets.v4.Data;
using Microsoft.Data.Sqlite;
using Xunit;

namespace GolfStatistics.Tests;

public sealed class ImporterParsingTests
{
    [Theory]
    [InlineData("A1", 1)]
    [InlineData("$B$2:$D$4", 9)]
    [InlineData("Sheet!AA3:AB5", 6)]
    public void GetCellCountReturnsNumberOfCells(string range, int expected)
    {
        Assert.Equal(expected, SpreadsheetRoundImporter.GetCellCount(range));
    }

    [Theory]
    [InlineData("A0")]
    [InlineData("A1:B0")]
    [InlineData("C1:A1")]
    [InlineData("A1:B2:C3")]
    [InlineData("not-a-range")]
    public void GetCellCountRejectsInvalidOrReversedRanges(string range)
    {
        Assert.Throws<FormatException>(() => SpreadsheetRoundImporter.GetCellCount(range));
    }

    [Fact]
    public void FlattenValuesPreservesBlanksAndPadsMissingCells()
    {
        IList<IList<object>> rows =
        [
            new List<object> { "1", "2" },
            new List<object> { "3" }
        ];

        var result = SpreadsheetRoundImporter.FlattenValues(rows, 5);

        Assert.Equal(new[] { "1", "2", "3", "", "" }, result);
    }

    [Fact]
    public void FormatRangeEscapesSheetNames()
    {
        Assert.Equal("'Player''s 1'!A1:B3", SpreadsheetRoundImporter.FormatRange("Player's 1", "A1:B3"));
    }

    [Fact]
    public void BuildRangesCreatesOneQuotedRangeForEachMappedFieldAndTab()
    {
        var context = new SpreadsheetRoundImporter.WorkbookContext(
            new AnnualWorkbook("spreadsheet", "Season"),
            new[]
            {
                new SpreadsheetRoundImporter.FieldRange("player", "A1", 1),
                new SpreadsheetRoundImporter.FieldRange("score", "B1:B2", 2),
                new SpreadsheetRoundImporter.FieldRange("course", "", 0)
            },
            Array.Empty<SpreadsheetRoundImporter.RoundTab>(),
            CultureInfo.InvariantCulture);
        var tabs = new[]
        {
            new SpreadsheetRoundImporter.RoundTab(1, "AB 1", "AB", 1),
            new SpreadsheetRoundImporter.RoundTab(2, "AB 2", "AB", 2)
        };

        var ranges = SpreadsheetRoundImporter.BuildRanges(context, tabs);

        Assert.Collection(
            ranges,
            range => Assert.Equal("'AB 1'!A1", range.A1Range),
            range => Assert.Equal("'AB 1'!B1:B2", range.A1Range),
            range => Assert.Equal("'AB 2'!A1", range.A1Range),
            range => Assert.Equal("'AB 2'!B1:B2", range.A1Range));
    }

    [Fact]
    public void ReadTabFieldsFlattensValuesAndReturnsEmptyForUnmappedRanges()
    {
        var context = new SpreadsheetRoundImporter.WorkbookContext(
            new AnnualWorkbook("spreadsheet"),
            new[]
            {
                new SpreadsheetRoundImporter.FieldRange("player", "A1", 1),
                new SpreadsheetRoundImporter.FieldRange("score", "B1:B3", 3),
                new SpreadsheetRoundImporter.FieldRange("course", "", 0)
            },
            Array.Empty<SpreadsheetRoundImporter.RoundTab>(),
            CultureInfo.InvariantCulture);
        var tab = new SpreadsheetRoundImporter.RoundTab(1, "AB 1", "AB", 1);
        var requested = SpreadsheetRoundImporter.BuildRanges(context, new[] { tab });
        var values = new List<ValueRange>
        {
            new() { Values = [new List<object> { "Alice" }] },
            new() { Values = [new List<object> { "3", "4" }] }
        };

        var fields = SpreadsheetRoundImporter.ReadTabFields(context, tab, requested, values);

        Assert.Equal(new[] { "Alice" }, fields["player"]);
        Assert.Equal(new[] { "3", "4", "" }, fields["score"]);
        Assert.Empty(fields["course"]);
    }

    [Theory]
    [InlineData("Hole Distance", "holedistance")]
    [InlineData("Teeshot left", "teeshotleft")]
    [InlineData("HCP", "hcp")]
    public void NormalizeFieldNameIgnoresSpacesAndPunctuation(string value, string expected)
    {
        Assert.Equal(expected, SpreadsheetRoundImporter.NormalizeFieldName(value));
    }

    [Fact]
    public void WorkbookLocaleSupportsSwedishNumbers()
    {
        var culture = SpreadsheetRoundImporter.GetWorkbookCulture("sv_SE");

        Assert.Equal("sv-SE", culture.Name);
        Assert.Equal(12.5, SpreadsheetRoundImporter.ParseDouble("12,5", "Handicap", culture));
    }

    [Fact]
    public void RoundDraftMapsRoundMetadataAndHoleRows()
    {
        var fields = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["player"] = new[] { " Alice Smith " },
            ["date"] = new[] { "2024-06-02" },
            ["handicap"] = new[] { "12,4" },
            ["course"] = new[] { "  Example Course " },
            ["tee"] = new[] { "Blue" },
            ["sloperating"] = new[] { "128" },
            ["courserating"] = new[] { "72,1" },
            ["coursepar"] = new[] { "72" },
            ["holeindex"] = new[] { "4", "3" },
            ["holedistance"] = new[] { "350,5", "410" },
            ["holepar"] = new[] { "4", "5" },
            ["strokes"] = new[] { "5", "6" },
            ["score"] = new[] { "4", "5" },
            ["points"] = new[] { "2,5", "1" },
            ["putts"] = new[] { "2", "3" },
            ["bunker"] = new[] { "No", "Yes" },
            ["penalty"] = new[] { "", "Water" },
            ["teeshotleft"] = new[] { "No", "No" },
            ["teeshotshort"] = new[] { "No", "Yes" },
            ["teeshothit"] = new[] { "Yes", "No" },
            ["teeshotlong"] = new[] { "No", "No" },
            ["teeshotright"] = new[] { "No", "No" },
            ["comments"] = new[] { "Good drive", "Penalty stroke" }
        };
        var roundTab = new SpreadsheetRoundImporter.RoundTab(7, "AS 12", "AS", 12);
        var draft = SpreadsheetRoundImporter.RoundDraft.Parse(
            new AnnualWorkbook("spreadsheet-id"),
            roundTab,
            fields,
            SpreadsheetRoundImporter.GetWorkbookCulture("sv-SE"));

        var round = draft.ToGolfRound(2);

        Assert.Equal("Alice Smith", round.Player);
        Assert.Equal(new DateOnly(2024, 6, 2), round.Date);
        Assert.Equal(2, round.DailyRoundNumber);
        Assert.Equal(2024, round.WorkbookYear);
        Assert.Equal(12.4, round.Handicap);
        Assert.Equal("Example Course", round.Course);
        Assert.Equal(2, round.Holes.Count);
        Assert.Equal(350.5, round.Holes[0].Distance);
        Assert.Equal(5, round.Holes[0].Strokes);
        Assert.Equal(4, round.Holes[0].Score);
        Assert.Equal(2.5, round.Holes[0].Points);
        Assert.Equal("Water", round.Holes[1].Penalty);
        Assert.Equal("Penalty stroke", round.Holes[1].Comments);
    }

    [Fact]
    public void OrderDraftsUsesTabNumberForSameDayRoundsAndResetsForNewDateAndPlayer()
    {
        var drafts = new[]
        {
            CreateDraft("Alice", "2024-06-02", "AS 12", 12),
            CreateDraft("Alice", "2024-06-03", "AS 1", 1),
            CreateDraft("Bob", "2024-06-02", "BOB 1", 1),
            CreateDraft("Alice", "2024-06-02", "AS 2", 2)
        };

        var ordered = SpreadsheetRoundImporter.OrderDrafts(drafts);

        Assert.Collection(
            ordered,
            item =>
            {
                Assert.Equal("AS 2", item.Draft.Tab.Title);
                Assert.Equal(1, item.DailyRoundNumber);
            },
            item =>
            {
                Assert.Equal("AS 12", item.Draft.Tab.Title);
                Assert.Equal(2, item.DailyRoundNumber);
            },
            item =>
            {
                Assert.Equal("AS 1", item.Draft.Tab.Title);
                Assert.Equal(1, item.DailyRoundNumber);
            },
            item =>
            {
                Assert.Equal("BOB 1", item.Draft.Tab.Title);
                Assert.Equal(1, item.DailyRoundNumber);
            });
    }

    [Fact]
    public void RoundDraftRejectsMissingPlayerInvalidDateAndNonNumericValues()
    {
        var tab = new SpreadsheetRoundImporter.RoundTab(7, "AS 12", "AS", 12);
        var fields = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["player"] = new[] { "" },
            ["date"] = new[] { "not a date" },
            ["holepar"] = new[] { "4" }
        };
        var workbook = new AnnualWorkbook("spreadsheet-id");

        Assert.Throws<InvalidDataException>(() =>
            SpreadsheetRoundImporter.RoundDraft.Parse(workbook, tab, fields, CultureInfo.InvariantCulture));

        fields["player"] = new[] { "Alice" };
        fields["date"] = new[] { "2024-06-02" };
        fields["coursepar"] = new[] { "72.5" };
        Assert.Throws<InvalidDataException>(() =>
            SpreadsheetRoundImporter.RoundDraft.Parse(workbook, tab, fields, CultureInfo.InvariantCulture));

        fields["coursepar"] = new[] { "72" };
        fields["holepar"] = new[] { "four" };
        var draft = SpreadsheetRoundImporter.RoundDraft.Parse(workbook, tab, fields, CultureInfo.InvariantCulture);
        Assert.Throws<InvalidDataException>(() => draft.ToGolfRound(1));
    }

    private static SpreadsheetRoundImporter.RoundDraft CreateDraft(
        string player,
        string date,
        string tabTitle,
        int tabNumber)
    {
        var fields = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
        ["player"] = new[] { player },
        ["date"] = new[] { date },
        ["holepar"] = new[] { "4" }
        };
        return SpreadsheetRoundImporter.RoundDraft.Parse(
        new AnnualWorkbook("spreadsheet"),
        new SpreadsheetRoundImporter.RoundTab(tabNumber, tabTitle, player, tabNumber),
        fields,
        CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task ImportAllRejectsMissingWorkbookListAndCredentialsBeforeAuthentication()
    {
        using var temporary = new TemporaryDatabase();
        var importer = new SpreadsheetRoundImporter(temporary.Database);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            importer.ImportAllAsync(
                Array.Empty<AnnualWorkbook>(),
                "missing.json",
                _ => { },
                CancellationToken.None));

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            importer.ImportAllAsync(
                new[] { new AnnualWorkbook("spreadsheet-id") },
                Path.Combine(temporary.DirectoryPath, "missing.json"),
                _ => { },
                CancellationToken.None));
    }

    private sealed class TemporaryDatabase : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(
            Path.GetTempPath(),
            "GolfStatistics.Tests",
            Guid.NewGuid().ToString("N"));

        public GolfStatisticsDatabase Database { get; }

        public TemporaryDatabase()
        {
            Directory.CreateDirectory(DirectoryPath);
            Database = new GolfStatisticsDatabase(Path.Combine(DirectoryPath, "test.db"));
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}
