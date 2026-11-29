using System.Globalization;
using System.Text.RegularExpressions;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Services;
using Google.Apis.Sheets.v4;
using Google.Apis.Sheets.v4.Data;
using Google.Apis.Util.Store;

namespace GolfStatistics;

internal sealed class SpreadsheetRoundImporter
{
    private const string ApplicationName = "GolfStatistics";
    private static readonly Regex RoundTabPattern = new(@"^(?<player>\p{L}{1,10})\s+(?<number>\d+)$", RegexOptions.Compiled);
    private static readonly Regex CellPattern = new(@"^\$?(?<column>[A-Z]+)\$?(?<row>\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly IReadOnlyDictionary<string, string> FieldNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["player"] = "player",
            ["date"] = "date",
            ["hcp"] = "handicap",
            ["handicap"] = "handicap",
            ["course"] = "course",
            ["tee"] = "tee",
            ["sloperating"] = "sloperating",
            ["courserating"] = "courserating",
            ["coursepar"] = "coursepar",
            ["holeindex"] = "holeindex",
            ["holedistance"] = "holedistance",
            ["holepar"] = "holepar",
            ["strokes"] = "strokes",
            ["score"] = "score",
            ["points"] = "points",
            ["putts"] = "putts",
            ["bunker"] = "bunker",
            ["penalty"] = "penalty",
            ["teeshotleft"] = "teeshotleft",
            ["teeshotshort"] = "teeshotshort",
            ["teeshothit"] = "teeshothit",
            ["teeshotlong"] = "teeshotlong",
            ["teeshotright"] = "teeshotright",
            ["comments"] = "comments"
        };

