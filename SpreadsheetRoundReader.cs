using System.Globalization;
using System.Text.Json;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Services;
using Google.Apis.Sheets.v4;
using Google.Apis.Util.Store;

namespace GolfStatistics;

internal sealed class SpreadsheetRoundReader
{
    private const string ApplicationName = "GolfStatistics";
    private const string SpreadsheetId = "1Gk6J7C3EnG1hLkLVVJ_JMbPAJObPUfXPfNfbvb1J6Kg";

    private readonly string _localDataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ApplicationName);

    private string ClientSecretsPathFile => Path.Combine(_localDataDirectory, "oauth-client-secrets-path.txt");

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

    public SpreadsheetRound? ReadLatestCachedRound(string sheetName)
    {
        if (!Directory.Exists(_localDataDirectory))
        {
            return null;
        }

        var filePrefix = $"round-{SanitizeFileName(sheetName)}-";
        var latestFile = Directory.EnumerateFiles(_localDataDirectory, $"{filePrefix}*.json")
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .FirstOrDefault();

        if (latestFile is null)
        {
            return null;
        }

        var round = JsonSerializer.Deserialize<SpreadsheetRound>(File.ReadAllText(latestFile))
            ?? throw new InvalidDataException($"The cached round at '{latestFile}' is invalid.");

        return HasAlignedRows(round) ? round : null;
    }

    public async Task<SpreadsheetRound> RetrieveRoundAsync(string sheetName, string clientSecretsPath)
    {
        if (!File.Exists(clientSecretsPath))
        {
            throw new FileNotFoundException("The selected Google OAuth client-secrets file could not be found.", clientSecretsPath);
        }

        await using var secretsStream = File.OpenRead(clientSecretsPath);
        var clientSecrets = GoogleClientSecrets.FromStream(secretsStream).Secrets;
        SaveClientSecretsPath(clientSecretsPath);
        var tokenDirectory = Path.Combine(_localDataDirectory, "oauth");
        var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
            clientSecrets,
            new[] { SheetsService.Scope.SpreadsheetsReadonly },
            "user",
            CancellationToken.None,
            new FileDataStore(tokenDirectory, true));

        using var sheetsService = new SheetsService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = ApplicationName
        });

        var sheetInfoResponse = await sheetsService.Spreadsheets.Values
            .Get(SpreadsheetId, "SheetInfo!A:B")
            .ExecuteAsync();
        var fieldRanges = (sheetInfoResponse.Values ?? [])
            .Select(row => new
            {
                Name = row.Count > 0 ? Convert.ToString(row[0], CultureInfo.InvariantCulture) : null,
                Range = row.Count > 1 ? Convert.ToString(row[1], CultureInfo.InvariantCulture) : null
            })
            .Where(field => !string.IsNullOrWhiteSpace(field.Name))
            .Select(field => new SpreadsheetFieldRange(field.Name!, field.Range?.Trim() ?? string.Empty))
            .ToList();

        if (fieldRanges.Count == 0)
        {
            throw new InvalidOperationException("The workbook's SheetInfo sheet did not contain any field mappings.");
        }

        var mappedRanges = fieldRanges.Where(field => !string.IsNullOrWhiteSpace(field.Range)).ToList();
        var valuesByRange = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (mappedRanges.Count > 0)
        {
            var quotedSheetName = $"'{sheetName.Replace("'", "''", StringComparison.Ordinal)}'";
            var batchRequest = sheetsService.Spreadsheets.Values.BatchGet(SpreadsheetId);
            batchRequest.Ranges = mappedRanges.Select(field => $"{quotedSheetName}!{field.Range}").ToList();
            var batchResponse = await batchRequest.ExecuteAsync();
            var valueRanges = batchResponse.ValueRanges;

            for (var index = 0; index < mappedRanges.Count; index++)
            {
                var valueRange = valueRanges is not null && index < valueRanges.Count
                    ? valueRanges[index]
                    : null;
                var values = AlignValues(valueRange?.Values, GetRowCount(mappedRanges[index].Range));
                valuesByRange[mappedRanges[index].Range] = values;
            }
        }

        var fields = fieldRanges
            .Select(field => new SpreadsheetRoundField(
                field.Name,
                field.Range,
                field.Range.Length == 0 ? [] : valuesByRange[field.Range]))
            .ToList();
        var round = new SpreadsheetRound(sheetName, DateTimeOffset.UtcNow, fields);
        SaveRoundSnapshot(round);
        return round;
    }

    private static IReadOnlyList<string> AlignValues(
        IList<IList<object>>? rows,
        int expectedRowCount)
    {
        var values = new string[expectedRowCount];
        for (var rowIndex = 0; rowIndex < expectedRowCount; rowIndex++)
        {
            var row = rows is not null && rowIndex < rows.Count ? rows[rowIndex] : null;
            var cellValue = row?.FirstOrDefault();
            values[rowIndex] = cellValue is null
                ? string.Empty
                : Convert.ToString(cellValue, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        return values;
    }

    private static int GetRowCount(string range)
    {
        var a1Range = range.Split('!').Last();
        var rowBounds = a1Range.Split(':');
        if (rowBounds.Length > 2)
        {
            throw new FormatException($"The SheetInfo range '{range}' is not a valid A1 range.");
        }

        var firstRow = GetRowNumber(rowBounds[0]);
        var lastRow = rowBounds.Length == 1 ? firstRow : GetRowNumber(rowBounds[1]);
        if (lastRow < firstRow)
        {
            throw new FormatException($"The SheetInfo range '{range}' ends before it starts.");
        }

        return lastRow - firstRow + 1;
    }

    private static int GetRowNumber(string a1Cell)
    {
        var lastColumnCharacter = a1Cell.TrimEnd('$').Length - 1;
        while (lastColumnCharacter >= 0 && char.IsDigit(a1Cell[lastColumnCharacter]))
        {
            lastColumnCharacter--;
        }

        var rowNumberText = a1Cell[(lastColumnCharacter + 1)..].TrimStart('$');
        if (!int.TryParse(rowNumberText, NumberStyles.None, CultureInfo.InvariantCulture, out var rowNumber)
            || rowNumber < 1)
        {
            throw new FormatException($"The SheetInfo cell '{a1Cell}' does not contain a valid row number.");
        }

        return rowNumber;
    }

    private static bool HasAlignedRows(SpreadsheetRound round)
    {
        return round.Fields
            .Where(field => field.Range.Contains(':'))
            .All(field => field.Values.Count == GetRowCount(field.Range));
    }

    private void SaveRoundSnapshot(SpreadsheetRound round)
    {
        Directory.CreateDirectory(_localDataDirectory);
        var fileName = $"round-{SanitizeFileName(round.SheetName)}-{round.RetrievedAt:yyyyMMddTHHmmssfffffffZ}.json";
        var filePath = Path.Combine(_localDataDirectory, fileName);
        File.WriteAllText(filePath, JsonSerializer.Serialize(round));
    }

    private static string SanitizeFileName(string value)
    {
        var invalidCharacters = Path.GetInvalidFileNameChars();
        return string.Concat(value.Select(character => invalidCharacters.Contains(character) ? '_' : character));
    }

    private sealed record SpreadsheetFieldRange(string Name, string Range);
}

internal sealed record SpreadsheetRound(
    string SheetName,
    DateTimeOffset RetrievedAt,
    IReadOnlyList<SpreadsheetRoundField> Fields);

internal sealed record SpreadsheetRoundField(
    string Name,
    string Range,
    IReadOnlyList<string> Values);
