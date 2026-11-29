namespace GolfStatistics;

internal sealed record AnnualWorkbook(string SpreadsheetId, string? Title = null);

internal sealed record GolfRound(
    string SpreadsheetId,
    int SheetId,
    string SheetName,
    int WorkbookYear,
    string Player,
    DateOnly Date,
    int DailyRoundNumber,
    double? Handicap,
    string? Course,
    string? Tee,
    double? SlopeRating,
    double? CourseRating,
    int? CoursePar,
    IReadOnlyList<GolfHole> Holes);

internal sealed record GolfHole(
    int HoleNumber,
    int? Index,
    double? Distance,
    int? Par,
    int? Strokes,
    int? Score,
    double? Points,
    int? Putts,
    string? Bunker,
    string? Penalty,
    string? TeeshotLeft,
    string? TeeshotShort,
    string? TeeshotHit,
    string? TeeshotLong,
    string? TeeshotRight,
    string? Comments);

internal sealed record StoredGolfRound(long Id, GolfRound Round);

internal sealed record RoundSummary(
    long Id,
    string Player,
    DateOnly Date,
    int DailyRoundNumber,
    string? Course,
    int WorkbookYear);

internal sealed record ChangedGolfRound(
    StoredGolfRound Existing,
    GolfRound Incoming,
    IReadOnlyList<string> Differences);

internal sealed record ImportFailure(string Workbook, string? Sheet, string Message);

internal sealed record ImportProgress(
    string Message,
    int CompletedRounds,
    int TotalRounds);

internal sealed record ImportSummary(
    int Added,
    int Unchanged,
    IReadOnlyList<ChangedGolfRound> Changed,
    IReadOnlyList<ImportFailure> Failures);
