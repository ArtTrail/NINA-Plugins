using System;
using System.Collections.Generic;
using System.Linq;
using NINA.Core.Enum;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.SequenceItem.FilterWheel;
using NINA.Sequencer.SequenceItem.Imaging;
using NINA.Sequencer.SequenceItem.Utility;

namespace ArtTrail.SequenceTimeEstimate.Dockables {

    /// <summary>Imaging time attributed to one filter (exposure + download), in first-seen order.</summary>
    public sealed class FilterEta {
        public string Filter { get; init; } = "";
        public double Frames { get; set; }
        public double Seconds { get; set; }
        /// <summary>True when part of this came from splitting a Loop for Time Span / Loop Until Time by share.</summary>
        public bool Approx { get; set; }
    }

    /// <summary>
    /// One target block (Deep Sky Object container) of the sequence. A block that runs more than once
    /// (inside a loop) is one row: Start = first run, End = last run, Duration = all runs added up.
    /// </summary>
    public sealed class TargetEta {
        public string Name { get; init; } = "";
        public bool Done { get; set; }
        public bool Running { get; set; }
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        /// <summary>Time spent inside the block (less than End − Start when a loop runs other blocks in between).</summary>
        public TimeSpan Duration { get; set; }
        /// <summary>True when the block sits in a Loop for Time Span / Loop Until Time, so its time is a share of that loop.</summary>
        public bool Approx { get; set; }
        public List<FilterEta> Filters { get; } = new();
        /// <summary>The sequence container this row is for; rows are merged by it.</summary>
        internal object? Source { get; init; }
    }

    /// <summary>
    /// Walks an Advanced Sequence tree on a simulated clock and works out when it ends, plus a
    /// start / end per target block and the imaging time per filter inside each target.
    /// No WPF here, so a test harness can drive it with real NINA sequence objects.
    /// </summary>
    public sealed class EtaWalker {

        public const int MaxSimulatedIterations = 10000;
        public const string UnknownFilter = "(current filter)";

        // Inputs
        public DateTime Now { get; init; }
        public bool SequenceRunning { get; init; }
        public double DownloadSeconds { get; init; }
        public Func<string, double> OverheadByType { get; init; } = _ => 0;
        /// <summary>Filter in the wheel when the walk starts; null when no wheel is connected.</summary>
        public string? StartFilter { get; init; }

        // Outputs
        public List<TargetEta> Targets { get; } = new();

        // Walk state
        private string currentFilter = UnknownFilter;
        private List<FilterEta>? acc;   // where exposures are counted right now (null = outside any target)
        private TargetEta? currentTarget;
        private List<TargetEta>? dryTargets;          // target rows found in the dry pass being run (null = record into Targets)
        private int dryDepth;                         // > 0 while simulating one pass to measure filter shares

        private bool Dry => dryDepth > 0;

        /// <summary>Finish time of the whole sequence. Fills <see cref="Targets"/>.</summary>
        public DateTime Walk(ISequenceContainer root) {
            Targets.Clear();
            currentFilter = string.IsNullOrWhiteSpace(StartFilter) ? UnknownFilter : StartFilter!;
            acc = null;
            currentTarget = null;
            dryTargets = null;
            dryDepth = 0;
            return AdvanceContainer(root, Now);
        }

