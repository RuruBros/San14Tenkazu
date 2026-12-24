using W = System.Windows;
using WC = System.Windows.Controls;
using M = System.Windows.Media;
using T = San14Tenkazu.L.Compatibility;

namespace San14Tenkazu;

internal sealed record CompatibilityRow(string Name, string Status, string Detail);

internal sealed partial class EditorWindow
{
    private PlateButton BuildCompatibilityMenu()
    {
        var button = new PlateButton(T.ReviewTitle);
        button.Click += () =>
        {
            var window = new CompatibilityWindow(game?.ExeHash ?? automaticGameFailure?.ExeHash, CompatibilityRows(), game?.ReadOnly == true) { Owner = this };
            window.ShowDialog();
        };
        return button;
    }

    private IEnumerable<CompatibilityRow> CompatibilityRows()
    {
        if (game is not { } identity || snapshot is null || layoutRecovering)
        {
            yield return new(T.ReviewRead, T.Awaiting, compatibilityNotice ?? L.Connection.SessionWaiting);
            yield break;
        }
        yield return new(T.ReviewRead, T.Allowed, identity.Edition is not null ? T.Registered : T.ReviewRead);
        if (identity.Edition is not null)
        {
            yield return new(T.DataEdits, writesAllowed && unavailableFields is not { Count: > 0 } ? T.Registered : T.Limited,
                unavailableFields is { Count: > 0 } missing ? string.Join(", ", missing.Select(f => f.Label).Distinct()) : T.RegisteredHint);
            foreach (var (feature, table) in CompatibilityReview.Rules)
                yield return RuleRow(feature, table, CompatibilityHold.None);
            yield return new(T.Extra, T.Registered, T.RegisteredHint);
            foreach (var row in AdvancedRows()) yield return row;
            yield break;
        }
        if (compatibilityReview is not { } review)
        {
            yield return new(T.DataEdits, T.Held, compatibilityNotice ?? T.Awaiting);
            yield return new(T.RuleGroups, T.Held, compatibilityNotice ?? T.Awaiting);
        }
        else
        {
            foreach (var group in CompatibilityReview.Fields.GroupBy(f => f.Record))
            {
                string name = group.Key switch
                {
                    RecordKind.City => T.FieldCity, RecordKind.County => T.FieldCounty,
                    RecordKind.Building => T.FieldBuilding, RecordKind.Gate => T.FieldGate,
                    RecordKind.Unit => T.FieldUnit, RecordKind.Officer => T.FieldOfficer,
                    _ => T.DataEdits
                };
                foreach (var part in group.GroupBy(f => review.FieldResults[f]))
                {
                    string FieldName(FieldDef f) => f == CityFields.Durability ? T.FieldCity :
                        f == GateFields.Durability ? T.FieldGate : f == FacilityFields.Durability ? L.Fields.Durability : f.Label;
                    string labels = string.Join(" · ", part.Select(FieldName).Distinct());
                    yield return new(name, part.Key == CompatibilityHold.None ? T.Allowed : T.Held,
                        labels + "\n" + Reason(part.Key));
                }
            }
            foreach (var (feature, table) in CompatibilityReview.Rules)
                yield return RuleRow(feature, table, review.RuleResults[feature]);
        }
        yield return new(T.Extra, T.Held, T.ExtraHint);
        foreach (var row in AdvancedRows()) yield return row;
    }

    private CompatibilityRow RuleRow(GameFeature feature, string table, CompatibilityHold reason)
    {
        string name = feature switch
        {
            GameFeature.RuleTables => T.FormationGroup, GameFeature.Tactics => T.TacticsGroup,
            GameFeature.Policies => T.PoliciesGroup, GameFeature.Offices => T.OfficesGroup,
            GameFeature.Ranks => T.RanksGroup, GameFeature.Doctrines => T.DoctrinesGroup,
            _ => throw new ArgumentOutOfRangeException(nameof(feature))
        };
        if (reason != CompatibilityHold.None)
            return new(name, T.Held, reason == CompatibilityHold.Table ? compatibilityReview?.RuleError ?? T.NoTable : Reason(reason));
        if (!VisibleRules().Has(table) || ruleKept?.Profile?.Table(table) is null)
            return new(name, T.Awaiting, string.IsNullOrEmpty(ruleNotice) ? T.WaitingTable : ruleNotice);
        return new(name, T.Allowed, compatibilityReview is null ? T.RegisteredHint : T.Passed);
    }

