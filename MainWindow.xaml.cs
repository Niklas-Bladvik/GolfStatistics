using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using System.Text;
using Windows.Storage.Pickers;
using Windows.Graphics;

namespace GolfStatistics;

public sealed partial class MainWindow : Window
{
    private const string SheetName = "NN 1";
    private const int WindowHeightPixels = 1300;
    private readonly SpreadsheetRoundReader _roundReader = new();

    public MainWindow()
    {
        InitializeComponent();

        TitleTextBlock.Text = $"2016 workbook - {SheetName}";
        var cachedRound = _roundReader.ReadLatestCachedRound(SheetName);
        DisplayRound(cachedRound);
        StatusTextBlock.Text = cachedRound is null
            ? "No downloaded round. Retrieve from Google to sign in and fetch it."
            : $"Showing the latest locally saved download from {cachedRound.RetrievedAt.ToLocalTime():g}.";
    }

    private async void RetrieveButton_Click(object sender, RoutedEventArgs args)
    {
        RetrieveButton.IsEnabled = false;
        StatusTextBlock.Text = "Retrieving from Google Sheets...";

        try
        {
            var clientSecretsPath = _roundReader.GetClientSecretsPath();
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
                    StatusTextBlock.Text = "Retrieval canceled.";
                    return;
                }

                clientSecretsPath = file.Path;
            }

            StatusTextBlock.Text = "Signing in and retrieving from Google Sheets...";
            var round = await _roundReader.RetrieveRoundAsync(SheetName, clientSecretsPath);
            DisplayRound(round);
            StatusTextBlock.Text = $"Round downloaded and saved locally at {round.RetrievedAt.ToLocalTime():g}.";
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"Retrieval failed: {exception.Message}";
        }
        finally
        {
            RetrieveButton.IsEnabled = true;
        }
    }

    private void DisplayRound(SpreadsheetRound? round)
    {
        if (round is null)
        {
            SummaryTextBox.Text = string.Empty;
            RoundDataGrid.Children.Clear();
            RoundDataGrid.ColumnDefinitions.Clear();
            RoundDataGrid.RowDefinitions.Clear();
            return;
        }

        var summary = new StringBuilder();
        foreach (var field in round.Fields.Where(field => field.Values.Count <= 1))
        {
            var value = field.Values.FirstOrDefault();
            summary.AppendLine($"{field.Name}: {(!string.IsNullOrWhiteSpace(value) ? value : "(blank)")}");
        }

        SummaryTextBox.Text = summary.ToString().TrimEnd();

        var columns = round.Fields.Where(field => field.Values.Count > 1).ToList();
        RoundDataGrid.Children.Clear();
        RoundDataGrid.ColumnDefinitions.Clear();
        RoundDataGrid.RowDefinitions.Clear();

        if (columns.Count == 0)
        {
            RoundDataGrid.Children.Add(new TextBlock
            {
                Text = "No repeated row data was mapped for this sheet.",
                Margin = new Thickness(8)
            });
            return;
        }

        var rowCount = columns.Max(field => field.Values.Count);
        RoundDataGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var columnIndex = 0; columnIndex < columns.Count; columnIndex++)
        {
            RoundDataGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        RoundDataGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
        {
            RoundDataGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        AddTableCell("#", 0, 0, isHeader: true);
        for (var columnIndex = 0; columnIndex < columns.Count; columnIndex++)
        {
            AddTableCell(columns[columnIndex].Name, 0, columnIndex + 1, isHeader: true);
        }

        for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
        {
            AddTableCell((rowIndex + 1).ToString(), rowIndex + 1, 0, isHeader: true);
            for (var columnIndex = 0; columnIndex < columns.Count; columnIndex++)
            {
                var values = columns[columnIndex].Values;
                var value = rowIndex < values.Count ? values[rowIndex] : string.Empty;
                AddTableCell(value, rowIndex + 1, columnIndex + 1);
            }
        }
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
