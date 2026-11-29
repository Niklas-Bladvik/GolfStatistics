using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using Windows.Storage.Pickers;
using Windows.Graphics;
using System.Globalization;

namespace GolfStatistics;

public sealed partial class MainWindow : Window
{
    private const int WindowHeightPixels = 1300;
    private readonly string _localDataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GolfStatistics");
    private readonly GolfStatisticsDatabase _database;
    private readonly SpreadsheetRoundImporter _importer;
    private readonly TextBox _workbookLinkTextBox = new();
    private readonly ListView _workbooksListView = new();
    private readonly ListView _roundsListView = new();
    private readonly Button _removeWorkbookButton = new();
    private readonly Button _cancelImportButton = new();
    private readonly ProgressBar _importProgressBar = new();
    private readonly TextBox _failuresTextBox = new();
    private CancellationTokenSource? _importCancellation;

    public MainWindow()
    {
        InitializeComponent();

        var databasePath = Path.Combine(_localDataDirectory, "golf-statistics.db");
        _database = new GolfStatisticsDatabase(databasePath);
        _importer = new SpreadsheetRoundImporter(_database);
        ConfigureBulkImportUi();
        RefreshWorkbookList();
        RefreshRoundList();
        TitleTextBlock.Text = "GolfStatistics - Local golf rounds";
        StatusTextBlock.Text = "Add or remove annual workbooks, then import or refresh all configured sources.";
    }

    private void ConfigureBulkImportUi()
    {
        RootGrid.RowDefinitions.Clear();
        foreach (var height in new[]
        {
            GridLength.Auto,
            GridLength.Auto,
            new GridLength(120),
            GridLength.Auto,
            new GridLength(180),
            GridLength.Auto,
            new GridLength(1, GridUnitType.Star),
            GridLength.Auto,
            GridLength.Auto
        })
        {
            RootGrid.RowDefinitions.Add(new RowDefinition { Height = height });
        }

        Grid.SetRow(TitleTextBlock, 0);
        Grid.SetRow(SummaryTextBox, 5);
        Grid.SetRow(RetrieveButton, 3);
        Grid.SetRow(StatusTextBlock, 7);
        var tableScrollViewer = RoundDataGrid.Parent as ScrollViewer
            ?? throw new InvalidOperationException("The round table is not hosted in a ScrollViewer.");
        Grid.SetRow(tableScrollViewer, 6);

        _workbookLinkTextBox.PlaceholderText = "Paste a Google Sheets link or spreadsheet ID";
        var addWorkbookButton = new Button { Content = "Add workbook" };
        addWorkbookButton.Click += AddWorkbookButton_Click;
        var inputGrid = new Grid { ColumnSpacing = 8 };
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(addWorkbookButton, 1);
        inputGrid.Children.Add(_workbookLinkTextBox);
        inputGrid.Children.Add(addWorkbookButton);
        Grid.SetRow(inputGrid, 1);
        RootGrid.Children.Add(inputGrid);

        _workbooksListView.DisplayMemberPath = nameof(WorkbookListEntry.DisplayText);
        var workbookGrid = new Grid { ColumnSpacing = 8 };
        workbookGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        workbookGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _removeWorkbookButton.Content = "Remove selected workbook";
        _removeWorkbookButton.VerticalAlignment = VerticalAlignment.Top;
        _removeWorkbookButton.Click += RemoveWorkbookButton_Click;
        Grid.SetColumn(_removeWorkbookButton, 1);
        workbookGrid.Children.Add(_workbooksListView);
        workbookGrid.Children.Add(_removeWorkbookButton);
        Grid.SetRow(workbookGrid, 2);
        RootGrid.Children.Add(workbookGrid);

        RetrieveButton.Content = "Import / refresh all";
        _cancelImportButton.Content = "Cancel";
        _cancelImportButton.IsEnabled = false;
        _cancelImportButton.Click += CancelImportButton_Click;
        _importProgressBar.Width = 300;
        _importProgressBar.Height = 24;
        _importProgressBar.Minimum = 0;
        _importProgressBar.Maximum = 100;
        _importProgressBar.Value = 0;
        var importControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };
        importControls.Children.Add(RetrieveButton);
        importControls.Children.Add(_cancelImportButton);
        importControls.Children.Add(_importProgressBar);
        Grid.SetRow(importControls, 3);
        RootGrid.Children.Add(importControls);

