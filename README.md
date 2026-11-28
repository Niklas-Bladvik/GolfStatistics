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

## Current functionality

**Current status:** The app is a proof of concept. It reads a round sheet using the cell mappings in the workbook's `SheetInfo` sheet and displays scalar fields with repeated hole data in a scrollable table; broader golf-data collection and statistics are not implemented yet.

The app currently loads the `NN 1` round from the 2016 workbook. On launch, it displays the latest locally saved download, if one is available. Select **Retrieve from Google** to sign in and fetch the round. The app reads `SheetInfo!A:B` to find each field's cell or range, then fetches the mapped ranges from the selected round sheet while preserving blank cells so hole values stay aligned. Round data appears in a dark-headed table with high-contrast body cells; the window adjusts to the table width and is 1300 pixels tall. Access is read-only and limited to Google Sheets. Each retrieval is saved as a separate JSON snapshot under `%LOCALAPPDATA%\GolfStatistics`; previous downloads are retained. Earlier snapshots that omitted blank row positions are not displayed, so retrieve the round again to create an aligned snapshot.

The OAuth token, downloaded round snapshots, and remembered client-secrets path are stored under `%LOCALAPPDATA%\GolfStatistics` (including the `oauth` subdirectory for the token). The latest downloaded round can be displayed without signing in or network access.

## Google Sheets setup

To retrieve the cell:

1. Enable the Google Sheets API in a Google Cloud project.
2. Create an OAuth client ID for a Desktop app and download its client-secrets JSON file.
3. Click **Retrieve from Google** and select that JSON file when prompted. Keep the file outside the repository.
4. Ensure the Google account used at sign-in has access to the workbook. The app remembers the selected file path locally; alternatively, set `GOOGLE_OAUTH_CLIENT_SECRETS` to override it.

The first retrieval opens Google sign-in. Later retrievals reuse the saved token unless it is no longer valid.

## Golf data organization and goals

The source data is in restricted Google Drive spreadsheets owned and managed by the user. The app must only read spreadsheet data, never modify the spreadsheets. The intended full-data workflow is to let users manually fetch data into local storage, append new data to existing local data, and compare local data with the spreadsheets. Any differences should be shown for inspection; local data should only be overwritten when the user explicitly chooses to do so.

There is one spreadsheet per calendar year and one sheet per player's round. Round sheet names follow the pattern `XX #` (player initials and round number), but the number may not reliably identify the round. Layouts differ between years, so use each workbook's `SheetInfo` sheet to locate data in its round sheets rather than assuming fixed cell positions.

The fields listed in `SheetInfo` are Player, Date, HCP, Course, Tee, Slope Rating, Course Rating, Course Par, Hole Index, Hole Distance, Hole Par, Strokes, Score, Points, Putts, Bunker, Penalty, Teeshot left, Teeshot short, Teeshot hit, Teeshot long, Teeshot right, and Comments. Round sheets may contain additional information; calculate other values when possible.
