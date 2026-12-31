using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using NINA.Core.Utility;

namespace ArtTrail.SequenceTimeEstimate.Dockables {

    /// <summary>Panel row for one target block: times on the header line, filters inside an expander.</summary>
    public sealed class TargetRow : BaseINPC {

        public TargetRow(string name, int index) {
            Name = name;
            Key = $"{index}|{name}";
        }

        public string Name { get; }
        public string Key { get; }

        private bool isExpanded;
        public bool IsExpanded { get => isExpanded; set { isExpanded = value; RaisePropertyChanged(); } }

        private bool hasTimes;
        public bool HasTimes { get => hasTimes; private set { if (hasTimes != value) { hasTimes = value; RaisePropertyChanged(); } } }

        private bool hasState;
        public bool HasState { get => hasState; private set { if (hasState != value) { hasState = value; RaisePropertyChanged(); } } }

        private bool showEmpty;
        public bool ShowEmpty { get => showEmpty; private set { if (showEmpty != value) { showEmpty = value; RaisePropertyChanged(); } } }

        private string timesText = "";
        /// <summary>"22:10 → 01:40" or "done".</summary>
        public string TimesText { get => timesText; private set { if (timesText != value) { timesText = value; RaisePropertyChanged(); } } }

        private string durationText = "";
        public string DurationText { get => durationText; private set { if (durationText != value) { durationText = value; RaisePropertyChanged(); } } }

        private string stateText = "";
        /// <summary>"Running", "Done" or empty.</summary>
        public string StateText { get => stateText; private set { if (stateText != value) { stateText = value; RaisePropertyChanged(); } } }

        private bool hasFilters;
        public bool HasFilters { get => hasFilters; private set { if (hasFilters != value) { hasFilters = value; RaisePropertyChanged(); } } }

        private bool hasApprox;
        public bool HasApprox { get => hasApprox; private set { if (hasApprox != value) { hasApprox = value; RaisePropertyChanged(); } } }

        public ObservableCollection<FilterRow> Filters { get; } = new();

        private string emptyText = "";
        /// <summary>Shown in the expander when there are no filter lines.</summary>
        public string EmptyText { get => emptyText; private set { if (emptyText != value) { emptyText = value; RaisePropertyChanged(); } } }

        public void Update(TargetEta t) {
            if (t.Done) {
                StateText = "Done";
                TimesText = "";
                DurationText = "";
            } else {
                StateText = t.Running ? "Running" : "";
                TimesText = $"{t.Start:HH:mm} → {t.End:HH:mm}";
                DurationText = (t.Approx ? "≈" : "") + SequenceEtaDockable.FormatDuration(t.Duration);
            }

            var names = t.Filters.Select(f => f.Filter).ToList();
            if (!names.SequenceEqual(Filters.Select(f => f.Filter))) {
                Filters.Clear();
                foreach (var n in names) Filters.Add(new FilterRow(n));
            }
            for (int i = 0; i < t.Filters.Count; i++) Filters[i].Update(t.Filters[i]);
            HasFilters = Filters.Count > 0;
            ShowEmpty = !HasFilters;
            HasTimes = !t.Done;
            HasState = StateText.Length > 0;
            EmptyText = t.Done ? "Already run" : "No exposures in this block";
            HasApprox = t.Approx || t.Filters.Any(f => f.Approx);
        }
    }

    /// <summary>One filter line under a target: frames and imaging time (exposure + download).</summary>
    public sealed class FilterRow : BaseINPC {

        public FilterRow(string filter) { Filter = filter; }

        public string Filter { get; }

        private string framesText = "";
        public string FramesText { get => framesText; private set { if (framesText != value) { framesText = value; RaisePropertyChanged(); } } }

        private string timeText = "";
        public string TimeText { get => timeText; private set { if (timeText != value) { timeText = value; RaisePropertyChanged(); } } }

        public void Update(FilterEta f) {
            string approx = f.Approx ? "≈" : "";
            long frames = (long)Math.Round(f.Frames);
            FramesText = $"{approx}{frames} frame{(frames == 1 ? "" : "s")}";
            TimeText = approx + SequenceEtaDockable.FormatDuration(TimeSpan.FromSeconds(f.Seconds));
        }
    }
}
