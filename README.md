# GolfStatistics

A Windows desktop app for collecting golf data from Google Drive and presenting statistics. The app is built with C#/.NET 11 and WinUI 3.

## Requirements

- Windows 10 version 2004 (build 19041) or later
- .NET 11 SDK
- Visual Studio Code with the recommended C# Dev Kit extension

## Build and run in VS Code

Open this repository folder in VS Code. Restore and build with **Terminal > Run Build Task** (`Ctrl+Shift+B`), or run:

```powershell
dotnet build .\GolfStatistics.csproj
```

Press **F5** to build and launch the app with the debugger. The project is unpackaged and restores the Windows App SDK through NuGet.
The WinUI XAML compiler generates the `MainWindow` controls and `InitializeComponent` during a build;
a design-time-only partial declaration keeps Roslyn editor diagnostics aware of those members before
that generated code is available.

Run the database and spreadsheet-parsing tests from the repository root with:

```powershell
dotnet test .\GolfStatistics.Tests\GolfStatistics.Tests.csproj
```

The tests cover database persistence, workbook and round operations, round replacement behavior,
spreadsheet range handling, and conversion of mapped values into normalized round and hole data.
They do not require Google credentials or make live spreadsheet requests.

## Current functionality

The app stores golf rounds in a local SQLite database at
`%LOCALAPPDATA%\GolfStatistics\golf-statistics.db`. A new database starts without downloaded
rounds and persists between app launches. The 11 spreadsheet links supplied for this project are
preconfigured when the database is first created. Add or remove spreadsheet links in the app;
removing a link does not remove rounds already stored locally.

Select **Import / refresh all** to read every configured workbook. The app uses that workbook's
`SheetInfo` mappings, imports tabs matching the player-initials-and-round-number pattern, and
normalizes mapped data into consistent round and hole records. Same-day rounds for a player are
numbered by the numeric suffix in the tab name, then alphabetically. The rounds list and hole data
remain available offline after import.

Imports continue past individual round failures and save successful rounds; failed rounds are
reported and can be retried on a later import. New rounds are appended. If a source round differs
from local data, the app opens a separate review with field-level differences. Local data is kept
unless the user explicitly replaces selected changed rounds or chooses **Replace all changed**.
Google Sheets access is read-only. Existing JSON snapshots from earlier app versions are not
imported or deleted.

The OAuth token, database, workbook list, and remembered client-secrets path are stored under
`%LOCALAPPDATA%\GolfStatistics` (including the `oauth` subdirectory for the token).

## Google Sheets setup

To retrieve the spreadsheets:

1. Enable the Google Sheets API in a Google Cloud project.
2. Create an OAuth client ID for a Desktop app and download its client-secrets JSON file.
3. Click **Import / refresh all** and select that JSON file when prompted. Keep the file outside the
   repository.
4. Ensure the Google account used at sign-in has access to each workbook. The app remembers the
   selected file path locally; alternatively, set `GOOGLE_OAUTH_CLIENT_SECRETS` to override it.

The first import opens Google sign-in. Later imports reuse the saved token unless it is no longer
valid. The app requests read-only Google Sheets access and does not modify source workbooks.

## Golf data organization and goals

The source data is in restricted Google Drive spreadsheets owned and managed by the user. The app
only reads spreadsheet data; it never modifies the spreadsheets. Users manually fetch data into
the local database. New rounds are appended, and changes to existing rounds are shown for
inspection before local data can be replaced.

There is one spreadsheet per calendar year and one sheet per player's round. Round sheet names
follow the pattern `XX #` (player initials and round number), but the number may not reliably
identify the round. Layouts differ between years, so use each workbook's `SheetInfo` sheet to
locate data in its round sheets rather than assuming fixed cell positions.

The fields listed in `SheetInfo` are Player, Date, HCP, Course, Tee, Slope Rating, Course Rating,
Course Par, Hole Index, Hole Distance, Hole Par, Strokes, Score, Points, Putts, Bunker, Penalty,
Teeshot left, Teeshot short, Teeshot hit, Teeshot long, Teeshot right, and Comments. Round sheets
may contain additional information; calculate other values when possible.
