using System;
using System.Linq;
using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using NINA.Core.Enum;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Interfaces.ViewModel;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.Interfaces.Mediator;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.SequenceItem.Imaging;
using NINA.Sequencer.Utility;
using NINA.WPF.Base.ViewModel;

namespace ArtTrail.SequenceTimeEstimate.Dockables {

    /// <summary>
    /// Dockable panel (Imaging tab) showing a live, best-effort estimate of the loaded Advanced
    /// Sequence's remaining duration and finish time. Recomputes on a 1s timer, so it tracks edits
    /// while building and counts down while running. The estimate is approximate: NINA deliberately
    /// provides no sequence end-time because conditional/variable operations can't be predicted, so
    /// this sums the predictable parts (Loop for Time Span durations, fixed-count exposures + download)
    /// plus tunable per-type overhead for autofocus / slew-and-center / filter changes.
    /// </summary>
    [Export(typeof(IDockableVM))]
    public class SequenceEtaDockable : DockableVM {

        private readonly ISequenceMediator sequenceMediator;
        private readonly ICameraMediator cameraMediator;
        private readonly DispatcherTimer timer;

        private bool running;
        private double downloadSeconds;

        [ImportingConstructor]
        public SequenceEtaDockable(
                IProfileService profileService,
                ISequenceMediator sequenceMediator,
                ICameraMediator cameraMediator) : base(profileService) {
            this.sequenceMediator = sequenceMediator;
            this.cameraMediator = cameraMediator;

            Title = "Sequence ETA";
            ImageGeometry = BuildClockIcon();

            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (s, e) => Recompute();
            timer.Start();
            Recompute();
        }

        // ── Bound display properties ─────────────────────────────────────────────────────────────
        private string stateText = "No sequence loaded";
        public string StateText { get => stateText; private set { stateText = value; RaisePropertyChanged(); } }

        private string remainingText = "--";
        public string RemainingText { get => remainingText; private set { remainingText = value; RaisePropertyChanged(); } }

        private string finishText = "--";
        public string FinishText { get => finishText; private set { finishText = value; RaisePropertyChanged(); } }

        private string currentText = "";
        public string CurrentText { get => currentText; private set { currentText = value; RaisePropertyChanged(); } }

        // ── Tunable overhead (seconds) ───────────────────────────────────────────────────────────
        private int autofocusSeconds = 120;
        public int AutofocusSeconds { get => autofocusSeconds; set { autofocusSeconds = value; RaisePropertyChanged(); Recompute(); } }

        private int slewCenterSeconds = 60;
        public int SlewCenterSeconds { get => slewCenterSeconds; set { slewCenterSeconds = value; RaisePropertyChanged(); Recompute(); } }

        private int filterChangeSeconds = 5;
        public int FilterChangeSeconds { get => filterChangeSeconds; set { filterChangeSeconds = value; RaisePropertyChanged(); Recompute(); } }

        // ── Core recompute ───────────────────────────────────────────────────────────────────────
        private void Recompute() {
            try {
                if (sequenceMediator == null || !sequenceMediator.Initialized) {
                    StateText = "No sequence loaded";
                    RemainingText = "--"; FinishText = "--"; CurrentText = "";
                    return;
                }

                var targets = sequenceMediator.GetAllTargetsInAdvancedSequence();
                var first = targets?.FirstOrDefault();
                if (first == null) {
                    StateText = "No targets in the advanced sequence";
                    RemainingText = "--"; FinishText = "--"; CurrentText = "";
                    return;
                }

                var root = ItemUtility.GetRootContainer(first.Parent);
                if (root == null) {
                    StateText = "Sequence root not found";
                    RemainingText = "--"; FinishText = "--"; CurrentText = "";
                    return;
                }

                running = sequenceMediator.IsAdvancedSequenceRunning();
                var dl = cameraMediator?.GetInfo()?.LastDownloadTime ?? -1;
                downloadSeconds = dl > 0 ? dl : 0;

                var total = EstimateContainer(root);
                var finish = DateTime.Now + total;

                StateText = running ? "Running" : "Ready";
                RemainingText = FormatDuration(total);
                FinishText = finish.ToString("ddd HH:mm");

                if (running) {
                    var cur = sequenceMediator.GetAdvancedSequencerCurrentRunningItems()?.FirstOrDefault();
                    CurrentText = cur != null ? $"Current: {cur.Name ?? cur.GetType().Name}" : "";
                } else {
                    CurrentText = "";
                }
            } catch {
                // Transient (tree being edited mid-walk); keep last values and try again next tick.
            }
        }

