using Microsoft.Data.Sqlite;
using System.Globalization;
using SQLitePCL;

namespace GolfStatistics;

internal sealed class GolfStatisticsDatabase
{
    private static readonly string[] InitialSpreadsheetIds =
    [
        "1Gk6J7C3EnG1hLkLVVJ_JMbPAJObPUfXPfNfbvb1J6Kg",
        "1wMOz7fcWB491xBIDbEtQK5FiuOi2eeQbGZHCgnDpG8w",
        "1Wfk1YcTG3mMg8pG7DXEnsAJ8to8aRqRm0joVOz8V2wM",
        "1xEi0URh_rqHsJjnq4WrWkd-ZFWAmd77qB_Ml8ovxqB8",
        "125LN6q2zidM-YhkY5k55tuEcNzUS0zJ7Nut5vxV7fZg",
        "12VTP_GQblNsUZBCO736lmnCHrvsqyMybKO-8V-OCLh8",
        "1zJO1VQOO2pWlBejQaVA-3eRN4uI9SjwwguERFxcIiLs",
        "1oLkNHBCXwPbWyYbI9RpdOZn80Tc6JNRC6tVUQMvO5Qw",
        "1QZzga7Caau8dgUEUovfTj63KDT6iNpyT6OUrnmDjvVM",
        "1eqFgzyozZ-iQbAFVr3C8sqi-6kH_kT5PbtFOfTfuIQM",
        "164IL8sN0ESbn0r790ymfkJz7se-sdUDCKL7kBREZzv8"
    ];

    private readonly string _connectionString;

    public GolfStatisticsDatabase(string databasePath)
    {
        Batteries_V2.Init();
        var directory = Path.GetDirectoryName(databasePath)
            ?? throw new ArgumentException("The database path must have a parent directory.", nameof(databasePath));
        Directory.CreateDirectory(directory);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true
        }.ToString();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS workbooks (
                spreadsheet_id TEXT PRIMARY KEY,
                title TEXT
            );

            CREATE TABLE IF NOT EXISTS app_state (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS rounds (
                id INTEGER PRIMARY KEY,
                spreadsheet_id TEXT NOT NULL,
                sheet_id INTEGER NOT NULL,
                sheet_name TEXT NOT NULL,
                workbook_year INTEGER NOT NULL,
                player TEXT NOT NULL,
                player_key TEXT NOT NULL,
                played_on TEXT NOT NULL,
                daily_round_number INTEGER NOT NULL,
                handicap REAL,
                course TEXT,
                tee TEXT,
                slope_rating REAL,
                course_rating REAL,
                course_par INTEGER,
                UNIQUE (spreadsheet_id, sheet_id),
                UNIQUE (player_key, played_on, daily_round_number)
            );

            CREATE TABLE IF NOT EXISTS holes (
                round_id INTEGER NOT NULL REFERENCES rounds(id) ON DELETE CASCADE,
                hole_number INTEGER NOT NULL,
                hole_index INTEGER,
                distance REAL,
                par INTEGER,
                strokes INTEGER,
                score INTEGER,
                points REAL,
                putts INTEGER,
                bunker TEXT,
                penalty TEXT,
                teeshot_left TEXT,
                teeshot_short TEXT,
                teeshot_hit TEXT,
                teeshot_long TEXT,
                teeshot_right TEXT,
                comments TEXT,
                PRIMARY KEY (round_id, hole_number)
            );

            CREATE INDEX IF NOT EXISTS ix_rounds_date_player
                ON rounds (played_on, player_key);

            PRAGMA user_version = 1;
            """;
        command.ExecuteNonQuery();

        SeedInitialWorkbooks(connection);
    }

    public IReadOnlyList<AnnualWorkbook> GetWorkbooks()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT spreadsheet_id, title FROM workbooks ORDER BY title, spreadsheet_id;";
        using var reader = command.ExecuteReader();
        var workbooks = new List<AnnualWorkbook>();
        while (reader.Read())
        {
            workbooks.Add(new AnnualWorkbook(reader.GetString(0), ReadNullableString(reader, 1)));
        }

        return workbooks;
    }

    public IReadOnlyList<RoundSummary> GetRoundSummaries()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, player, played_on, daily_round_number, course, workbook_year
            FROM rounds
            ORDER BY played_on DESC, player_key, daily_round_number;
            """;
        using var reader = command.ExecuteReader();
        var rounds = new List<RoundSummary>();
        while (reader.Read())
        {
            rounds.Add(new RoundSummary(
                reader.GetInt64(0),
                reader.GetString(1),
                DateOnly.ParseExact(reader.GetString(2), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.GetInt32(3),
                ReadNullableString(reader, 4),
                reader.GetInt32(5)));
        }

        return rounds;
    }

    public StoredGolfRound? GetRound(long id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, spreadsheet_id, sheet_id, sheet_name, workbook_year, player,
                   played_on, daily_round_number, handicap, course, tee,
                   slope_rating, course_rating, course_par
            FROM rounds
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var round = ReadRoundWithoutHoles(reader);
        reader.Close();
        return new StoredGolfRound(id, round with { Holes = ReadHoles(connection, id) });
    }

    public void AddWorkbook(AnnualWorkbook workbook)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO workbooks (spreadsheet_id, title)
            VALUES ($spreadsheetId, $title);
            """;
        command.Parameters.AddWithValue("$spreadsheetId", workbook.SpreadsheetId);
        command.Parameters.AddWithValue("$title", workbook.Title ?? (object)DBNull.Value);
        command.ExecuteNonQuery();
    }

    public void UpdateWorkbookTitle(string spreadsheetId, string title)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE workbooks SET title = $title
            WHERE spreadsheet_id = $spreadsheetId;
            """;
        command.Parameters.AddWithValue("$spreadsheetId", spreadsheetId);
        command.Parameters.AddWithValue("$title", title);
        command.ExecuteNonQuery();
    }

