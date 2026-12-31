using System;
using System.ComponentModel.Composition;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Profile.Interfaces;
using NINA.Sequencer.SequenceItem;

namespace ArtTrail.LiveCalibration {

    /// <summary>
    /// Start of a target block: asks FITS Calibrator (over Orbit) to watch the target's folder and its
    /// subfolders and calibrate frames into the output folder as they arrive. Remembers the session id for
    /// the End instruction in the same block. Never fails the sequence.
    /// </summary>
    [ExportMetadata("Name", "Start FITS Calibrator Monitoring")]
    [ExportMetadata("Description", "Asks FITS Calibrator to watch this target's folder (and its subfolders) and calibrate each frame into the output folder as it arrives. Put it at the start of a target block; pair it with End FITS Calibrator Session at the end. Never fails the sequence.")]
    [ExportMetadata("Icon", "PuzzlePieceSVG")]
    [ExportMetadata("Category", "Live Calibration")]
    [Export(typeof(ISequenceItem))]
    [JsonObject(MemberSerialization.OptIn)]
    public class StartMonitoringInstruction : LiveCalibrationItem {

        [ImportingConstructor]
        public StartMonitoringInstruction(IProfileService profileService) : base(profileService) { }

        private string watchFolder = "";
        /// <summary>Folder to watch. Blank = the target's folder from NINA's image file pattern.</summary>
        [JsonProperty]
        public string WatchFolder {
            get => watchFolder;
            set { watchFolder = value ?? ""; RaisePropertyChanged(); RaisePropertyChanged(nameof(WatchFolderHint)); }
        }

        private string outputFolder = "";
        /// <summary>Where FITS Calibrator writes the calibrated frames. Required.</summary>
        [JsonProperty]
        public string OutputFolder {
            get => outputFolder;
            set { outputFolder = value ?? ""; RaisePropertyChanged(); RaisePropertyChanged(nameof(OutputMissing)); }
        }

        public bool OutputMissing => string.IsNullOrWhiteSpace(OutputFolder);

        /// <summary>Session id from FITS Calibrator after a successful run; read by End FITS Calibrator Session.</summary>
        internal string? SessionId { get; set; }
        internal DateTime StartedUtc { get; private set; }

        /// <summary>Shown under the Watch folder box: what will actually be watched.</summary>
        public string WatchFolderHint {
            get {
                if (!string.IsNullOrWhiteSpace(WatchFolder)) { return ""; }
                try { return "Blank = " + DefaultWatchFolder(TargetName()); } catch (Exception ex) { return "Blank: " + ex.Message; }
            }
        }

        public override void AfterParentChanged() {
            base.AfterParentChanged();
            RaisePropertyChanged(nameof(WatchFolderHint));
        }

        private string TargetName() {
            var dso = TargetContainer(Parent);
            string? n = dso?.Target?.TargetName;
            return string.IsNullOrWhiteSpace(n) ? "" : n!.Trim();
        }

        private string DefaultWatchFolder(string target) {
            var fs = profileService.ActiveProfile.ImageFileSettings;
            string pattern = fs.GetFilePattern("LIGHT");
            string folder = NinaFolders.TargetTopFolder(fs.FilePath, pattern, target);
            if (string.IsNullOrEmpty(target) && NinaFolders.TargetTopFolder(fs.FilePath, pattern, "x") != folder) {
                throw new InvalidOperationException("this instruction is not in a target block with a name, so the target's folder is unknown - enter a Watch folder.");
            }
            return folder;
        }

        public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) {
            // Run again (a loop, or a re-run after End could not reach FITS Calibrator) while a session is still
            // open: end that one first so two sessions don't calibrate the same folder. If this end fails too,
            // startWatch still won't open a second session on the same folders - it returns the open one.
            if (!string.IsNullOrEmpty(SessionId)) {
                string previous = SessionId!;
                var ended = await NewLink().EndSessionAsync(previous, token).ConfigureAwait(false);
                Logger.Info($"LiveCalibration: {Name}: ending the previous session {previous} before starting again: {ended.Message}");
            }
            SessionId = null;
            RaisePropertyChanged(nameof(WatchFolderHint));
            string target = TargetName();
            string name = string.IsNullOrEmpty(target) ? (Parent?.Name ?? "NINA sequence") : target;

            if (OutputMissing) {
                Finish(progress, false, "Output folder is empty, so FITS Calibrator was not asked to watch this target.");
                return;
            }
            string watch;
            try {
                watch = string.IsNullOrWhiteSpace(WatchFolder) ? DefaultWatchFolder(target) : WatchFolder.Trim();
            } catch (Exception ex) {
                Finish(progress, false, "Watch folder: " + ex.Message);
                return;
            }

            progress?.Report(new ApplicationStatus { Status = "Asking FITS Calibrator to watch " + watch, Source = Name });
            var o = await NewLink().StartWatchAsync(name, watch, OutputFolder.Trim(), token).ConfigureAwait(false);
            if (o.Ok) {
                SessionId = o.SessionId;
                StartedUtc = DateTime.UtcNow;
            }
            Finish(progress, o.Ok, o.Message);
        }

        public override object Clone() {
            var c = new StartMonitoringInstruction(profileService) { WatchFolder = WatchFolder, OutputFolder = OutputFolder };
            c.CopyMetaData(this);
            return c;
        }

        public override string ToString() => $"Category: {Category}, Item: {nameof(StartMonitoringInstruction)}, Watch: {WatchFolder}, Output: {OutputFolder}";
    }
}