        private TimeSpan EstimateContainer(ISequenceContainer c) {
            TimeSpan body = TimeSpan.Zero;
            foreach (var item in c.Items.ToList()) {
                body += EstimateItem(item);
            }

            var conditions = (c as SequenceContainer)?.Conditions;
            var tsc = conditions?.OfType<TimeSpanCondition>().FirstOrDefault();
            if (tsc != null) {
                // Time-bounded block: wall-clock is the timespan itself (the body just fills it).
                if (running && c.Status == SequenceEntityStatus.RUNNING) {
                    var r = tsc.RemainingTime;
                    return r > TimeSpan.Zero ? r : TimeSpan.Zero;
                }
                return new TimeSpan(tsc.Hours, tsc.Minutes, tsc.Seconds);
            }

            var lc = conditions?.OfType<LoopCondition>().FirstOrDefault();
            if (lc != null) {
                int remaining = Math.Max(0, lc.Iterations - lc.CompletedIterations);
                return TimeSpan.FromTicks(body.Ticks * remaining);
            }

            return body;
        }

        private TimeSpan EstimateItem(ISequenceItem item) {
            switch (item.Status) {
                case SequenceEntityStatus.FINISHED:
                case SequenceEntityStatus.SKIPPED:
                case SequenceEntityStatus.FAILED:
                case SequenceEntityStatus.DISABLED:
                    return TimeSpan.Zero;
            }

            if (item is ISequenceContainer c) {
                return EstimateContainer(c);
            }

            if (item is TakeExposure te) {
                double s = te.ExposureTime + downloadSeconds;
                return TimeSpan.FromSeconds(Math.Max(0, s));
            }

            double overhead = OverheadByType(item.GetType().Name);
            if (overhead > 0) {
                return TimeSpan.FromSeconds(overhead);
            }

            return item.GetEstimatedDuration();
        }

        private double OverheadByType(string typeName) {
            if (typeName.Contains("Autofocus")) return AutofocusSeconds;       // RunAutofocus
            if (typeName.Contains("Center")) return SlewCenterSeconds;         // Center, CenterAndRotate
            if (typeName.Contains("SlewAndCenter")) return SlewCenterSeconds;
            if (typeName.Contains("Slew")) return 30;                          // SlewScopeToRaDec etc.
            if (typeName.Contains("SwitchFilter")) return FilterChangeSeconds;
            if (typeName.Contains("SynchronizeDome")) return 10;
            if (typeName.Contains("Park")) return 30;                          // ParkDome, ParkScope
            if (typeName.Contains("CoolCamera")) return 60;
            if (typeName.Contains("WarmCamera")) return 60;
            if (typeName.Contains("Dither")) return 5;
            if (typeName.Contains("SetSwitchValue")) return 2;
            if (typeName.Contains("Solve")) return 30;                         // SolveAndSync, SolveAndRotate
            return 0;
        }

        private static string FormatDuration(TimeSpan t) {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            int h = (int)t.TotalHours;
            int m = t.Minutes;
            return h > 0 ? $"{h}h {m:00}m" : $"{m}m";
        }

        private static GeometryGroup BuildClockIcon() {
            var g = new GeometryGroup { FillRule = FillRule.EvenOdd };
            g.Children.Add(new EllipseGeometry(new Point(12, 12), 11, 11));   // outer
            g.Children.Add(new EllipseGeometry(new Point(12, 12), 8.5, 8.5)); // inner (ring via even-odd)
            g.Children.Add(Geometry.Parse("M 11,5 L 13,5 L 13,12 L 17,12 L 17,14 L 11,14 Z")); // hands
            g.Freeze();
            return g;
        }

        public void Dispose() {
            timer?.Stop();
        }
    }
}