    private readonly string _localDataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ApplicationName);

    private readonly GolfStatisticsDatabase _database;
    private string ClientSecretsPathFile => Path.Combine(_localDataDirectory, "oauth-client-secrets-path.txt");

    public SpreadsheetRoundImporter(GolfStatisticsDatabase database)
    {
        _database = database;
    }

    public string? GetClientSecretsPath()
    {
        var environmentPath = Environment.GetEnvironmentVariable("GOOGLE_OAUTH_CLIENT_SECRETS");
        if (!string.IsNullOrWhiteSpace(environmentPath) && File.Exists(environmentPath))
        {
            return environmentPath;
        }

        if (!File.Exists(ClientSecretsPathFile))
        {
            return null;
        }

        var savedPath = File.ReadAllText(ClientSecretsPathFile).Trim();
        return File.Exists(savedPath) ? savedPath : null;
    }

    public void SaveClientSecretsPath(string path)
    {
        Directory.CreateDirectory(_localDataDirectory);
        File.WriteAllText(ClientSecretsPathFile, path);
    }

    public async Task<ImportSummary> ImportAllAsync(
        IReadOnlyList<AnnualWorkbook> workbooks,
        string clientSecretsPath,
        Action<ImportProgress> reportProgress,
        CancellationToken cancellationToken)
    {
        if (workbooks.Count == 0)
        {
            throw new InvalidOperationException("Add at least one annual Google Sheets workbook before importing.");
        }

        if (!File.Exists(clientSecretsPath))
        {
            throw new FileNotFoundException(
                "The selected Google OAuth client-secrets file could not be found.",
                clientSecretsPath);
        }

        SaveClientSecretsPath(clientSecretsPath);
        using var sheetsService = await CreateSheetsServiceAsync(clientSecretsPath, cancellationToken);
        var contexts = new List<WorkbookContext>();
        var failures = new List<ImportFailure>();

        foreach (var workbook in workbooks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            reportProgress(new ImportProgress($"Reading workbook {GetWorkbookLabel(workbook)}...", 0, 0));
            try
            {
                var context = await LoadWorkbookContextAsync(sheetsService, workbook, cancellationToken);
                if (!string.IsNullOrWhiteSpace(context.Workbook.Title))
                {
                    _database.UpdateWorkbookTitle(workbook.SpreadsheetId, context.Workbook.Title);
                }

                contexts.Add(context);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add(new ImportFailure(GetWorkbookLabel(workbook), null, exception.Message));
            }
        }

        var totalRounds = contexts.Sum(context => context.RoundTabs.Count);
        if (totalRounds == 0)
        {
            return new ImportSummary(0, 0, [], failures);
        }

        var completedRounds = 0;
        var added = 0;
        var unchanged = 0;
        var changed = new List<ChangedGolfRound>();
        foreach (var context in contexts)
        {
            var drafts = new List<RoundDraft>();
            var workbookFailures = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tabChunk in context.RoundTabs.Chunk(8))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await ReadChunkAsync(
                        sheetsService,
                        context,
                        tabChunk,
                        drafts,
                        failures,
                        workbookFailures,
                        cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    foreach (var tab in tabChunk)
                    {
                        workbookFailures.Add(NormalizePlayer(tab.Player));
                        failures.Add(new ImportFailure(
                            GetWorkbookLabel(context.Workbook),
                            tab.Title,
                            exception.Message));
                    }
                }

                completedRounds += tabChunk.Length;
                reportProgress(new ImportProgress(
                    $"Fetched {completedRounds} of {totalRounds} round tabs...",
                    completedRounds,
                    totalRounds));
            }

            foreach (var skippedDraft in drafts.Where(draft =>
                workbookFailures.Contains(NormalizePlayer(draft.Tab.Player))))
            {
                failures.Add(new ImportFailure(
                    GetWorkbookLabel(context.Workbook),
                    skippedDraft.Tab.Title,
                    "Skipped because another round tab for this player failed, so same-day ordering could not be verified."));
            }

            var orderedDrafts = OrderDrafts(drafts.Where(draft =>
                !workbookFailures.Contains(NormalizePlayer(draft.Tab.Player))));
            foreach (var (draft, dailyRoundNumber) in orderedDrafts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var round = draft.ToGolfRound(dailyRoundNumber);
                    var existing = _database.FindExistingRound(round);
                    if (existing is null)
                    {
                        _database.AddRound(round);
                        added++;
                    }
                    else if (GolfStatisticsDatabase.AreEquivalent(existing.Round, round))
                    {
                        unchanged++;
                    }
                    else
                    {
                        changed.Add(new ChangedGolfRound(
                            existing,
                            round,
                            GolfStatisticsDatabase.GetDifferences(existing.Round, round)));
                    }
                }
                catch (Exception exception)
                {
                    failures.Add(new ImportFailure(
                        GetWorkbookLabel(draft.Workbook),
                        draft.Tab.Title,
                        exception.Message));
                }
            }
        }

        return new ImportSummary(added, unchanged, changed, failures);
    }

    internal static IReadOnlyList<(RoundDraft Draft, int DailyRoundNumber)> OrderDrafts(
        IEnumerable<RoundDraft> drafts)
    {
        var orderedDrafts = drafts
            .OrderBy(draft => draft.Player, StringComparer.OrdinalIgnoreCase)
            .ThenBy(draft => draft.Date)
            .ThenBy(draft => draft.Tab.RoundNumber)
            .ThenBy(draft => draft.Tab.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(draft => draft.Tab.Title, StringComparer.Ordinal)
            .ToList();
        var ordinalByPlayerDate = new Dictionary<(string Player, DateOnly Date), int>();
        var result = new List<(RoundDraft Draft, int DailyRoundNumber)>(orderedDrafts.Count);
        foreach (var draft in orderedDrafts)
        {
            var groupKey = (NormalizePlayer(draft.Player), draft.Date);
            ordinalByPlayerDate.TryGetValue(groupKey, out var dailyRoundNumber);
            dailyRoundNumber++;
            ordinalByPlayerDate[groupKey] = dailyRoundNumber;
            result.Add((draft, dailyRoundNumber));
        }

        return result;
    }

    private static async Task<SheetsService> CreateSheetsServiceAsync(
        string clientSecretsPath,
        CancellationToken cancellationToken)
    {
        await using var secretsStream = File.OpenRead(clientSecretsPath);
        var clientSecrets = GoogleClientSecrets.FromStream(secretsStream).Secrets;
        var localDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ApplicationName);
        var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
            clientSecrets,
            new[] { SheetsService.Scope.SpreadsheetsReadonly },
            "user",
            cancellationToken,
            new FileDataStore(Path.Combine(localDataDirectory, "oauth"), true));

        return new SheetsService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = ApplicationName
        });
    }

    private static async Task<WorkbookContext> LoadWorkbookContextAsync(
        SheetsService service,
        AnnualWorkbook workbook,
        CancellationToken cancellationToken)
    {
        var metadataRequest = service.Spreadsheets.Get(workbook.SpreadsheetId);
        metadataRequest.IncludeGridData = false;
        metadataRequest.Fields = "spreadsheetId,properties.title,properties.locale,sheets.properties(sheetId,title,index)";
        var metadata = await metadataRequest.ExecuteAsync(cancellationToken);
        var workbookWithTitle = workbook with { Title = metadata.Properties?.Title };
        var sheetInfo = metadata.Sheets?
            .Select(sheet => sheet.Properties)
            .FirstOrDefault(properties => string.Equals(properties?.Title, "SheetInfo", StringComparison.OrdinalIgnoreCase));
        if (sheetInfo is null)
        {
            throw new InvalidDataException($"Workbook {GetWorkbookLabel(workbookWithTitle)} does not contain a SheetInfo tab.");
        }

        var sheetInfoResponse = await service.Spreadsheets.Values
            .Get(workbook.SpreadsheetId, "SheetInfo!A:B")
            .ExecuteAsync(cancellationToken);
        var fieldRanges = (sheetInfoResponse.Values ?? [])
            .Select(row => new
            {
                Name = row.Count > 0 ? Convert.ToString(row[0], CultureInfo.InvariantCulture) : null,
                Range = row.Count > 1 ? Convert.ToString(row[1], CultureInfo.InvariantCulture) : null
            })
            .Where(field => !string.IsNullOrWhiteSpace(field.Name))
            .Select(field =>
            {
                var key = NormalizeFieldName(field.Name!);
                if (!FieldNames.TryGetValue(key, out var canonicalName))
                {
                    throw new InvalidDataException(
                        $"Workbook {GetWorkbookLabel(workbookWithTitle)} has an unsupported SheetInfo field '{field.Name}'.");
                }

                return new FieldRange(
                    canonicalName,
                    field.Range?.Trim() ?? string.Empty,
                    string.IsNullOrWhiteSpace(field.Range) ? 0 : GetCellCount(field.Range));
            })
            .ToList();

        if (fieldRanges.Count == 0)
        {
            throw new InvalidDataException($"Workbook {GetWorkbookLabel(workbookWithTitle)} has no field mappings in SheetInfo!A:B.");
        }

        var duplicateField = fieldRanges
            .GroupBy(field => field.Name, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateField is not null)
        {
            throw new InvalidDataException(
                $"Workbook {GetWorkbookLabel(workbookWithTitle)} maps '{duplicateField.Key}' more than once in SheetInfo.");
        }

        var roundTabs = (metadata.Sheets ?? [])
            .Select(sheet => sheet.Properties)
            .Where(properties => properties?.SheetId is not null && properties.Title is not null)
            .Select(properties =>
            {
                var match = RoundTabPattern.Match(properties!.Title!);
                return match.Success
                    ? new RoundTab(
                        properties.SheetId!.Value,
                        properties.Title!,
                        match.Groups["player"].Value.Trim(),
                        int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture))
                    : null;
            })
            .Where(tab => tab is not null)
            .Cast<RoundTab>()
            .ToList();

        if (roundTabs.Count == 0)
        {
            throw new InvalidDataException($"Workbook {GetWorkbookLabel(workbookWithTitle)} has no tabs matching the 'XX #' round naming pattern.");
        }

        var culture = GetWorkbookCulture(metadata.Properties?.Locale);
        return new WorkbookContext(workbookWithTitle, fieldRanges, roundTabs, culture);
    }

    private static async Task ReadChunkAsync(
        SheetsService service,
        WorkbookContext context,
        IReadOnlyList<RoundTab> tabs,
        ICollection<RoundDraft> drafts,
        ICollection<ImportFailure> failures,
        ISet<string> failedPlayers,
        CancellationToken cancellationToken)
    {
        var ranges = BuildRanges(context, tabs);
        try
        {
            var request = service.Spreadsheets.Values.BatchGet(context.Workbook.SpreadsheetId);
            request.Ranges = ranges.Select(range => range.A1Range).ToList();
            var response = await request.ExecuteAsync(cancellationToken);
            var values = response.ValueRanges ?? [];
            foreach (var tab in tabs)
            {
                try
                {
                    var fields = ReadTabFields(context, tab, ranges, values);
                    drafts.Add(RoundDraft.Parse(context.Workbook, tab, fields, context.Culture));
                }
                catch (Exception exception)
                {
                    failedPlayers.Add(NormalizePlayer(tab.Player));
                    failures.Add(new ImportFailure(
                        GetWorkbookLabel(context.Workbook),
                        tab.Title,
                        exception.Message));
                }
            }
        }
        catch (Exception chunkException) when (chunkException is not OperationCanceledException)
        {
            foreach (var tab in tabs)
            {
                try
                {
                    var fields = await ReadSingleTabAsync(
                        service,
                        context,
                        tab,
                        cancellationToken);
                    drafts.Add(RoundDraft.Parse(context.Workbook, tab, fields, context.Culture));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failedPlayers.Add(NormalizePlayer(tab.Player));
                    failures.Add(new ImportFailure(
                        GetWorkbookLabel(context.Workbook),
                        tab.Title,
                        $"{exception.Message} (chunk request also failed: {chunkException.Message})"));
                }
            }
        }
    }

    private static async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ReadSingleTabAsync(
        SheetsService service,
        WorkbookContext context,
        RoundTab tab,
        CancellationToken cancellationToken)
    {
        var ranges = BuildRanges(context, new[] { tab });
        var request = service.Spreadsheets.Values.BatchGet(context.Workbook.SpreadsheetId);
        request.Ranges = ranges.Select(range => range.A1Range).ToList();
        var response = await request.ExecuteAsync(cancellationToken);
        return ReadTabFields(context, tab, ranges, response.ValueRanges ?? []);
    }

    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadTabFields(
        WorkbookContext context,
        RoundTab tab,
        IReadOnlyList<RequestedRange> requestedRanges,
        IList<ValueRange> returnedRanges)
    {
        var fields = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var field in context.FieldRanges)
        {
            if (field.CellCount == 0)
            {
                fields[field.Name] = [];
                continue;
            }

            var rangeIndex = -1;
            for (var index = 0; index < requestedRanges.Count; index++)
            {
                if (requestedRanges[index].Tab.SheetId == tab.SheetId
                    && requestedRanges[index].FieldName == field.Name)
                {
                    rangeIndex = index;
                    break;
                }
            }

            if (rangeIndex < 0)
            {
                throw new InvalidOperationException(
                    $"No requested range was created for '{field.Name}' in tab '{tab.Title}'.");
            }

            var valueRange = rangeIndex < returnedRanges.Count ? returnedRanges[rangeIndex] : null;
            fields[field.Name] = FlattenValues(valueRange?.Values, field.CellCount);
        }

        return fields;
    }

    internal static List<RequestedRange> BuildRanges(
        WorkbookContext context,
        IReadOnlyList<RoundTab> tabs)
    {
        var ranges = new List<RequestedRange>();
        foreach (var tab in tabs)
        {
            foreach (var field in context.FieldRanges.Where(field => field.CellCount > 0))
            {
                ranges.Add(new RequestedRange(
                    tab,
                    field.Name,
                    FormatRange(tab.Title, field.Range)));
            }
        }

        return ranges;
    }

    internal static string FormatRange(string sheetName, string range)
    {
        var quotedSheetName = $"'{sheetName.Replace("'", "''", StringComparison.Ordinal)}'";
        return $"{quotedSheetName}!{range}";
    }

    internal static IReadOnlyList<string> FlattenValues(IList<IList<object>>? rows, int expectedCount)
    {
        var values = new string[expectedCount];
        Array.Fill(values, string.Empty);
        var index = 0;
        foreach (var row in rows ?? [])
        {
            foreach (var cell in row)
            {
                if (index >= values.Length)
                {
                    break;
                }

                values[index++] = Convert.ToString(cell, CultureInfo.InvariantCulture) ?? string.Empty;
            }

            if (index >= values.Length)
            {
                break;
            }
        }

        return values;
    }

    internal static int GetCellCount(string range)
    {
        var a1Range = range.Split('!').Last();
        var bounds = a1Range.Split(':');
        if (bounds.Length > 2)
        {
            throw new FormatException($"The SheetInfo range '{range}' is not a valid A1 range.");
        }

        var first = ParseCell(bounds[0], range);
        var last = bounds.Length == 1 ? first : ParseCell(bounds[1], range);
        if (last.Row < first.Row || last.Column < first.Column)
        {
            throw new FormatException($"The SheetInfo range '{range}' ends before it starts.");
        }

        return checked((last.Row - first.Row + 1) * (last.Column - first.Column + 1));
    }

    private static (int Row, int Column) ParseCell(string cell, string range)
    {
        var match = CellPattern.Match(cell.Trim());
        if (!match.Success
            || !int.TryParse(match.Groups["row"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var row)
            || row < 1)
        {
            throw new FormatException($"The SheetInfo range '{range}' contains an invalid cell reference.");
        }

        var column = 0;
        foreach (var character in match.Groups["column"].Value.ToUpperInvariant())
        {
            column = checked(column * 26 + character - 'A' + 1);
        }

        return (row, column);
    }

    internal static string NormalizeFieldName(string value)
    {
        return string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    }

    private static string GetWorkbookLabel(AnnualWorkbook workbook)
    {
        return string.IsNullOrWhiteSpace(workbook.Title) ? workbook.SpreadsheetId : workbook.Title;
    }

    private static string NormalizePlayer(string value)
    {
        return string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToUpperInvariant();
    }

    internal static CultureInfo GetWorkbookCulture(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
        {
            return CultureInfo.CurrentCulture;
        }

        try
        {
            return CultureInfo.GetCultureInfo(locale.Replace('_', '-'));
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.CurrentCulture;
        }
    }

    internal sealed record FieldRange(string Name, string Range, int CellCount);

    internal sealed record RoundTab(int SheetId, string Title, string Player, int RoundNumber);

    internal sealed record RequestedRange(RoundTab Tab, string FieldName, string A1Range);

    internal sealed record WorkbookContext(
        AnnualWorkbook Workbook,
        IReadOnlyList<FieldRange> FieldRanges,
        IReadOnlyList<RoundTab> RoundTabs,
        CultureInfo Culture);

    internal sealed record RoundDraft(
        AnnualWorkbook Workbook,
        RoundTab Tab,
        string Player,
        DateOnly Date,
        CultureInfo Culture,
        double? Handicap,
        string? Course,
        string? Tee,
        double? SlopeRating,
        double? CourseRating,
        int? CoursePar,
        IReadOnlyDictionary<string, IReadOnlyList<string>> Fields,
        int HoleCount)
    {
        internal static RoundDraft Parse(
            AnnualWorkbook workbook,
            RoundTab tab,
            IReadOnlyDictionary<string, IReadOnlyList<string>> fields,
            CultureInfo culture)
        {
            var player = GetScalar(fields, "player");
            if (string.IsNullOrWhiteSpace(player))
            {
                throw new InvalidDataException("The Player field is blank.");
            }

            var dateValue = GetScalar(fields, "date");
            if (!TryParseDate(dateValue, culture, out var date))
            {
                throw new InvalidDataException($"The Date value '{dateValue}' is not a valid date.");
            }

            var holeCount = new[]
            {
                "holeindex", "holedistance", "holepar", "strokes", "score", "points", "putts",
                "bunker", "penalty", "teeshotleft", "teeshotshort", "teeshothit", "teeshotlong",
                "teeshotright", "comments"
            }.Select(name => fields.TryGetValue(name, out var values) ? values.Count : 0)
             .DefaultIfEmpty(0)
             .Max();
            if (holeCount == 0)
            {
                throw new InvalidDataException("No repeated hole data was mapped for this round.");
            }

            return new RoundDraft(
                workbook,
                tab,
                player.Trim(),
                date,
                culture,
                ParseDouble(GetScalar(fields, "handicap"), "Handicap", culture),
                GetNullableScalar(fields, "course"),
                GetNullableScalar(fields, "tee"),
                ParseDouble(GetScalar(fields, "sloperating"), "Slope Rating", culture),
                ParseDouble(GetScalar(fields, "courserating"), "Course Rating", culture),
                ParseInt(GetScalar(fields, "coursepar"), "Course Par", culture),
                fields,
                holeCount);
        }

        internal GolfRound ToGolfRound(int dailyRoundNumber)
        {
            var holes = new List<GolfHole>(HoleCount);
            for (var index = 0; index < HoleCount; index++)
            {
                holes.Add(new GolfHole(
                    index + 1,
                    ParseInt(GetHoleValue(Fields, "holeindex", index), $"Hole {index + 1} index", Culture),
                    ParseDouble(GetHoleValue(Fields, "holedistance", index), $"Hole {index + 1} distance", Culture),
                    ParseInt(GetHoleValue(Fields, "holepar", index), $"Hole {index + 1} par", Culture),
                    ParseInt(GetHoleValue(Fields, "strokes", index), $"Hole {index + 1} strokes", Culture),
                    ParseInt(GetHoleValue(Fields, "score", index), $"Hole {index + 1} score", Culture),
                    ParseDouble(GetHoleValue(Fields, "points", index), $"Hole {index + 1} points", Culture),
                    ParseInt(GetHoleValue(Fields, "putts", index), $"Hole {index + 1} putts", Culture),
                    GetHoleValue(Fields, "bunker", index),
                    GetHoleValue(Fields, "penalty", index),
                    GetHoleValue(Fields, "teeshotleft", index),
                    GetHoleValue(Fields, "teeshotshort", index),
                    GetHoleValue(Fields, "teeshothit", index),
                    GetHoleValue(Fields, "teeshotlong", index),
                    GetHoleValue(Fields, "teeshotright", index),
                    GetHoleValue(Fields, "comments", index)));
            }

            return new GolfRound(
                Workbook.SpreadsheetId,
                Tab.SheetId,
                Tab.Title,
                Date.Year,
                Player,
                Date,
                dailyRoundNumber,
                Handicap,
                Course,
                Tee,
                SlopeRating,
                CourseRating,
                CoursePar,
                holes);
        }
    }

    private static string GetScalar(
        IReadOnlyDictionary<string, IReadOnlyList<string>> fields,
        string fieldName)
    {
        return GetHoleValue(fields, fieldName, 0) ?? string.Empty;
    }

    private static string? GetNullableScalar(
        IReadOnlyDictionary<string, IReadOnlyList<string>> fields,
        string fieldName)
    {
        var value = GetScalar(fields, fieldName);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string? GetHoleValue(
        IReadOnlyDictionary<string, IReadOnlyList<string>> fields,
        string fieldName,
        int index)
    {
        if (!fields.TryGetValue(fieldName, out var values) || index >= values.Count)
        {
            return null;
        }

        var value = values[index].Trim();
        return value.Length == 0 ? null : value;
    }

    internal static double? ParseDouble(string? value, string fieldName, CultureInfo culture)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (double.TryParse(value, NumberStyles.Float, culture, out var result)
            || double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
        {
            return result;
        }

        if (value.Contains(',', StringComparison.Ordinal)
            && !value.Contains('.', StringComparison.Ordinal)
            && double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out result))
        {
            return result;
        }

        throw new InvalidDataException($"{fieldName} value '{value}' is not numeric.");
    }

    internal static int? ParseInt(string? value, string fieldName, CultureInfo culture)
    {
        var number = ParseDouble(value, fieldName, culture);
        if (number is null)
        {
            return null;
        }

        if (number.Value < int.MinValue || number.Value > int.MaxValue || number.Value % 1 != 0)
        {
            throw new InvalidDataException($"{fieldName} value '{value}' is not a whole number.");
        }

        return (int)number.Value;
    }

    internal static bool TryParseDate(string? value, CultureInfo culture, out DateOnly date)
    {
        if (DateOnly.TryParse(value, culture, DateTimeStyles.None, out date)
            || DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            return true;
        }

        var formats = new[] { "yyyy-MM-dd", "d.M.yyyy", "dd.MM.yyyy", "d/M/yyyy", "dd/MM/yyyy" };
        return DateOnly.TryParseExact(value, formats, culture, DateTimeStyles.None, out date)
            || DateOnly.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }
}
