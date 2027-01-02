using System;
using System.Collections.Generic;
using System.Windows;
using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Container;
using NINA.Sequencer.SequenceItem;

namespace ArtTrail.LiveCalibration {

    /// <summary>
    /// Shared parts of the two instructions: the result line shown on the block, logging, the connection
    /// settings and finding the target block.
    /// </summary>
    public abstract class LiveCalibrationItem : SequenceItem {

        protected readonly IProfileService profileService;

        protected LiveCalibrationItem(IProfileService profileService) {
            this.profileService = profileService;
        }

        private string lastResult = "";
        /// <summary>What happened the last time this instruction ran (not saved with the sequence).</summary>
        public string LastResult { get => lastResult; private set { lastResult = value; RaisePropertyChanged(); } }

        private bool lastOk = true;
        /// <summary>False when the last run reported a problem (the block shows the line in red, with ✗).</summary>
        public bool LastOk { get => lastOk; private set { lastOk = value; RaisePropertyChanged(); } }

        /// <summary>Sequence reset: the result line goes, so the block shows nothing until it runs again. An open
        /// session is kept, so End can still end it.</summary>
        public override void ResetProgress() {
            base.ResetProgress();
            void Clear() { LastOk = true; LastResult = ""; }
            var disp = Application.Current?.Dispatcher;
            if (disp != null && !disp.CheckAccess()) { disp.BeginInvoke((Action)Clear); } else { Clear(); }
        }

        /// <summary>The link with the current settings; <paramref name="computer"/>: to that computer, whatever is set now. Virtual so the test harness can supply its own.</summary>
        protected virtual FitsCalibratorLink NewLink(string? computer = null) => new PluginSettings(profileService).NewLink(computer);

        /// <summary>Show the outcome on the block, in the NINA log and in the status bar. Never throws.</summary>
        protected void Finish(IProgress<ApplicationStatus>? progress, bool ok, string message) {
            string text = (ok ? "" : "Not done: ") + message;
            if (ok) { Logger.Info("LiveCalibration: " + text); } else { Logger.Warning("LiveCalibration: " + text); }
            void Set() { LastOk = ok; LastResult = $"{(ok ? "✓" : "✗")} {DateTime.Now:HH:mm} {text}"; }
            var disp = Application.Current?.Dispatcher;
            if (disp != null && !disp.CheckAccess()) { disp.BeginInvoke((Action)Set); } else { Set(); }
            progress?.Report(new ApplicationStatus { Status = text, Source = Name });
        }

        protected static IDeepSkyObjectContainer? TargetContainer(ISequenceContainer? p)
            => p == null ? null : (p as IDeepSkyObjectContainer) ?? TargetContainer(p.Parent);

        /// <summary>Every item of type T under <paramref name="c"/>, depth first.</summary>
        protected static IEnumerable<T> Descendants<T>(ISequenceContainer c) where T : class {
            foreach (var item in c.Items) {
                if (item is T hit) { yield return hit; }
                if (item is ISequenceContainer child) {
                    foreach (var d in Descendants<T>(child)) { yield return d; }
                }
            }
        }
    }
}