        _roundsListView.DisplayMemberPath = nameof(RoundListEntry.DisplayText);
        _roundsListView.Header = "Saved rounds";
        _roundsListView.SelectionChanged += RoundsListView_SelectionChanged;
        Grid.SetRow(_roundsListView, 4);
        RootGrid.Children.Add(_roundsListView);

        _failuresTextBox.AcceptsReturn = true;
        _failuresTextBox.IsReadOnly = true;
        _failuresTextBox.TextWrapping = TextWrapping.Wrap;
        _failuresTextBox.MaxHeight = 120;
        ScrollViewer.SetVerticalScrollBarVisibility(_failuresTextBox, ScrollBarVisibility.Auto);
        Grid.SetRow(_failuresTextBox, 8);
        RootGrid.Children.Add(_failuresTextBox);
    }

    private void AddWorkbookButton_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            var spreadsheetId = ParseSpreadsheetId(_workbookLinkTextBox.Text);
            _database.AddWorkbook(new AnnualWorkbook(spreadsheetId));
            _workbookLinkTextBox.Text = string.Empty;
            RefreshWorkbookList();
            StatusTextBlock.Text = "Workbook added. Its existing local rounds, if any, were not changed.";
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"Could not add workbook: {exception.Message}";
        }
    }

    private async void RemoveWorkbookButton_Click(object sender, RoutedEventArgs args)
    {
        if (_workbooksListView.SelectedItem is not WorkbookListEntry workbook)
        {
            StatusTextBlock.Text = "Select a workbook to remove.";
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = "Remove workbook?",
            Content = "This removes the source from future imports. Round data already stored locally will remain.",
            PrimaryButtonText = "Remove workbook",
            CloseButtonText = "Keep workbook",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        _database.RemoveWorkbook(workbook.SpreadsheetId);
        RefreshWorkbookList();
        StatusTextBlock.Text = "Workbook removed from the import list. Its local round data was retained.";
    }

    private async void RetrieveButton_Click(object sender, RoutedEventArgs args)
    {
        if (_importCancellation is not null)
        {
            return;
        }

        string? clientSecretsPath;
        try
        {
            clientSecretsPath = _importer.GetClientSecretsPath();
            if (clientSecretsPath is null)
            {
                var picker = new FileOpenPicker();
                picker.FileTypeFilter.Add(".json");
                WinRT.Interop.InitializeWithWindow.Initialize(
                    picker,
                    WinRT.Interop.WindowNative.GetWindowHandle(this));

                var file = await picker.PickSingleFileAsync();
                if (file is null)
                {
                    StatusTextBlock.Text = "Import canceled before sign-in.";
                    return;
                }

                clientSecretsPath = file.Path;
            }
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"Could not select Google credentials: {exception.Message}";
            return;
        }

        _importCancellation = new CancellationTokenSource();
        RetrieveButton.IsEnabled = false;
        _cancelImportButton.IsEnabled = true;
        _failuresTextBox.Text = string.Empty;
        _importProgressBar.IsIndeterminate = true;
        StatusTextBlock.Text = "Signing in and preparing workbook imports...";

        try
        {
            var summary = await _importer.ImportAllAsync(
                _database.GetWorkbooks(),
                clientSecretsPath,
                progress =>
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        StatusTextBlock.Text = progress.Message;
                        if (progress.TotalRounds > 0)
                        {
                            _importProgressBar.IsIndeterminate = false;
                            _importProgressBar.Maximum = progress.TotalRounds;
                            _importProgressBar.Value = progress.CompletedRounds;
                        }
                    });
                },
                _importCancellation.Token);

            var replaced = await ReviewChangedRoundsAsync(summary.Changed);
            RefreshWorkbookList();
            RefreshRoundList();
            _failuresTextBox.Text = string.Join(
                Environment.NewLine,
                summary.Failures.Select(failure =>
                    $"{failure.Workbook}{(failure.Sheet is null ? string.Empty : $" / {failure.Sheet}")}: {failure.Message}"));
            StatusTextBlock.Text =
                $"Import finished: {summary.Added} added, {summary.Unchanged} unchanged, " +
                $"{summary.Changed.Count} changed, {replaced} replaced, {summary.Failures.Count} failed.";
        }
        catch (OperationCanceledException)
        {
            RefreshRoundList();
            StatusTextBlock.Text = "Import canceled. Successfully saved rounds remain in the database.";
        }
        catch (Exception exception)
        {
            RefreshRoundList();
            StatusTextBlock.Text = $"Import failed: {exception.Message}";
        }
        finally
        {
            RefreshRoundList();
            _importCancellation.Dispose();
            _importCancellation = null;
            RetrieveButton.IsEnabled = true;
            _cancelImportButton.IsEnabled = false;
            _importProgressBar.IsIndeterminate = false;
        }
    }

    private void CancelImportButton_Click(object sender, RoutedEventArgs args)
    {
        _importCancellation?.Cancel();
        StatusTextBlock.Text = "Canceling after the current request...";
    }

    private void RoundsListView_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_roundsListView.SelectedItem is RoundListEntry selected)
        {
            DisplayRound(_database.GetRound(selected.Id)?.Round);
        }
    }

    private async Task<int> ReviewChangedRoundsAsync(IReadOnlyList<ChangedGolfRound> changedRounds)
    {
        if (changedRounds.Count == 0)
        {
            return 0;
        }

        var entries = changedRounds.Select(round => new ChangedRoundListEntry(round)).ToList();
        var changesList = new ListView
        {
            ItemsSource = entries,
            DisplayMemberPath = nameof(ChangedRoundListEntry.DisplayText),
            SelectionMode = ListViewSelectionMode.Multiple,
            Height = 220
        };
        var details = new TextBox
        {
            AcceptsReturn = true,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 260,
            Text = "Select a changed round to inspect its field-level differences."
        };
        changesList.SelectionChanged += (_, _) =>
        {
            details.Text = changesList.SelectedItem is ChangedRoundListEntry entry
                ? string.Join(Environment.NewLine, entry.Change.Differences)
                : "Select a changed round to inspect its field-level differences.";
        };

        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = $"{changedRounds.Count} rounds differ from the spreadsheet. Review the differences before replacing local data."
        });
        content.Children.Add(changesList);
        content.Children.Add(details);

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = "Review changed rounds",
            Content = content,
            PrimaryButtonText = "Replace selected",
            SecondaryButtonText = "Replace all changed",
            CloseButtonText = "Keep local data",
            DefaultButton = ContentDialogButton.Close
        };
        dialog.PrimaryButtonClick += (_, eventArgs) =>
        {
            if (changesList.SelectedItems.Count == 0)
            {
                eventArgs.Cancel = true;
            }
        };

        var result = await dialog.ShowAsync();
        var selectedChanges = result switch
        {
            ContentDialogResult.Primary => changesList.SelectedItems
                .OfType<ChangedRoundListEntry>()
                .Select(entry => entry.Change)
                .ToList(),
            ContentDialogResult.Secondary => changedRounds.ToList(),
            _ => []
        };

        if (selectedChanges.Count == 0)
        {
            return 0;
        }

        _database.ReplaceRounds(selectedChanges);
        return selectedChanges.Count;
    }

    private void RefreshWorkbookList()
    {
        var workbooks = _database.GetWorkbooks()
            .Select(workbook => new WorkbookListEntry(
                workbook.SpreadsheetId,
                string.IsNullOrWhiteSpace(workbook.Title) ? workbook.SpreadsheetId : workbook.Title))
            .ToList();
        _workbooksListView.ItemsSource = workbooks;
        _removeWorkbookButton.IsEnabled = workbooks.Count > 0;
    }

    private void RefreshRoundList()
    {
        var rounds = _database.GetRoundSummaries()
            .Select(round => new RoundListEntry(
                round.Id,
                $"{round.Date:yyyy-MM-dd} - {round.Player} - Round {round.DailyRoundNumber} - " +
                $"{round.Course ?? "(course blank)"} ({round.WorkbookYear})"))
            .ToList();
        _roundsListView.Header = $"Saved rounds: {rounds.Count}";
        _roundsListView.ItemsSource = rounds;
    }

    private static string ParseSpreadsheetId(string? value)
    {
        var input = value?.Trim();
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new FormatException("Paste a Google Sheets URL or spreadsheet ID.");
        }

        var spreadsheetId = input;
        if (Uri.TryCreate(input, UriKind.Absolute, out var uri))
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var documentIndex = Array.IndexOf(segments, "d");
            var isSpreadsheetPath = documentIndex >= 1
                && string.Equals(segments[documentIndex - 1], "spreadsheets", StringComparison.OrdinalIgnoreCase);
            var isUserScopedSpreadsheetPath = documentIndex >= 3
                && string.Equals(segments[0], "spreadsheets", StringComparison.OrdinalIgnoreCase)
                && string.Equals(segments[1], "u", StringComparison.OrdinalIgnoreCase);
            if (!string.Equals(uri.Host, "docs.google.com", StringComparison.OrdinalIgnoreCase)
                || documentIndex < 0
                || documentIndex + 1 >= segments.Length
                || (!isSpreadsheetPath && !isUserScopedSpreadsheetPath))
            {
                throw new FormatException("The URL must be a Google Sheets document link.");
            }

            spreadsheetId = segments[documentIndex + 1];
        }

        if (spreadsheetId.Length < 20
            || spreadsheetId.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character != '-' && character != '_'))
        {
            throw new FormatException("The spreadsheet ID is not in a valid format.");
        }

        return spreadsheetId;
    }

    private void DisplayRound(GolfRound? round)
    {
        if (round is null)
        {
            SummaryTextBox.Text = string.Empty;
            RoundDataGrid.Children.Clear();
            RoundDataGrid.ColumnDefinitions.Clear();
            RoundDataGrid.RowDefinitions.Clear();
            return;
        }

        SummaryTextBox.Text = string.Join(Environment.NewLine, new[]
        {
            $"Player: {round.Player}",
            $"Date: {round.Date:yyyy-MM-dd} (round {round.DailyRoundNumber} that day)",
            $"Course: {round.Course ?? "(blank)"}",
            $"Tee: {round.Tee ?? "(blank)"}",
            $"Handicap: {round.Handicap?.ToString(CultureInfo.InvariantCulture) ?? "(blank)"}",
            $"Slope rating: {round.SlopeRating?.ToString(CultureInfo.InvariantCulture) ?? "(blank)"}",
            $"Course rating: {round.CourseRating?.ToString(CultureInfo.InvariantCulture) ?? "(blank)"}",
            $"Course par: {round.CoursePar?.ToString(CultureInfo.InvariantCulture) ?? "(blank)"}",
            $"Source: {round.SheetName}"
        });

        RoundDataGrid.Children.Clear();
        RoundDataGrid.ColumnDefinitions.Clear();
        RoundDataGrid.RowDefinitions.Clear();

        if (round.Holes.Count == 0)
        {
            RoundDataGrid.Children.Add(new TextBlock
            {
                Text = "No repeated row data was mapped for this sheet.",
                Margin = new Thickness(8)
            });
            return;
        }

        var headers = new[]
        {
            "#", "Index", "Distance", "Par", "Strokes", "Score", "Points", "Putts",
            "Bunker", "Penalty", "Tee left", "Tee short", "Tee hit", "Tee long",
            "Tee right", "Comments"
        };
        foreach (var _ in headers)
        {
            RoundDataGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        RoundDataGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var _ in round.Holes)
        {
            RoundDataGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var columnIndex = 0; columnIndex < headers.Length; columnIndex++)
        {
            AddTableCell(headers[columnIndex], 0, columnIndex, isHeader: true);
        }

        for (var rowIndex = 0; rowIndex < round.Holes.Count; rowIndex++)
        {
            var hole = round.Holes[rowIndex];
            var values = new string?[]
            {
                hole.HoleNumber.ToString(CultureInfo.InvariantCulture),
                hole.Index?.ToString(CultureInfo.InvariantCulture),
                hole.Distance?.ToString(CultureInfo.InvariantCulture),
                hole.Par?.ToString(CultureInfo.InvariantCulture),
                hole.Strokes?.ToString(CultureInfo.InvariantCulture),
                hole.Score?.ToString(CultureInfo.InvariantCulture),
                hole.Points?.ToString(CultureInfo.InvariantCulture),
                hole.Putts?.ToString(CultureInfo.InvariantCulture),
                hole.Bunker,
                hole.Penalty,
                hole.TeeshotLeft,
                hole.TeeshotShort,
                hole.TeeshotHit,
                hole.TeeshotLong,
                hole.TeeshotRight,
                hole.Comments
            };
            for (var columnIndex = 0; columnIndex < values.Length; columnIndex++)
            {
                AddTableCell(values[columnIndex] ?? string.Empty, rowIndex + 1, columnIndex);
            }
        }
    }

    private sealed record WorkbookListEntry(string SpreadsheetId, string DisplayText);

    private sealed record RoundListEntry(long Id, string DisplayText);

    private sealed record ChangedRoundListEntry(ChangedGolfRound Change)
    {
        public string DisplayText =>
            $"{Change.Incoming.Date:yyyy-MM-dd} - {Change.Incoming.Player} - " +
            $"Round {Change.Incoming.DailyRoundNumber} - {Change.Incoming.Course ?? "(course blank)"}";
    }

    private void AddTableCell(string text, int row, int column, bool isHeader = false)
    {
        var cell = new Border
        {
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.LightGray),
            BorderThickness = new Thickness(0, 0, 1, 1),
            Background = new SolidColorBrush(isHeader ? Microsoft.UI.Colors.DimGray : Microsoft.UI.Colors.White),
            Child = new TextBlock
            {
                Text = text,
                Padding = new Thickness(8, 5, 8, 5),
                FontWeight = isHeader ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = new SolidColorBrush(isHeader ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black)
            }
        };
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        RoundDataGrid.Children.Add(cell);
    }

    private void RootGrid_Loaded(object sender, RoutedEventArgs args)
    {
        ResizeWindowToTable();
    }

    private void RoundDataGrid_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        ResizeWindowToTable();
    }

    private void ResizeWindowToTable()
    {
        var xamlRoot = RoundDataGrid.XamlRoot;
        if (xamlRoot is null)
        {
            return;
        }

        RoundDataGrid.UpdateLayout();
        var rasterizationScale = xamlRoot.RasterizationScale;
        var tableWidthPixels = (int)Math.Ceiling((Math.Max(RoundDataGrid.ActualWidth, 800) + RootGrid.Padding.Left + RootGrid.Padding.Right) * rasterizationScale);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(
            WinRT.Interop.WindowNative.GetWindowHandle(this));
        var appWindow = AppWindow.GetFromWindowId(windowId);
        var size = new SizeInt32(Math.Max(tableWidthPixels, 1), WindowHeightPixels);

        if (appWindow.Size != size)
        {
            appWindow.Resize(size);
        }
    }
}
