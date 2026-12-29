using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Series;

namespace RailNow;

public static class Charts
{
    public static PlotModel Create(List<Train> trains, bool ranking)
    {
        var model = new PlotModel
        {
            DefaultFont = "Microsoft JhengHei UI", DefaultFontSize = 13,
            TextColor = OxyColor.Parse("#3D5769"), PlotAreaBorderThickness = new OxyThickness(0),
            Padding = new OxyThickness(0, 3, 12, 1)
        };
        var names = new CategoryAxis
        {
            Position = AxisPosition.Left, TickStyle = TickStyle.None, AxisTickToLabelDistance = 12,
            GapWidth = .65, IsZoomEnabled = false, IsPanEnabled = false
        };
        var values = new List<(string Label, int Amount, string Color)>();
        if (ranking)
        {
            foreach (var t in trains.Where(t => t.Delay > 0).OrderByDescending(t => t.Delay).Take(5))
                values.Add(($"{t.Number} 次   往{t.Destination}", t.Delay!.Value, t.Delay >= 5 ? "#DD6638" : "#F29B46"));
        }
        else
        {
            values.Add(("準點", trains.Count(t => t.Delay == 0), "#009881"));
            values.Add(("誤點 1–4 分", trains.Count(t => t.Delay is > 0 and < 5), "#F4AE53"));
            values.Add(("誤點 5–9 分", trains.Count(t => t.Delay is >= 5 and < 10), "#E57738"));
            values.Add(("誤點 10 分以上", trains.Count(t => t.Delay >= 10), "#D9574B"));
            values.Add(("其他 / 未回報", trains.Count(t => t.Delay == null), "#7997BD"));
        }
        int peak = values.Max(x => x.Amount);
        var axis = new LinearAxis
        {
            Position = AxisPosition.Bottom, Minimum = 0, Maximum = Math.Max(1.2, peak * 1.095),
            MajorStep = Math.Max(1, Math.Ceiling(peak / 7.0)), MajorGridlineColor = OxyColor.Parse("#E3EBF0"),
            MajorGridlineStyle = LineStyle.Solid, TickStyle = TickStyle.None,
            TextColor = OxyColor.Parse("#637B8B"), FontSize = 12, AxisTickToLabelDistance = 5
        };
        model.Axes.Add(names);
        model.Axes.Add(axis);
        var bars = new BarSeries();
        foreach (var value in values.AsEnumerable().Reverse())
        {
            model.Annotations.Add(new TextAnnotation
            {
                Text = value.Amount.ToString(), StrokeThickness = 0, Padding = new OxyThickness(0),
                TextHorizontalAlignment = HorizontalAlignment.Left, TextVerticalAlignment = VerticalAlignment.Middle,
                TextPosition = new DataPoint(value.Amount + axis.Maximum * .009, names.Labels.Count)
            });
            names.Labels.Add(value.Label);
            bars.Items.Add(new BarItem(value.Amount) { Color = OxyColor.Parse(value.Color) });
        }
        model.Series.Add(bars);
        return model;
    }
}
