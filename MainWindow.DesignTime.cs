using Microsoft.UI.Xaml.Controls;

namespace GolfStatistics;

public sealed partial class MainWindow
{
#pragma warning disable CS0649
    private Grid RootGrid = null!;
    private TextBlock TitleTextBlock = null!;
    private TextBox SummaryTextBox = null!;
    private Button RetrieveButton = null!;
    private TextBlock StatusTextBlock = null!;
    private Grid RoundDataGrid = null!;
#pragma warning restore CS0649

    public void InitializeComponent()
    {
    }
}