    public void RemoveWorkbook(string spreadsheetId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM workbooks WHERE spreadsheet_id = $spreadsheetId;";
        command.Parameters.AddWithValue("$spreadsheetId", spreadsheetId);
        command.ExecuteNonQuery();
    }

    public StoredGolfRound? FindExistingRound(GolfRound incoming)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, spreadsheet_id, sheet_id, sheet_name, workbook_year, player,
                   played_on, daily_round_number, handicap, course, tee,
                   slope_rating, course_rating, course_par
            FROM rounds
            WHERE (spreadsheet_id = $spreadsheetId AND sheet_id = $sheetId)
               OR (player_key = $playerKey AND played_on = $playedOn
                   AND daily_round_number = $dailyRoundNumber)
            ORDER BY CASE
                WHEN spreadsheet_id = $spreadsheetId AND sheet_id = $sheetId THEN 0
                ELSE 1
            END
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$spreadsheetId", incoming.SpreadsheetId);
        command.Parameters.AddWithValue("$sheetId", incoming.SheetId);
        command.Parameters.AddWithValue("$playerKey", GetPlayerKey(incoming.Player));
        command.Parameters.AddWithValue("$playedOn", FormatDate(incoming.Date));
        command.Parameters.AddWithValue("$dailyRoundNumber", incoming.DailyRoundNumber);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var id = reader.GetInt64(0);
        var roundWithoutHoles = ReadRoundWithoutHoles(reader);
        reader.Close();
        return new StoredGolfRound(id, roundWithoutHoles with { Holes = ReadHoles(connection, id) });
    }

    public void AddRound(GolfRound round)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        InsertRound(connection, transaction, round);
        transaction.Commit();
    }

    public void ReplaceRounds(IReadOnlyList<ChangedGolfRound> changedRounds)
    {
        if (changedRounds.Count == 0)
        {
            return;
        }

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        foreach (var changedRound in changedRounds)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM rounds WHERE id = $id;";
            command.Parameters.AddWithValue("$id", changedRound.Existing.Id);
            command.ExecuteNonQuery();
        }

        foreach (var changedRound in changedRounds)
        {
            InsertRound(connection, transaction, changedRound.Incoming);
        }

        transaction.Commit();
    }

    public static IReadOnlyList<string> GetDifferences(GolfRound existing, GolfRound incoming)
    {
        var differences = new List<string>();
        AddDifference(differences, "Source spreadsheet", existing.SpreadsheetId, incoming.SpreadsheetId);
        AddDifference(differences, "Source tab ID", existing.SheetId, incoming.SheetId);
        AddDifference(differences, "Source tab", existing.SheetName, incoming.SheetName);
        AddDifference(differences, "Workbook year", existing.WorkbookYear, incoming.WorkbookYear);
        AddDifference(differences, "Player", existing.Player, incoming.Player);
        AddDifference(differences, "Date", existing.Date, incoming.Date);
        AddDifference(differences, "Daily round number", existing.DailyRoundNumber, incoming.DailyRoundNumber);
        AddDifference(differences, "Handicap", existing.Handicap, incoming.Handicap);
        AddDifference(differences, "Course", existing.Course, incoming.Course);
        AddDifference(differences, "Tee", existing.Tee, incoming.Tee);
        AddDifference(differences, "Slope rating", existing.SlopeRating, incoming.SlopeRating);
        AddDifference(differences, "Course rating", existing.CourseRating, incoming.CourseRating);
        AddDifference(differences, "Course par", existing.CoursePar, incoming.CoursePar);

        var maxHoleCount = Math.Max(existing.Holes.Count, incoming.Holes.Count);
        for (var index = 0; index < maxHoleCount; index++)
        {
            var oldHole = index < existing.Holes.Count ? existing.Holes[index] : null;
            var newHole = index < incoming.Holes.Count ? incoming.Holes[index] : null;
            var holeNumber = (oldHole ?? newHole)!.HoleNumber;
            if (oldHole is null || newHole is null)
            {
                differences.Add($"Hole {holeNumber}: {(oldHole is null ? "added" : "removed")}");
                continue;
            }

            AddDifference(differences, $"Hole {holeNumber} index", oldHole.Index, newHole.Index);
            AddDifference(differences, $"Hole {holeNumber} distance", oldHole.Distance, newHole.Distance);
            AddDifference(differences, $"Hole {holeNumber} par", oldHole.Par, newHole.Par);
            AddDifference(differences, $"Hole {holeNumber} strokes", oldHole.Strokes, newHole.Strokes);
            AddDifference(differences, $"Hole {holeNumber} score", oldHole.Score, newHole.Score);
            AddDifference(differences, $"Hole {holeNumber} points", oldHole.Points, newHole.Points);
            AddDifference(differences, $"Hole {holeNumber} putts", oldHole.Putts, newHole.Putts);
            AddDifference(differences, $"Hole {holeNumber} bunker", oldHole.Bunker, newHole.Bunker);
            AddDifference(differences, $"Hole {holeNumber} penalty", oldHole.Penalty, newHole.Penalty);
            AddDifference(differences, $"Hole {holeNumber} tee shot left", oldHole.TeeshotLeft, newHole.TeeshotLeft);
            AddDifference(differences, $"Hole {holeNumber} tee shot short", oldHole.TeeshotShort, newHole.TeeshotShort);
            AddDifference(differences, $"Hole {holeNumber} tee shot hit", oldHole.TeeshotHit, newHole.TeeshotHit);
            AddDifference(differences, $"Hole {holeNumber} tee shot long", oldHole.TeeshotLong, newHole.TeeshotLong);
            AddDifference(differences, $"Hole {holeNumber} tee shot right", oldHole.TeeshotRight, newHole.TeeshotRight);
            AddDifference(differences, $"Hole {holeNumber} comments", oldHole.Comments, newHole.Comments);
        }

        return differences;
    }

    public static bool AreEquivalent(GolfRound first, GolfRound second)
    {
        return GetDifferences(first, second).Count == 0
            && first.SpreadsheetId == second.SpreadsheetId
            && first.SheetId == second.SheetId
            && first.SheetName == second.SheetName
            && first.WorkbookYear == second.WorkbookYear;
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static void SeedInitialWorkbooks(SqliteConnection connection)
    {
        using var stateCommand = connection.CreateCommand();
        stateCommand.CommandText = """
            SELECT 1 FROM app_state
            WHERE key = 'initial-workbooks-seeded';
            """;
        if (stateCommand.ExecuteScalar() is not null)
        {
            return;
        }

        using var transaction = connection.BeginTransaction();
        foreach (var spreadsheetId in InitialSpreadsheetIds)
        {
            using var workbookCommand = connection.CreateCommand();
            workbookCommand.Transaction = transaction;
            workbookCommand.CommandText = """
                INSERT OR IGNORE INTO workbooks (spreadsheet_id, title)
                VALUES ($spreadsheetId, NULL);
                """;
            workbookCommand.Parameters.AddWithValue("$spreadsheetId", spreadsheetId);
            workbookCommand.ExecuteNonQuery();
        }

        using var markSeededCommand = connection.CreateCommand();
        markSeededCommand.Transaction = transaction;
        markSeededCommand.CommandText = """
            INSERT INTO app_state (key, value)
            VALUES ('initial-workbooks-seeded', 'true');
            """;
        markSeededCommand.ExecuteNonQuery();
        transaction.Commit();
    }

    private static IReadOnlyList<GolfHole> ReadHoles(SqliteConnection connection, long roundId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT hole_number, hole_index, distance, par, strokes, score, points,
                   putts, bunker, penalty, teeshot_left, teeshot_short, teeshot_hit,
                   teeshot_long, teeshot_right, comments
            FROM holes
            WHERE round_id = $roundId
            ORDER BY hole_number;
            """;
        command.Parameters.AddWithValue("$roundId", roundId);
        using var reader = command.ExecuteReader();
        var holes = new List<GolfHole>();
        while (reader.Read())
        {
            holes.Add(new GolfHole(
                reader.GetInt32(0),
                ReadNullableInt(reader, 1),
                ReadNullableDouble(reader, 2),
                ReadNullableInt(reader, 3),
                ReadNullableInt(reader, 4),
                ReadNullableInt(reader, 5),
                ReadNullableDouble(reader, 6),
                ReadNullableInt(reader, 7),
                ReadNullableString(reader, 8),
                ReadNullableString(reader, 9),
                ReadNullableString(reader, 10),
                ReadNullableString(reader, 11),
                ReadNullableString(reader, 12),
                ReadNullableString(reader, 13),
                ReadNullableString(reader, 14),
                ReadNullableString(reader, 15)));
        }

        return holes;
    }

    private static GolfRound ReadRoundWithoutHoles(SqliteDataReader reader)
    {
        return new GolfRound(
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetString(3),
            reader.GetInt32(4),
            reader.GetString(5),
            DateOnly.ParseExact(reader.GetString(6), "yyyy-MM-dd", CultureInfo.InvariantCulture),
            reader.GetInt32(7),
            ReadNullableDouble(reader, 8),
            ReadNullableString(reader, 9),
            ReadNullableString(reader, 10),
            ReadNullableDouble(reader, 11),
            ReadNullableDouble(reader, 12),
            ReadNullableInt(reader, 13),
            []);
    }

    private static void InsertRound(
        SqliteConnection connection,
        SqliteTransaction transaction,
        GolfRound round)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO rounds (
                spreadsheet_id, sheet_id, sheet_name, workbook_year, player, player_key,
                played_on, daily_round_number, handicap, course, tee, slope_rating,
                course_rating, course_par
            ) VALUES (
                $spreadsheetId, $sheetId, $sheetName, $workbookYear, $player, $playerKey,
                $playedOn, $dailyRoundNumber, $handicap, $course, $tee, $slopeRating,
                $courseRating, $coursePar
            );
            SELECT last_insert_rowid();
            """;
        AddRoundParameters(command, round);
        var roundId = (long)(command.ExecuteScalar()
            ?? throw new InvalidOperationException("The database did not return the new round ID."));

        foreach (var hole in round.Holes)
        {
            using var holeCommand = connection.CreateCommand();
            holeCommand.Transaction = transaction;
            holeCommand.CommandText = """
                INSERT INTO holes (
                    round_id, hole_number, hole_index, distance, par, strokes, score, points,
                    putts, bunker, penalty, teeshot_left, teeshot_short, teeshot_hit,
                    teeshot_long, teeshot_right, comments
                ) VALUES (
                    $roundId, $holeNumber, $holeIndex, $distance, $par, $strokes, $score, $points,
                    $putts, $bunker, $penalty, $teeshotLeft, $teeshotShort, $teeshotHit,
                    $teeshotLong, $teeshotRight, $comments
                );
                """;
            holeCommand.Parameters.AddWithValue("$roundId", roundId);
            holeCommand.Parameters.AddWithValue("$holeNumber", hole.HoleNumber);
            AddNullable(holeCommand, "$holeIndex", hole.Index);
            AddNullable(holeCommand, "$distance", hole.Distance);
            AddNullable(holeCommand, "$par", hole.Par);
            AddNullable(holeCommand, "$strokes", hole.Strokes);
            AddNullable(holeCommand, "$score", hole.Score);
            AddNullable(holeCommand, "$points", hole.Points);
            AddNullable(holeCommand, "$putts", hole.Putts);
            AddNullable(holeCommand, "$bunker", hole.Bunker);
            AddNullable(holeCommand, "$penalty", hole.Penalty);
            AddNullable(holeCommand, "$teeshotLeft", hole.TeeshotLeft);
            AddNullable(holeCommand, "$teeshotShort", hole.TeeshotShort);
            AddNullable(holeCommand, "$teeshotHit", hole.TeeshotHit);
            AddNullable(holeCommand, "$teeshotLong", hole.TeeshotLong);
            AddNullable(holeCommand, "$teeshotRight", hole.TeeshotRight);
            AddNullable(holeCommand, "$comments", hole.Comments);
            holeCommand.ExecuteNonQuery();
        }
    }

    private static void AddRoundParameters(SqliteCommand command, GolfRound round)
    {
        command.Parameters.AddWithValue("$spreadsheetId", round.SpreadsheetId);
        command.Parameters.AddWithValue("$sheetId", round.SheetId);
        command.Parameters.AddWithValue("$sheetName", round.SheetName);
        command.Parameters.AddWithValue("$workbookYear", round.WorkbookYear);
        command.Parameters.AddWithValue("$player", round.Player);
        command.Parameters.AddWithValue("$playerKey", GetPlayerKey(round.Player));
        command.Parameters.AddWithValue("$playedOn", FormatDate(round.Date));
        command.Parameters.AddWithValue("$dailyRoundNumber", round.DailyRoundNumber);
        AddNullable(command, "$handicap", round.Handicap);
        AddNullable(command, "$course", round.Course);
        AddNullable(command, "$tee", round.Tee);
        AddNullable(command, "$slopeRating", round.SlopeRating);
        AddNullable(command, "$courseRating", round.CourseRating);
        AddNullable(command, "$coursePar", round.CoursePar);
    }

    private static void AddNullable(SqliteCommand command, string name, object? value)
    {
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    private static string GetPlayerKey(string player)
    {
        return string.Join(' ', player.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToUpperInvariant();
    }

    private static string FormatDate(DateOnly date)
    {
        return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static double? ReadNullableDouble(SqliteDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);
    }

    private static int? ReadNullableInt(SqliteDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    }

    private static string? ReadNullableString(SqliteDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static void AddDifference<T>(
        ICollection<string> differences,
        string field,
        T existing,
        T incoming)
    {
        if (!EqualityComparer<T>.Default.Equals(existing, incoming))
        {
            differences.Add($"{field}: {existing ?? (object)"(blank)"} -> {incoming ?? (object)"(blank)"}");
        }
    }
}
