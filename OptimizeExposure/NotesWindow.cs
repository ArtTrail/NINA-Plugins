using System;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArtTrail.OptimizeExposure {

    /// <summary>Minimal ICommand for the instruction's Notes button.</summary>
    public sealed class SimpleCommand : ICommand {
        private readonly Action _run;
        public SimpleCommand(Action run) { _run = run; }
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => _run();
    }

    /// <summary>
    /// Large-print window showing the plugin's notes. NINA draws the Plugins-page description in its own
    /// font, which a plugin cannot enlarge, so this shows the SAME text (read from the assembly's
    /// LongDescription, so the two never drift apart) at about twice NINA's normal size.
    /// Ctrl + mouse wheel zooms further.
    /// </summary>
    public static class NotesWindow {
        private const double BaseFont = 26;      // NINA's UI text is ~13 -> 2x
        private static Window? _open;

        public static void Show() {
            if (_open != null) { _open.Activate(); return; }

            string md = typeof(NotesWindow).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "LongDescription")?.Value ?? "(notes not found)";
            string ver = typeof(NotesWindow).Assembly.GetName().Version?.ToString(3) ?? "";

            var fg = new SolidColorBrush(Color.FromRgb(235, 235, 235));
            var head = new SolidColorBrush(Color.FromRgb(140, 200, 255));
            var doc = new FlowDocument {
                FontFamily = new FontFamily("Segoe UI"), FontSize = BaseFont, Foreground = fg,
                Background = new SolidColorBrush(Color.FromRgb(30, 32, 36)),
                PagePadding = new Thickness(30, 20, 30, 30), TextAlignment = TextAlignment.Left,
                LineHeight = BaseFont * 1.35
            };
            doc.Blocks.Add(new Paragraph(new Run($"Optimize Exposure for Photometry {ver} - notes")) {
                FontSize = BaseFont * 1.4, FontWeight = FontWeights.Bold, Foreground = head, Margin = new Thickness(0, 0, 0, 14)
            });

            foreach (var raw in md.Replace("\r", "").Split('\n')) {
                string line = raw.TrimEnd();
                if (line.Length == 0) { continue; }
                if (line.StartsWith("## ")) {
                    doc.Blocks.Add(Inline(line[3..], new Paragraph {
                        FontSize = BaseFont * 1.2, FontWeight = FontWeights.Bold, Foreground = head, Margin = new Thickness(0, 22, 0, 8)
                    }));
                    continue;
                }
                int indent = line.Length - line.TrimStart().Length;
                string t = line.TrimStart();
                var m = Regex.Match(t, @"^(\d+)\.\s+(.*)$");
                if (t.StartsWith("- ")) {
                    doc.Blocks.Add(Inline(t[2..], new Paragraph { Margin = new Thickness(BaseFont * (1.0 + indent / 2.0), 0, 0, 8), TextIndent = -BaseFont * 0.9 }, "•  "));
                } else if (m.Success) {
                    doc.Blocks.Add(Inline(m.Groups[2].Value, new Paragraph { Margin = new Thickness(BaseFont * 1.0, 0, 0, 8), TextIndent = -BaseFont * 0.9 }, m.Groups[1].Value + ".  "));
                } else {
                    doc.Blocks.Add(Inline(t, new Paragraph { Margin = new Thickness(0, 0, 0, 12) }));
                    // 1.3.3: the headroom illustration follows the paragraph that sums up headroom.
                    if (t.StartsWith("The plugin multiplies these into one headroom factor")) { AddPicture(doc, "OptimizeExposure.headroom.png", "Why the plugin leaves headroom"); }
                }
            }

            var viewer = new FlowDocumentScrollViewer {
                Document = doc, IsToolBarVisible = false, MinZoom = 50, MaxZoom = 300, Zoom = 100,
                Background = doc.Background, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            var win = new Window {
                Title = "Optimize Exposure - notes (Ctrl + mouse wheel to zoom)",
                Content = viewer, Width = 1150, Height = 900,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = doc.Background, ShowInTaskbar = true
            };
            try { win.Owner = Application.Current?.MainWindow; } catch { /* owner is optional */ }
            win.Closed += (_, _) => _open = null;
            _open = win;
            win.Show();
        }

        /// <summary>Adds an embedded picture to the notes. Click it to open it full size. Never fails the window.</summary>
        private static void AddPicture(FlowDocument doc, string resource, string title) {
            try {
                var bmp = LoadPicture(resource);
                if (bmp == null) { return; }
                var img = new Image {
                    Source = bmp, Stretch = Stretch.Uniform, MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Left,
                    Cursor = Cursors.Hand, ToolTip = "Click to open full size"
                };
                img.MouseLeftButtonUp += (_, _) => ShowFullSize(bmp, title);
                doc.Blocks.Add(new BlockUIContainer(img) { Margin = new Thickness(0, 4, 0, 4) });
                doc.Blocks.Add(new Paragraph(new Run("(click the picture to enlarge)")) {
                    FontSize = BaseFont * 0.65, Foreground = new SolidColorBrush(Color.FromRgb(170, 170, 170)), Margin = new Thickness(0, 0, 0, 14)
                });
            } catch { /* a missing picture must never stop the notes from opening */ }
        }

        private static BitmapImage? LoadPicture(string resource) {
            using var s = typeof(NotesWindow).Assembly.GetManifestResourceStream(resource);
            if (s == null) { return null; }
            var bmp = new BitmapImage();
            bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.StreamSource = s; bmp.EndInit(); bmp.Freeze();
            return bmp;
        }

        private static void ShowFullSize(BitmapSource bmp, string title) {
            var w = new Window {
                Title = title, Content = new Image { Source = bmp, Stretch = Stretch.Uniform },
                Width = bmp.PixelWidth + 40, Height = bmp.PixelHeight + 60,
                Background = new SolidColorBrush(Color.FromRgb(30, 34, 40)), WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            try { w.Owner = _open; } catch { }
            w.Show();
        }

        /// <summary>Adds text to a paragraph, rendering **bold** and *italic* spans.</summary>
        private static Paragraph Inline(string text, Paragraph p, string? prefix = null) {
            if (prefix != null) { p.Inlines.Add(new Run(prefix)); }
            foreach (Match m in Regex.Matches(text, @"\*\*(.+?)\*\*|\*(.+?)\*|([^*]+|\*)")) {
                if (m.Groups[1].Success) { p.Inlines.Add(new Bold(new Run(m.Groups[1].Value))); }
                else if (m.Groups[2].Success) { p.Inlines.Add(new Italic(new Run(m.Groups[2].Value))); }
                else { p.Inlines.Add(new Run(m.Groups[3].Value)); }
            }
            return p;
        }
    }
}
