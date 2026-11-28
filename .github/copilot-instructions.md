# GolfStatistics project context

GolfStatistics is a C#/.NET Windows desktop application with a WinUI 3 user interface for collecting golf-round data from Google Drive and presenting raw data, statistics, and diagrams for multiple players and courses.

## Working in this repository

- The user's preferred working folder is `F:\Utveckling\GolfStatistics` for single-task work.
- If tasks need to run concurrently, keep their changes isolated; once work is complete and approved, integrate or merge the approved changes into the user's preferred folder.
- Always respect the workspace and branch assigned to the current session. In an isolated worktree session, do not bypass that isolation by writing directly to the main checkout.
- Commit each completed, coherent change so the history clearly shows what changed and makes individual changes easy to inspect or revert. When a request contains multiple distinct changes, make a separate commit for each step when practical; otherwise, use a single commit for the related work.
- Never rewrite existing commit history (including amending, rebasing, or squashing commits) unless the user explicitly asks you to.

## Spreadsheet source and synchronization

- The source data is in restricted Google Drive spreadsheets owned and managed by the user.
- The application only fetches spreadsheet data; it must not modify the spreadsheets.
- Support manually fetching data into local storage and appending new data to existing local data.
- Prefer allowing users to compare local data with the spreadsheets, inspect differences, and choose whether to overwrite local data. Never overwrite local data as an implicit side effect of comparison or fetching.

## Workbook organization and data

- There is one spreadsheet per calendar year and one sheet per player's round.
- Round sheet names use the pattern `XX #` (player initials and round number), but the number may not reliably identify the round.
- Sheet layouts differ between years. Each year's spreadsheet has a `SheetInfo` sheet describing where the data is located in its round sheets. Use that metadata rather than assuming fixed cell positions or identical layouts across years.
- The fields listed in `SheetInfo` are: Player, Date, HCP, Course, Tee, Slope Rating, Course Rating, Course Par, Hole Index, Hole Distance, Hole Par, Strokes, Score, Points, Putts, Bunker, Penalty, Teeshot left, Teeshot short, Teeshot hit, Teeshot long, Teeshot right, and Comments.
