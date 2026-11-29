using Microsoft.Data.Sqlite;
using Xunit;

namespace GolfStatistics.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "GolfStatistics.Tests",
        Guid.NewGuid().ToString("N"));
    private readonly string _databasePath;

    public DatabaseTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "test.db");
    }

    [Fact]
    public void NewDatabaseSeedsWorkbooksOnlyOnceAndPersistsChanges()
    {
        var database = new GolfStatisticsDatabase(_databasePath);
        Assert.Equal(11, database.GetWorkbooks().Count);

        database.AddWorkbook(new AnnualWorkbook("custom-spreadsheet-id", "Custom"));
        database.UpdateWorkbookTitle("custom-spreadsheet-id", "Renamed");
        database.RemoveWorkbook("custom-spreadsheet-id");
        database.AddWorkbook(new AnnualWorkbook("custom-spreadsheet-id", "Custom"));
        database.AddRound(CreateRound());

        var reopenedDatabase = new GolfStatisticsDatabase(_databasePath);

        Assert.Equal(12, reopenedDatabase.GetWorkbooks().Count);
        Assert.Contains(reopenedDatabase.GetWorkbooks(), workbook =>
            workbook.SpreadsheetId == "custom-spreadsheet-id" && workbook.Title == "Custom");
        Assert.Single(reopenedDatabase.GetRoundSummaries());
    }

    [Fact]
    public void RoundAndAllHoleFieldsRoundTripThroughDatabase()
    {
        var database = new GolfStatisticsDatabase(_databasePath);
        var expected = CreateRound();

        database.AddRound(expected);
        var summary = Assert.Single(database.GetRoundSummaries());
        var stored = database.GetRound(summary.Id);

        Assert.NotNull(stored);
        Assert.Equal(expected.Holes, stored.Round.Holes);
        Assert.True(GolfStatisticsDatabase.AreEquivalent(expected, stored.Round));
        Assert.Empty(GolfStatisticsDatabase.GetDifferences(expected, stored.Round));
    }

    [Fact]
    public void FindExistingRoundMatchesPlayerIgnoringCaseAndWhitespace()
    {
        var database = new GolfStatisticsDatabase(_databasePath);
        var original = CreateRound();
        database.AddRound(original);

        var incoming = original with
        {
            SpreadsheetId = "another-spreadsheet",
            SheetId = 999,
            SheetName = "AB 99",
            Player = "  alice   smith "
        };

        var existing = database.FindExistingRound(incoming);

        Assert.NotNull(existing);
        Assert.True(GolfStatisticsDatabase.AreEquivalent(original, existing.Round));
        Assert.Equal(original.Holes[0], existing.Round.Holes[0]);
    }

    [Fact]
    public void ReplacingChangedRoundsReplacesRoundAndItsHoles()
    {
        var database = new GolfStatisticsDatabase(_databasePath);
        var original = CreateRound();
        database.AddRound(original);
        var existing = Assert.Single(database.GetRoundSummaries());
        var stored = database.GetRound(existing.Id)!;
        var replacement = original with
        {
            Course = "New Course",
            Holes = new[] { original.Holes[0] with { Score = 5, Comments = "Updated" } }
        };

        database.ReplaceRounds(new[]
        {
            new ChangedGolfRound(
                stored,
                replacement,
                GolfStatisticsDatabase.GetDifferences(original, replacement))
        });

        var updated = Assert.Single(database.GetRoundSummaries());
        var round = database.GetRound(updated.Id)!.Round;
        Assert.Equal("New Course", round.Course);
        Assert.Equal(5, Assert.Single(round.Holes).Score);
        Assert.Equal("Updated", round.Holes[0].Comments);
    }

    [Fact]
    public void FailedReplacementRollsBackAllChanges()
    {
        var database = new GolfStatisticsDatabase(_databasePath);
        var first = CreateRound();
        var second = first with
        {
            SheetId = 43,
            SheetName = "CD 2",
            Player = "Bob"
        };
        database.AddRound(first);
        database.AddRound(second);
        var existingFirst = database.FindExistingRound(first)!;
        var replacement = first with
        {
            SheetId = 44,
            SheetName = "AB 3",
            Course = "Changed",
            Player = second.Player
        };

        Assert.Throws<SqliteException>(() => database.ReplaceRounds(new[]
        {
            new ChangedGolfRound(existingFirst, replacement, new[] { "Player changed" })
        }));

        Assert.Equal(2, database.GetRoundSummaries().Count);
        Assert.Equal("Original Course", database.GetRound(existingFirst.Id)!.Round.Course);
    }

    [Fact]
    public void RemovingWorkbookDoesNotDeleteImportedRounds()
    {
        var database = new GolfStatisticsDatabase(_databasePath);
        var round = CreateRound();
        database.AddRound(round);

        database.RemoveWorkbook(round.SpreadsheetId);

        Assert.DoesNotContain(database.GetWorkbooks(), workbook =>
            workbook.SpreadsheetId == round.SpreadsheetId);
        Assert.Single(database.GetRoundSummaries());
    }

    [Fact]
    public void DifferencesIdentifyRoundAndHoleChanges()
    {
        var original = CreateRound();
        var incoming = original with
        {
            Course = "New Course",
            Holes = new[] { original.Holes[0] with { Score = 5 }, CreateHole(2) }
        };

        var differences = GolfStatisticsDatabase.GetDifferences(original, incoming);

        Assert.Contains("Course: Original Course -> New Course", differences);
        Assert.Contains("Hole 1 score: 4 -> 5", differences);
        Assert.Contains("Hole 2: added", differences);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static GolfRound CreateRound() => new(
        "1Gk6J7C3EnG1hLkLVVJ_JMbPAJObPUfXPfNfbvb1J6Kg",
        42,
        "AB 1",
        2024,
        "Alice Smith",
        new DateOnly(2024, 6, 2),
        1,
        12.4,
        "Original Course",
        "Blue",
        128,
        72.1,
        72,
        new[] { CreateHole(1) });

    private static GolfHole CreateHole(int number) => new(
        number,
        4,
        350.5,
        4,
        5,
        4,
        2.5,
        2,
        "No",
        null,
        "No",
        "No",
        "Yes",
        "No",
        "No",
        "Fairway");
}
