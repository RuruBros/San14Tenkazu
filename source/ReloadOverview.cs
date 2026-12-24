#if LOCAL_DEVELOPER
using T = San14Tenkazu.L.DeveloperUi;
using W = System.Windows;
using WC = System.Windows.Controls;

namespace San14Tenkazu;

internal sealed class ReloadOverview
{
    private static readonly int Total = DisasterTestWindow.ReloadKinds.Length + FeatureRecord.Kinds.Length;
    private readonly WC.TextBlock[,] cells = new WC.TextBlock[Total, 5];
    private readonly WC.Button[] clear = new WC.Button[Total];
    private readonly Dictionary<AdvancedTrial, WC.Button> recovery = [];
    internal event Action<AdvancedTrial>? RecoverSelected;
    internal void EnableRecovery(AdvancedTrial kind, bool enabled) => recovery[kind].IsEnabled = enabled;
    internal bool CanRecover(AdvancedTrial kind) => recovery.TryGetValue(kind, out var button) && button.IsEnabled;
    private int verifiedFeatures;
    internal event Action<int>? ClearSelected;
    internal bool CanClear(int index) => clear[index].IsEnabled;
    internal void EnableClear(int index, bool enabled) => clear[index].IsEnabled = enabled;
    internal void CountFeatures(int count) => verifiedFeatures = count;
    internal readonly WC.TabItem OverviewTab = new();
    internal readonly WC.TabControl Pages = new();
    internal string Text(int index, int column) => cells[index, column].Text;

    internal WC.TabControl Build(WC.TextBox log)
    {
        var grid = new WC.Grid { Margin = new W.Thickness(8) };
        foreach (int width in new[] { 3, 2, 2, 4, 3 })
            grid.ColumnDefinitions.Add(new() { Width = new W.GridLength(width, W.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = new W.GridLength(52) });
        grid.ColumnDefinitions.Add(new() { Width = new W.GridLength(52) });
        var names = T.ReloadChoices.Split('|').Concat(T.FeatureNames.Split('|')).ToArray();
        var headers = T.ReloadHeaders.Split('|');
        for (int row = 0; row <= names.Length; ++row)
        {
            grid.RowDefinitions.Add(new() { Height = W.GridLength.Auto });
            if (row > 0)
            {
                int index = row - 1;
                var button = clear[index] = new WC.Button
                {
                    Content = T.FeatureClear, ToolTip = names[index] + " · " + T.FeatureClear,
                    IsEnabled = false, Margin = new W.Thickness(2, 1, 2, 1)
                };
                button.Click += (_, _) => ClearSelected?.Invoke(index);
                WC.Grid.SetRow(button, row);
                WC.Grid.SetColumn(button, 5);
                grid.Children.Add(button);
                int feature = index - DisasterTestWindow.ReloadKinds.Length;
                if (feature >= 0 && FeatureRecord.Kinds[feature] is AdvancedTrial.Extension or AdvancedTrial.Runtime)
                {
                    var kind = FeatureRecord.Kinds[feature];
                    var restore = recovery[kind] = new WC.Button
                    {
                        Content = T.RecoverOwned, ToolTip = names[index] + " · " + T.RecoverConfirm,
                        IsEnabled = false, Margin = button.Margin
                    };
                    restore.Click += (_, _) => RecoverSelected?.Invoke(kind);
                    WC.Grid.SetRow(restore, row);
                    WC.Grid.SetColumn(restore, 6);
                    grid.Children.Add(restore);
                }
            }
            for (int column = 0; column < 5; ++column)
            {
                var text = new WC.TextBlock
                {
                    Text = row == 0 ? headers[column] : column == 0 ? names[row - 1] : T.ReloadPending,
                    TextWrapping = W.TextWrapping.Wrap,
                    Padding = new W.Thickness(6, 4, 6, 4),
                    FontWeight = row == 0 || column == 0 ? W.FontWeights.SemiBold : W.FontWeights.Normal,
                    Foreground = CardSkin.Ink,
                    Background = row % 2 == 0 ? CardSkin.Parchment : null
                };
                WC.Grid.SetColumn(text, column);
                WC.Grid.SetRow(text, row);
                grid.Children.Add(text);
                if (row > 0) cells[row - 1, column] = text;
            }
        }
        Pages.Items.Add(new WC.TabItem { Header = T.ReloadLogTab, Content = log });
        OverviewTab.Content = new WC.ScrollViewer
        {
            Content = grid, VerticalScrollBarVisibility = WC.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = WC.ScrollBarVisibility.Disabled
        };
        OverviewTab.ToolTip = T.ReloadHistory + "\n" + T.TransferHelp;
        Pages.Items.Add(OverviewTab);
        Pages.SelectedIndex = 0;
        Count(0);
        return Pages;
    }

    internal void Count(int verified) =>
        OverviewTab.Header = $"{T.FeatureOverview} · {verified + verifiedFeatures}/{Total}   {T.ReloadOverviewTab} · {verified}/{DisasterTestWindow.ReloadKinds.Length}";

    internal void Stored(int index, string status, DateTime? utc, string? source = null, bool previous = false)
    {
        cells[index, 4].Text = status;
        string? time = utc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        if (time is not null && source is not null)
            time += "\n" + (previous ? T.TransferPrior : T.TransferDirect) + "\n" + T.TransferSource + " " + source;
        cells[index, 4].ToolTip = time is not null && index >= DisasterTestWindow.ReloadKinds.Length
            ? time + "\n" + T.FeatureKept : time;
    }

    internal void Show(int index, string execution, string recovery, string status)
    {
        cells[index, 1].Text = execution;
        cells[index, 2].Text = recovery;
        cells[index, 3].Text = status;
    }
}
#endif