        /// <summary>Clock time at which container <paramref name="c"/> finishes if it starts at <paramref name="t"/>.</summary>
        private DateTime AdvanceContainer(ISequenceContainer c, DateTime t) {
            var conditions = (c as SequenceContainer)?.Conditions;
            bool isRunning = !Dry && SequenceRunning && c.Status == SequenceEntityStatus.RUNNING;

            // Loop for Time Span: wall-clock is the span itself (the body just fills it).
            var tsc = conditions?.OfType<TimeSpanCondition>().FirstOrDefault();
            if (tsc != null) {
                TimeSpan span;
                if (isRunning) {
                    var r = tsc.RemainingTime;
                    span = r > TimeSpan.Zero ? r : TimeSpan.Zero;
                } else {
                    span = new TimeSpan(tsc.Hours, tsc.Minutes, tsc.Seconds);
                }
                SplitSpanByFilter(c, t, span);
                return t + span;
            }

            // Loop Until Time: runs until a clock time; nothing to do if we are already past it.
            var tc = conditions?.OfType<TimeCondition>().FirstOrDefault();
            if (tc != null) {
                var end = Now + tc.RemainingTime;
                if (end <= t) return t;
                SplitSpanByFilter(c, t, end - t);
                return end;
            }

            // Loop N times: run the body for each remaining iteration on the clock.
            var lc = conditions?.OfType<LoopCondition>().FirstOrDefault();
            if (lc != null) {
                int left = Dry ? lc.Iterations : lc.Iterations - lc.CompletedIterations;
                int remaining = Math.Min(MaxSimulatedIterations, Math.Max(0, left));
                for (int i = 0; i < remaining; i++) {
                    var next = AdvanceBody(c, t);
                    if (next <= t) break; // empty body: further passes add nothing
                    t = next;
                }
                return t;
            }

            return AdvanceBody(c, t);
        }

        /// <summary>
        /// A time-bounded loop doesn't say how many passes it makes, so simulate ONE pass of its body to
        /// get each filter's share of a pass, then scale that to the span. Approximate: the last pass is
        /// cut short by the clock, and the scaled frame counts are fractional.
        /// </summary>
        private void SplitSpanByFilter(ISequenceContainer c, DateTime t, TimeSpan span) {
            var outer = acc;
            var outerTargets = dryTargets;
            var pass = new List<FilterEta>();
            var passTargets = new List<TargetEta>();
            acc = pass;
            dryTargets = passTargets;
            dryDepth++;
            DateTime passEnd;
            try {
                passEnd = AdvanceBody(c, t);
            } finally {
                dryDepth--;
                acc = outer;
                dryTargets = outerTargets;
            }
            // currentFilter is left as it is after the pass: that is the filter the loop ends on.

            var passLen = passEnd - t;
            if (passLen <= TimeSpan.Zero || span <= TimeSpan.Zero) return;
            double factor = span.TotalSeconds / passLen.TotalSeconds;

            if (outer != null) {
                foreach (var f in pass) AddFilter(outer, f, factor, approx: true);
            }

            // Target blocks inside the loop: their share of the span, from the first pass to the loop's end.
            foreach (var r in passTargets) {
                var scaled = new TargetEta {
                    Name = r.Name,
                    Source = r.Source,
                    Done = r.Done,
                    Running = r.Running,
                    Start = r.Start,
                    End = t + span,
                    Duration = TimeSpan.FromSeconds(r.Duration.TotalSeconds * factor),
                    Approx = true,
                };
                foreach (var f in r.Filters) AddFilter(scaled.Filters, f, factor, approx: true);
                MergeTarget(outerTargets ?? Targets, scaled);
            }
        }

        private static void AddFilter(List<FilterEta> into, FilterEta f, double factor, bool approx) {
            var b = Bucket(into, f.Filter);
            b.Frames += f.Frames * factor;
            b.Seconds += f.Seconds * factor;
            b.Approx |= approx || f.Approx;
        }

        /// <summary>Add a row, or fold it into the row already there for the same block (block inside a loop).</summary>
        private static void MergeTarget(List<TargetEta> list, TargetEta row) {
            var have = list.Find(x => ReferenceEquals(x.Source, row.Source));
            if (have == null) {
                list.Add(row);
                return;
            }
            if (row.End > have.End) have.End = row.End;
            have.Duration += row.Duration;
            have.Done &= row.Done;
            have.Running |= row.Running;
            have.Approx |= row.Approx;
            foreach (var f in row.Filters) AddFilter(have.Filters, f, 1.0, approx: false);
        }