    private static string Reason(CompatibilityHold hold) => hold switch
    {
        CompatibilityHold.Code => T.NoCode, CompatibilityHold.Sample => T.NoSample,
        CompatibilityHold.Curve => T.CurveUnknown, CompatibilityHold.Checks => T.NoChecks,
        CompatibilityHold.Table => T.NoTable, _ => T.Passed
    };
}

internal sealed class CompatibilityWindow : W.Window
{
    internal CompatibilityWindow(string? exeHash, IEnumerable<CompatibilityRow> rows, bool restricted)
    {
        Title = T.ReviewTitle;
        Width = 740; Height = 610; MinWidth = 520; MinHeight = 320;
        WindowStartupLocation = W.WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = CardSkin.Parchment; Foreground = CardSkin.Ink; FontFamily = CardSkin.Font; FontSize = 14;
        var panel = new WC.DockPanel { Margin = new W.Thickness(18) };
        Content = panel;
        var heading = new WC.TextBlock { Text = T.ReviewHint + (restricted ? "\n" + T.DirectOnly : ""),
            TextWrapping = W.TextWrapping.Wrap, Margin = new W.Thickness(0, 0, 0, 10), LineHeight = 22 };
        WC.DockPanel.SetDock(heading, WC.Dock.Top); panel.Children.Add(heading);
        var footer = new WC.DockPanel { Margin = new W.Thickness(0, 12, 0, 0) };
        var close = new PlateButton(L.Window.Close, primary: true);
        close.Click += () => Close();
        WC.DockPanel.SetDock(close, WC.Dock.Right); footer.Children.Add(close);
        if (exeHash is not null) footer.Children.Add(new WC.TextBlock { Text = "SHA-256  " + exeHash[..Math.Min(12, exeHash.Length)],
            ToolTip = exeHash, VerticalAlignment = W.VerticalAlignment.Center });
        WC.DockPanel.SetDock(footer, WC.Dock.Bottom); panel.Children.Add(footer);
        var grid = new WC.Grid();
        grid.ColumnDefinitions.Add(new() { Width = new W.GridLength(130) });
        grid.ColumnDefinitions.Add(new() { Width = new W.GridLength(116) });
        grid.ColumnDefinitions.Add(new());
        void Add(CompatibilityRow item, bool header = false)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new() { Height = W.GridLength.Auto });
            string[] cells = [item.Name, item.Status, item.Detail];
            for (int column = 0; column < cells.Length; column++)
            {
                var text = new WC.TextBlock { Text = cells[column], TextWrapping = W.TextWrapping.Wrap,
                    Padding = new W.Thickness(7, 8, 7, 8), LineHeight = 20,
                    FontWeight = header || column == 1 ? W.FontWeights.SemiBold : W.FontWeights.Normal,
                    Foreground = column != 1 ? CardSkin.Ink : item.Status == T.Allowed ? M.Brushes.DarkGreen :
                        item.Status == T.Held ? M.Brushes.Maroon : CardSkin.Ink };
                var cell = new WC.Border { BorderBrush = CardSkin.Rule, BorderThickness = new W.Thickness(0, 0, 0, header ? 2 : 0.5), Child = text };
                WC.Grid.SetColumn(cell, column); WC.Grid.SetRow(cell, row); grid.Children.Add(cell);
            }
        }
        Add(new(T.ReviewField, T.ReviewState, T.ReviewDetail), true);
        foreach (var row in rows) Add(row);
        panel.Children.Add(new WC.ScrollViewer { VerticalScrollBarVisibility = WC.ScrollBarVisibility.Auto, Content = grid });
    }
}
