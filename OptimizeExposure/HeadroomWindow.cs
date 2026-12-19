using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ArtTrail.OptimizeExposure {

    /// <summary>
    /// 1.3.3: the instruction's Headroom button. A small window that draws the headroom picture for THIS
    /// instruction:
    ///  - Preview: from the instruction's settings, an example "seeing now" the user can edit, and the real
    ///    airmass of the target block's coordinates right now (site from the NINA profile). Redraws when a
    ///    setting changes, and every minute (airmass moves).
    ///  - Last run: what the last run measured on its final test frame, plus a per-pass table (seeing,
    ///    peak, worst case). Kept while NINA is open.
    /// One window per instruction; pressing the button again brings it to the front.
    /// </summary>
    internal static class HeadroomWindow {
        private static readonly Dictionary<OptimizeExposureInstruction, Window> open = new();

        public static void Show(OptimizeExposureInstruction ins) {
            if (open.TryGetValue(ins, out var existing)) { existing.Activate(); return; }
            var view = new HeadroomView(ins);
            var win = new Window {
                Title = "Optimize Exposure - headroom",
                Content = new ScrollViewer { Content = view, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                Width = 1020, Height = 960, Background = HeadroomView.Bg,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = true
            };
            try { win.Owner = Application.Current?.MainWindow; } catch { /* optional */ }
            win.Closed += (_, _) => { view.Detach(); open.Remove(ins); };
            open[ins] = win;
            win.Show();
        }
    }

    internal sealed class HeadroomView : StackPanel {
        public static readonly Brush Bg = Frozen(Color.FromRgb(30, 34, 40));
        private static readonly Brush Fg = Frozen(Color.FromRgb(230, 230, 230));
        private static readonly Brush Dim = Frozen(Color.FromRgb(170, 170, 170));
        private static readonly Brush Head = Frozen(Color.FromRgb(140, 200, 255));
        private static readonly Brush Warn = Frozen(Color.FromRgb(255, 150, 40));
        private const double Font = 18;

        private readonly OptimizeExposureInstruction ins;
        private readonly RadioButton rbLast, rbPreview;
        private readonly StackPanel exampleRow;
        private readonly TextBox exampleBox;
        private readonly TextBlock header;
        private readonly HeadroomChart chart = new() { Height = 400, Margin = new Thickness(0, 6, 0, 6) };
        private readonly StackPanel lines = new();
        private readonly StackPanel passes = new();
        private readonly DispatcherTimer timer;
        private double exampleSeeing;

        public HeadroomView(OptimizeExposureInstruction ins) {
            this.ins = ins;
            Margin = new Thickness(20, 20, 20, 20);
            System.Windows.Documents.TextElement.SetForeground(this, Fg);
            System.Windows.Documents.TextElement.SetFontSize(this, Font);
            System.Windows.Documents.TextElement.SetFontFamily(this, new FontFamily("Segoe UI"));

            exampleSeeing = ins.LastRun?.Final?.SeeingNowArcsec is double s && s > 0 ? Math.Round(s, 1) : 3.0;

            rbLast = new RadioButton { Content = Txt("Last run (measured)"), Margin = new Thickness(0, 0, 24, 0), VerticalContentAlignment = VerticalAlignment.Center };
            rbPreview = new RadioButton { Content = Txt("Preview with this instruction's settings"), VerticalContentAlignment = VerticalAlignment.Center };
            rbLast.Checked += (_, _) => Redraw();
            rbPreview.Checked += (_, _) => Redraw();
            var modeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            modeRow.Children.Add(rbLast); modeRow.Children.Add(rbPreview);

            exampleBox = new TextBox { Text = exampleSeeing.ToString("0.0", CultureInfo.CurrentCulture), MinWidth = 70, FontSize = Font, TextAlignment = TextAlignment.Right, Margin = new Thickness(8, 0, 0, 0) };
            exampleBox.LostFocus += (_, _) => ReadExample();
            exampleBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ReadExample(); } };
            exampleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            exampleRow.Children.Add(new TextBlock { Text = "Example seeing now (\", one decimal):", VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Before a run the plugin has not measured tonight's seeing yet, so the picture uses this example. A run measures it on every test frame." });
            exampleRow.Children.Add(exampleBox);
            exampleRow.Children.Add(new TextBlock { Text = "  (a run measures the real value)", Foreground = Dim, VerticalAlignment = VerticalAlignment.Center });

            header = new TextBlock { FontSize = Font * 1.15, FontWeight = FontWeights.Bold, Foreground = Head, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };

            Children.Add(modeRow);
            Children.Add(header);
            Children.Add(exampleRow);
            Children.Add(chart);
            Children.Add(lines);
            Children.Add(passes);

            ins.PropertyChanged += OnSettingChanged;
            ins.LastRunChanged += OnLastRun;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            timer.Tick += (_, _) => { if (rbPreview.IsChecked == true) { Redraw(); } };
            timer.Start();

            if (ins.LastRun != null) { rbLast.IsChecked = true; } else { rbPreview.IsChecked = true; }
            Redraw();
        }

        public void Detach() {
            ins.PropertyChanged -= OnSettingChanged;
            ins.LastRunChanged -= OnLastRun;
            timer.Stop();
        }

        private void OnSettingChanged(object? s, PropertyChangedEventArgs e) => Dispatcher.BeginInvoke((Action)Redraw);
        private void OnLastRun() => Dispatcher.BeginInvoke((Action)(() => { rbLast.IsChecked = true; Redraw(); }));

        private void ReadExample() {
            if (double.TryParse(exampleBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && v > 0 && v < 30) {
                exampleSeeing = PluginSettings.RoundSeeing(v);
            }
            exampleBox.Text = exampleSeeing.ToString("0.0", CultureInfo.CurrentCulture);
            Redraw();
        }

        private void Redraw() {
            try {
                rbLast.IsEnabled = ins.LastRun != null;
                if (ins.LastRun == null && rbLast.IsChecked == true) { rbPreview.IsChecked = true; return; }
                lines.Children.Clear(); passes.Children.Clear();
                if (rbLast.IsChecked == true && ins.LastRun is LastRunInfo run) { DrawLastRun(run); } else { DrawPreview(); }
            } catch (Exception ex) {
                header.Text = "Could not draw the headroom picture: " + ex.Message;
            }
        }

        // ── Preview ──
        private void DrawPreview() {
            exampleRow.Visibility = Visibility.Visible;
            var (coords, filter) = ins.PreviewInputs();
            var hr = ins.ComputeHeadroomFor(exampleSeeing, coords, filter, DateTime.UtcNow);
            double target = Math.Clamp(ins.TargetFullWellPercent, 1, 95) / 100.0;
            header.Text = $"Preview: {ins.Parent?.Name ?? "this instruction"}" + (string.IsNullOrWhiteSpace(filter) ? "" : $" (filter {filter})") + $", at {DateTime.Now:HH:mm}";

            double now = target / hr.Total;
            chart.Set(new ChartModel(0, now, now * hr.Seeing, target, target, exampleSeeing, WidthAfter(hr, exampleSeeing),
                hr.Total, "Test frame (example)", hr.Seeing > 1.0001 ? SeeingLegend(hr, true) : null, hr.Airmass > 1.0001 ? AirmassLegend(hr) : null));

            AddLine(SeeingLine(hr, measured: false));
            AddLine(AirmassLine(hr, filter, coords != null));
            AddLine($"Headroom x{hr.Total:0.00} = seeing x{hr.Seeing:0.00} * airmass x{hr.Airmass:0.00}", bold: true);
            AddLine($"So the test frame should show a peak of about {now * 100:0}% of full well, and the worst case lands on your Target peak of {target * 100:0}%.");
            if (TargetPeakAdvice.IsHigh(ins.TargetFullWellPercent)) { AddLine("Target peak " + $"{ins.TargetFullWellPercent:0.#}% is high. " + TargetPeakAdvice.Text, warn: true); }
            AddLine("The picture shows the star's light above the sky. It redraws when you change a setting, and every minute (the airmass changes).", dim: true);
        }

        // ── Last run ──
        private void DrawLastRun(LastRunInfo run) {
            exampleRow.Visibility = Visibility.Collapsed;
            header.Text = $"Last run {run.When:HH:mm}: {run.Target}" + (string.IsNullOrWhiteSpace(run.Filter) ? "" : $" ({run.Filter})") +
                          (run.SetExposure is double se ? $" - set {se:0.##} s" + (run.Converged ? "" : " (clamped at exposure limit)") : " - failed, seed exposure used") +
                          $", {run.Passes.Count} test frame" + (run.Passes.Count == 1 ? "" : "s");

            var last = run.Passes.LastOrDefault(p => p.Error == null);
            if (run.Final is HeadroomResult hr && last != null) {
                double total = hr.Total, P = last.PeakNowFrac, W = last.WorstFrac;
                double signal = total > 1.0001 ? (W - P) / (total - 1) : P, sky = Math.Max(0, P - signal);
                if (total <= 1.0001) { sky = 0; signal = P; }
                double seeingNow = hr.SeeingNowArcsec ?? exampleSeeing;
                chart.Set(new ChartModel(sky, P, sky + signal * hr.Seeing, W, run.TargetFrac, seeingNow, WidthAfter(hr, seeingNow),
                    total, $"Pass {last.Pass} (measured)", hr.Seeing > 1.0001 ? SeeingLegend(hr, false) : null, hr.Airmass > 1.0001 ? AirmassLegend(hr) : null));
                chart.Visibility = Visibility.Visible;
                AddLine(SeeingLine(hr, measured: true));
                AddLine(AirmassLine(hr, run.Filter, true));
                AddLine($"Headroom x{total:0.00} = seeing x{hr.Seeing:0.00} * airmass x{hr.Airmass:0.00}", bold: true);
                AddLine($"Pass {last.Pass} peak {P * 100:0}% of full well now, {W * 100:0}% worst case (Target peak {run.TargetFrac * 100:0}%).");
                if (!string.IsNullOrEmpty(run.CompWarning)) { AddLine(run.CompWarning!, warn: true); }
                AddLine("These are the values the run used. Settings changed since then do not change this picture - use Preview for that.", dim: true);
            } else {
                chart.Visibility = Visibility.Collapsed;
                AddLine("No test frame was measured, so there is no headroom picture for this run.");
                AddLine(run.Outcome, dim: true);
            }
            BuildPassTable(run);
        }

        private void BuildPassTable(LastRunInfo run) {
            passes.Children.Add(new TextBlock { Text = "Test frames (passes)", FontWeight = FontWeights.Bold, Foreground = Head, Margin = new Thickness(0, 12, 0, 4) });
            var g = new Grid();
            string[] heads = { "Pass", "Exposure", "Seeing (measured)", "Peak now", "Worst case", "Headroom" };
            foreach (var _ in heads) { g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); }
            g.RowDefinitions.Add(new RowDefinition());
            for (int c = 0; c < heads.Length; c++) { Cell(g, 0, c, heads[c], bold: true); }
            int r = 1;
            foreach (var p in run.Passes) {
                g.RowDefinitions.Add(new RowDefinition());
                Cell(g, r, 0, p.Pass.ToString(CultureInfo.CurrentCulture));
                Cell(g, r, 1, $"{p.ExposureSeconds:0.##} s");
                if (p.Error != null) {
                    var tb = Cell(g, r, 2, "failed: " + p.Error);
                    Grid.SetColumnSpan(tb, 4); tb.TextWrapping = TextWrapping.Wrap; tb.MaxWidth = 640;
                } else {
                    Cell(g, r, 2, p.SeeingArcsec is double s ? $"{s:0.0}\"" : "n/a");
                    Cell(g, r, 3, $"{p.PeakNowFrac * 100:0}%");
                    Cell(g, r, 4, $"{p.WorstFrac * 100:0}%");
                    Cell(g, r, 5, $"x{p.Headroom:0.00}");
                }
                r++;
            }
            passes.Children.Add(g);
            passes.Children.Add(new TextBlock { Text = "Kept while NINA is open. The headroom picture uses the last measured pass.", Foreground = Dim, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        }

        // ── Text helpers ──
        private static double WidthAfter(HeadroomResult hr, double seeingNow) => seeingNow / Math.Sqrt(Math.Max(1.0, hr.Seeing));

        private static string SeeingLegend(HeadroomResult hr, bool example) => hr.Mode == "Multiplier"
            ? $"Peak may rise x{hr.Seeing:0.00} (Multiplier)"
            : $"Seeing sharpens to {hr.BestSeeingArcsec:0.0}\"  ->  x{hr.Seeing:0.00}";

        private static string AirmassLegend(HeadroomResult hr) => $"...and lower airmass  ->  x{hr.Airmass:0.00}";

        private static string SeeingLine(HeadroomResult hr, bool measured) {
            string now = hr.SeeingNowArcsec is double s ? $"{s:0.0}\"" : "unknown";
            return hr.Mode switch {
                "Off" => "Seeing headroom: off (x1.00).",
                "Multiplier" => $"Seeing headroom: Multiplier mode, the peak may rise x{hr.Seeing:0.00}.",
                _ => hr.SeeingNowArcsec == null
                    ? "Seeing: could not be measured - none applied (x1.00)."
                    : hr.Seeing <= 1.0001
                        ? $"Seeing: {(measured ? "measured" : "example")} now {now}, already as sharp as Best seeing {hr.BestSeeingArcsec:0.0}\" - x1.00."
                        : $"Seeing: {(measured ? "measured" : "example")} now {now}  ->  Best seeing {hr.BestSeeingArcsec:0.0}\":  ({now.TrimEnd('"')} / {hr.BestSeeingArcsec:0.0})^2 = x{hr.Seeing:0.00}"
            };
        }

        private static string AirmassLine(HeadroomResult hr, string? filter, bool haveCoords) {
            if (hr.AirmassNow is double xn && hr.AirmassMin is double xm) {
                string k = hr.ExtinctionK is double kk ? $"k {kk:0.00}" + (string.IsNullOrWhiteSpace(filter) ? "" : $" ({filter})") : "";
                return xm >= xn - 1e-4
                    ? $"Airmass: {xn:0.00} now and not getting lower in the next {hr.LookAheadHours:0.#} h - x1.00."
                    : $"Airmass: {xn:0.00} now  ->  {xm:0.00} lowest in the next {hr.LookAheadHours:0.#} h, {k} = x{hr.Airmass:0.00}";
            }
            if (!haveCoords) { return "Airmass: no target coordinates here (needs a target block) - none applied."; }
            return "Airmass: " + hr.AirmassNote + ".";
        }

        private void AddLine(string text, bool bold = false, bool dim = false, bool warn = false) =>
            lines.Children.Add(new TextBlock {
                Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4),
                FontWeight = bold || warn ? FontWeights.Bold : FontWeights.Normal, Foreground = warn ? Warn : dim ? Dim : Fg
            });

        private static TextBlock Cell(Grid g, int r, int c, string text, bool bold = false) {
            var tb = new TextBlock { Text = text, Margin = new Thickness(0, 1, 26, 1), FontWeight = bold ? FontWeights.Bold : FontWeights.Normal };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, c); g.Children.Add(tb);
            return tb;
        }

        private static TextBlock Txt(string t) => new() { Text = t, FontSize = Font };
        private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    }

    /// <summary>Peaks are fractions of full well. Widths are FWHM in arcsec. Null legend = that step is not drawn.</summary>
    internal sealed record ChartModel(double Sky, double PeakNow, double PeakSeeing, double PeakWorst, double TargetFrac,
                                      double FwhmNow, double FwhmAfter, double Headroom,
                                      string NowLegend, string? SeeingLegend, string? AirmassLegend);

    /// <summary>Draws the headroom picture (same look as the Notes picture) from a <see cref="ChartModel"/>.</summary>
    internal sealed class HeadroomChart : FrameworkElement {
        private ChartModel? m;
        public void Set(ChartModel model) { m = model; InvalidateVisual(); }

        private static readonly Color Blue = Color.FromRgb(90, 180, 255), Purple = Color.FromRgb(200, 140, 255),
            Green = Color.FromRgb(80, 230, 120), Red = Color.FromRgb(255, 90, 90), Yellow = Color.FromRgb(255, 200, 69),
            Axis = Color.FromRgb(110, 110, 110), Text = Color.FromRgb(230, 230, 230);

        protected override void OnRender(DrawingContext dc) {
            if (m == null || ActualWidth < 200 || ActualHeight < 150) { return; }
            double L = 70, R = 20, T = 14, B = 44;
            double w = ActualWidth - L - R, h = ActualHeight - T - B;
            double yMax = Math.Max(110, m.PeakWorst * 100 * 1.1);
            double xHalf = Math.Max(2.5, 1.6 * m.FwhmNow);
            Point P(double x, double yPct) => new(L + (x + xHalf) / (2 * xHalf) * w, T + h - yPct / yMax * h);

            // axes
            var axisPen = new Pen(new SolidColorBrush(Axis), 1);
            dc.DrawRectangle(null, axisPen, new Rect(L, T, w, h));
            for (int y = 0; y <= (int)yMax; y += 20) {
                var p = P(-xHalf, y);
                Label(dc, $"{y}", new Point(L - 8, p.Y), 15, Text, alignRight: true, vCenter: true);
            }
            for (int x = -(int)Math.Floor(xHalf); x <= (int)Math.Floor(xHalf); x++) {
                var p = P(x, 0);
                Label(dc, x.ToString(CultureInfo.CurrentCulture), new Point(p.X, T + h + 4), 15, Text, center: true);
            }
            Label(dc, "Distance from the star's centre (arcsec)", new Point(L + w / 2, T + h + 22), 15, Text, center: true);
            var rot = new FormattedText("% of full well", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 15, new SolidColorBrush(Text), 1.0);
            dc.PushTransform(new RotateTransform(-90, 14, T + h / 2));
            dc.DrawText(rot, new Point(14 - rot.Width / 2, T + h / 2 - rot.Height / 2));
            dc.Pop();

            // full well and target lines
            var fw = P(xHalf, 100);
            dc.DrawLine(new Pen(new SolidColorBrush(Red), 2.5), new Point(L, fw.Y), new Point(L + w, fw.Y));
            Label(dc, "Full well - pixel saturates", new Point(L + w - 6, fw.Y - 22), 16, Red, alignRight: true);
            var tg = P(xHalf, m.TargetFrac * 100);
            dc.DrawLine(new Pen(new SolidColorBrush(Yellow), 1.5) { DashStyle = DashStyles.Dash }, new Point(L, tg.Y), new Point(L + w, tg.Y));
            Label(dc, $"Your Target peak ({m.TargetFrac * 100:0}%)", new Point(L + w - 6, tg.Y - 22), 16, Yellow, alignRight: true);

            // profiles (sky + star signal); peaks in % of full well
            double sky = m.Sky * 100;
            Curve(dc, P, xHalf, sky, m.PeakNow * 100, m.FwhmNow, Blue, fill: true);
            if (m.SeeingLegend != null) { Curve(dc, P, xHalf, sky, m.PeakSeeing * 100, m.FwhmAfter, Purple, fill: false); }
            if (m.AirmassLegend != null || m.SeeingLegend == null) { Curve(dc, P, xHalf, sky, m.PeakWorst * 100, m.FwhmAfter, Green, fill: false); }

            // headroom arrow
            if (m.Headroom > 1.0001) {
                var a0 = P(0, m.PeakNow * 100 + 1); var a1 = P(0, m.PeakWorst * 100 - 1);
                var pen = new Pen(new SolidColorBrush(Text), 2.5);
                if (a0.Y - a1.Y > 14) {
                    dc.DrawLine(pen, a0, a1);
                    dc.DrawLine(pen, a1, new Point(a1.X - 7, a1.Y + 12));
                    dc.DrawLine(pen, a1, new Point(a1.X + 7, a1.Y + 12));
                }
                var mid = P(0.15 * xHalf, (m.PeakNow + m.PeakWorst) * 50);
                Label(dc, $"headroom x{m.Headroom:0.00}", new Point(P(0.35 * xHalf, 0).X, mid.Y), 18, Text, bold: true, vCenter: true);
            }

            // legend (top left)
            double ly = T + 30;
            LegendRow(dc, L + 14, ref ly, Blue, $"{m.NowLegend}: peak {m.PeakNow * 100:0}%");
            if (m.SeeingLegend != null) { LegendRow(dc, L + 14, ref ly, Purple, $"{m.SeeingLegend} = {m.PeakSeeing * 100:0}%"); }
            if (m.AirmassLegend != null) { LegendRow(dc, L + 14, ref ly, Green, $"{m.AirmassLegend} = {m.PeakWorst * 100:0}%"); }
            else if (m.SeeingLegend == null) { LegendRow(dc, L + 14, ref ly, Green, $"Worst case = {m.PeakWorst * 100:0}% (no headroom)"); }
        }

        private static void Curve(DrawingContext dc, Func<double, double, Point> P, double xHalf, double sky, double peak, double fwhm, Color c, bool fill) {
            double sig = Math.Max(0.05, fwhm) / 2.3548, amp = Math.Max(0, peak - sky);
            var geo = new StreamGeometry();
            using (var g = geo.Open()) {
                const int N = 240;
                g.BeginFigure(P(-xHalf, fill ? 0 : sky + amp * Math.Exp(-xHalf * xHalf / (2 * sig * sig))), fill, false);
                if (fill) { g.LineTo(P(-xHalf, sky), true, false); }
                for (int i = 0; i <= N; i++) {
                    double x = -xHalf + 2 * xHalf * i / N;
                    g.LineTo(P(x, sky + amp * Math.Exp(-x * x / (2 * sig * sig))), true, false);
                }
                if (fill) { g.LineTo(P(xHalf, 0), true, false); }
            }
            geo.Freeze();
            var brush = new SolidColorBrush(c);
            dc.DrawGeometry(fill ? new SolidColorBrush(Color.FromArgb(46, c.R, c.G, c.B)) : null, null, geo);
            // stroke only the curve (not the fill's base)
            var line = new StreamGeometry();
            using (var g = line.Open()) {
                const int N = 240;
                for (int i = 0; i <= N; i++) {
                    double x = -xHalf + 2 * xHalf * i / N;
                    var p = P(x, sky + amp * Math.Exp(-x * x / (2 * sig * sig)));
                    if (i == 0) { g.BeginFigure(p, false, false); } else { g.LineTo(p, true, false); }
                }
            }
            line.Freeze();
            dc.DrawGeometry(null, new Pen(brush, 3), line);
        }

        private static void LegendRow(DrawingContext dc, double x, ref double y, Color c, string text) {
            dc.DrawLine(new Pen(new SolidColorBrush(c), 3), new Point(x, y + 11), new Point(x + 30, y + 11));
            Label(dc, text, new Point(x + 40, y), 16, Color.FromRgb(230, 230, 230));
            y += 26;
        }

        private static void Label(DrawingContext dc, string text, Point at, double size, Color c,
                                  bool alignRight = false, bool center = false, bool vCenter = false, bool bold = false) {
            var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
                size, new SolidColorBrush(c), 1.0);
            double x = alignRight ? at.X - ft.Width : center ? at.X - ft.Width / 2 : at.X;
            double y = vCenter ? at.Y - ft.Height / 2 : at.Y;
            dc.DrawText(ft, new Point(x, y));
        }
    }
}