        private DateTime AdvanceBody(ISequenceContainer c, DateTime t) {
            var items = c.Items.ToList();
            if (c is ParallelContainer) {
                // Children run side by side: the block ends when the longest one ends.
                var end = t;
                foreach (var item in items) {
                    var e = AdvanceItem(item, t);
                    if (e > end) end = e;
                }
                return end;
            }
            foreach (var item in items) {
                t = AdvanceItem(item, t);
            }
            return t;
        }

        private DateTime AdvanceItem(ISequenceItem item, DateTime t) {
            // Top-level target blocks get their own section (also when already done, so the list
            // stays stable while the sequence runs). A block nested in another block is part of it.
            if (currentTarget == null && item is IDeepSkyObjectContainer dso) {
                return AdvanceTarget(dso, t);
            }

            if (Skipped(item)) return t;

            if (item is ISequenceContainer c) {
                return AdvanceContainer(c, t);
            }

            if (item is WaitForTime wft) {
                // NINA reports this as "time from now until the target clock time" (with its own
                // date-rollover rule). Turn that into the absolute target and jump the clock to it.
                var target = Now + wft.GetEstimatedDuration();
                return target > t ? target : t;
            }

            if (item is SwitchFilter sf) {
                var name = sf.Filter?.Name;
                if (!string.IsNullOrWhiteSpace(name)) currentFilter = name!;
            }

            if (item is TakeExposure te) {
                double s = Math.Max(0, te.ExposureTime + DownloadSeconds);
                if (acc != null) {
                    var b = Bucket(acc, currentFilter);
                    b.Frames += 1;
                    b.Seconds += s;
                }
                return t + TimeSpan.FromSeconds(s);
            }

            double overhead = OverheadByType(item.GetType().Name);
            if (overhead > 0) {
                return t + TimeSpan.FromSeconds(overhead);
            }

            return t + item.GetEstimatedDuration();
        }

        private DateTime AdvanceTarget(IDeepSkyObjectContainer dso, DateTime t) {
            var name = dso.Target?.TargetName;
            if (string.IsNullOrWhiteSpace(name)) name = dso.Name;
            if (string.IsNullOrWhiteSpace(name)) name = "Target";

            if (Skipped(dso)) {
                // Disabled blocks never run, so they get no row; finished ones stay listed as done.
                if (dso.Status != SequenceEntityStatus.DISABLED) {
                    MergeTarget(dryTargets ?? Targets, new TargetEta { Name = name!, Source = dso, Done = true, Start = t, End = t });
                }
                return t;
            }

            var row = new TargetEta {
                Name = name!,
                Source = dso,
                Running = SequenceRunning && dso.Status == SequenceEntityStatus.RUNNING,
                Start = t,
            };

            var outer = acc;
            var bucket = new List<FilterEta>();
            acc = bucket;
            currentTarget = row;
            DateTime end;
            try {
                end = AdvanceContainer(dso, t);
            } finally {
                currentTarget = null;
                acc = outer;
            }
            row.End = end;
            row.Duration = end - t;
            row.Filters.AddRange(bucket);
            MergeTarget(dryTargets ?? Targets, row);
            return end;
        }

        private bool Skipped(ISequenceItem item) {
            switch (item.Status) {
                case SequenceEntityStatus.DISABLED:
                    return true;
                case SequenceEntityStatus.FINISHED:
                case SequenceEntityStatus.SKIPPED:
                case SequenceEntityStatus.FAILED:
                    // In a dry pass we want a full pass of the body, including the steps the
                    // running iteration has already done.
                    return !Dry;
            }
            return false;
        }

        private static FilterEta Bucket(List<FilterEta> list, string filter) {
            var b = list.Find(x => x.Filter == filter);
            if (b == null) {
                b = new FilterEta { Filter = filter };
                list.Add(b);   // first-seen order
            }
            return b;
        }
    }
}
