using System;
using System.ComponentModel.Composition;
using System.Threading;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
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
            set { watchFolder = value ?? ""; RaisePropertyChanged(); RaisePropertyChanged(nameof(WatchFolderHint)); RaisePropertyChanged(nameof(WatchFolderHintBad)); }
        }

        private string outputFolder = "";
        /// <summary>Where FITS Calibrator writes the calibrated frames. Blank = FITS Calibrator's own live output folder
        /// setting, in a subfolder named after the target.</summary>
        [JsonProperty]
        public string OutputFolder {
            get => outputFolder;
            set { outputFolder = value ?? ""; RaisePropertyChanged(); RaisePropertyChanged(nameof(OutputMissing)); }
        }

        public bool OutputMissing => string.IsNullOrWhiteSpace(OutputFolder);

        /// <summary>Session id from FITS Calibrator after a successful run; read by End FITS Calibrator Session.</summary>
        internal string? SessionId { get; set; }
        /// <summary>The computer that session is on. The setting may have changed since.</summary>
        internal string? SessionComputer { get; private set; }
        internal DateTime StartedUtc { get; private set; }
        /// <summary>Computer, name and folders the open session was started with.</summary>
        private string? sessionKey;

        /// <summary>Shown under the Watch folder box: what will actually be watched.</summary>
        public string WatchFolderHint {
            get {
                if (!string.IsNullOrWhiteSpace(WatchFolder)) { return ""; }
                try { return "Blank = " + DefaultWatchFolder(TargetName()); } catch (Exception ex) { return "✗ Blank: " + ex.Message; }
            }
        }

        /// <summary>The hint is a problem (Blank can't work here): shown in red.</summary>
        public bool WatchFolderHintBad => WatchFolderHint.StartsWith("✗", StringComparison.Ordinal);

        public override void AfterParentChanged() {
            base.AfterParentChanged();
            RaisePropertyChanged(nameof(WatchFolderHint)); RaisePropertyChanged(nameof(WatchFolderHintBad));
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
            RaisePropertyChanged(nameof(WatchFolderHint)); RaisePropertyChanged(nameof(WatchFolderHintBad));
            string target = TargetName();
            string name = string.IsNullOrEmpty(target) ? (Parent?.Name ?? "NINA sequence") : target;
            string? watch = null, watchError = null;
            try {
                watch = string.IsNullOrWhiteSpace(WatchFolder) ? DefaultWatchFolder(target) : WatchFolder.Trim();
            } catch (Exception ex) {
                watchError = ex.Message;
            }
            var link = NewLink();
            string output = OutputFolder.Trim();
            string key = string.Join("\n", link.Computer, name, watch ?? "", output);

            // Run again while a session is still open (Start inside a loop, or a re-run after End could not reach
            // FITS Calibrator). Same computer, target and folders: leave the session running. startWatch returns
            // the open session, or opens a new one if FITS Calibrator has closed it or its setup has changed.
            // Anything else changed: end the old session first, so two sessions don't calibrate the same folder.
            if (!string.IsNullOrEmpty(SessionId)) {
                string previous = SessionId!;
                if (watch != null && key == sessionKey) {
                    Logger.Info($"LiveCalibration: {Name}: run again with the same folders, so session {previous} is kept going.");
                } else {
                    var ended = await NewLink(SessionComputer).EndSessionAsync(previous, token).ConfigureAwait(false);
                    Logger.Info($"LiveCalibration: {Name}: ending the previous session {previous} before starting again: {ended.Message}");
                }
            }
            SessionId = null;
            sessionKey = null;

            if (watch == null) {
                Finish(progress, false, "Watch folder: " + watchError);
                return;
            }

            progress?.Report(new ApplicationStatus { Status = "Asking FITS Calibrator to watch " + watch, Source = Name });
            var o = await link.StartWatchAsync(name, watch, output, token).ConfigureAwait(false);
            if (o.Ok) {
                SessionId = o.SessionId;
                SessionComputer = link.Computer;
                sessionKey = key;
                StartedUtc = DateTime.UtcNow;
            }
            Finish(progress, o.Ok, o.Message);
        }

        /// <summary>Browse button next to Watch folder. Starts in the folder typed, else the one Blank would use.</summary>
        public ICommand BrowseWatchFolderCommand => browseWatch ??= new RelayCommand(() => {
            string? target = null;
            try { target = DefaultWatchFolder(TargetName()); } catch (Exception) { }
            string start = !string.IsNullOrWhiteSpace(WatchFolder) ? WatchFolder : (target ?? SafeNinaFilePath());
            string? picked = PickFolder("Folder for FITS Calibrator to watch (subfolders included)", start);
            if (picked == null) { return Task.CompletedTask; }
            // The target's folder often doesn't exist yet (NINA makes it with the first frame), so the picker opens at
            // a parent. Picking that parent would watch every target: ask first, and No keeps the target's folder.
            if (target != null && IsStrictAncestor(picked, target)) {
                var owner = Application.Current?.MainWindow;
                string msg = $"{picked} holds other targets' folders too, so FITS Calibrator would calibrate all of them into this target's output folder.\n\n"
                           + $"This target's folder is {target}. NINA creates it when the first frame is saved; leaving Watch folder blank uses it.\n\n"
                           + "Watch the whole folder anyway?";
                var r = owner != null
                    ? MessageBox.Show(owner, msg, "Watch folder", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                    : MessageBox.Show(msg, "Watch folder", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (r != MessageBoxResult.Yes) { return Task.CompletedTask; }
            }
            WatchFolder = picked;
            return Task.CompletedTask;
        });
        private ICommand? browseWatch;

        /// <summary>Browse button next to Output folder.</summary>
        public ICommand BrowseOutputFolderCommand => browseOutput ??= new RelayCommand(() => {
            string? picked = PickFolder("Folder for the calibrated frames", OutputFolder);
            if (picked == null) { return Task.CompletedTask; }
            // The picker shows this PC's folders. With FITS Calibrator on another computer, the box gets the folder as
            // that computer opens it (through this PC's share), so what is shown is what is sent.
            var link = NewLink();
            if (link.IsRemote && !picked.StartsWith(@"\\", StringComparison.Ordinal)) {
                if (link.AsSeenThere(picked) is { } there) { picked = there; }
                else {
                    var owner = Application.Current?.MainWindow;
                    string msg = $"{picked} is on this PC and isn't in a shared folder, so FITS Calibrator on the other computer can't write there.\n\n"
                               + "Pick a shared folder, a folder on the network, or leave Output folder blank to use FITS Calibrator's live output folder.";
                    if (owner != null) { MessageBox.Show(owner, msg, "Output folder", MessageBoxButton.OK, MessageBoxImage.Warning); }
                    else { MessageBox.Show(msg, "Output folder", MessageBoxButton.OK, MessageBoxImage.Warning); }
                    return Task.CompletedTask;
                }
            }
            OutputFolder = picked;
            return Task.CompletedTask;
        });
        private ICommand? browseOutput;

        private string SafeNinaFilePath() {
            try { return profileService.ActiveProfile.ImageFileSettings.FilePath ?? ""; } catch (Exception) { return ""; }
        }

        /// <summary>Windows folder picker, opened at <paramref name="start"/> or its nearest folder that exists. Null = cancelled.</summary>
        internal static string? PickFolder(string title, string? start) {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false };
            // A network path is looked up in the background with a time limit: an offline computer would otherwise
            // hold NINA's window for the network's own timeout at each folder level.
            string? initial = start != null && start.Trim().StartsWith(@"\\", StringComparison.Ordinal)
                ? (Task.Run(() => NearestExistingFolder(start)) is var look && look.Wait(TimeSpan.FromSeconds(2)) ? look.Result : null)
                : NearestExistingFolder(start);
            if (initial != null) { dlg.InitialDirectory = initial; }
            var owner = Application.Current?.MainWindow;
            bool? ok = owner != null ? dlg.ShowDialog(owner) : dlg.ShowDialog();
            return ok == true && !string.IsNullOrWhiteSpace(dlg.FolderName) ? dlg.FolderName : null;
        }

        /// <summary>True if <paramref name="folder"/> contains <paramref name="other"/> (and is not the same folder).</summary>
        internal static bool IsStrictAncestor(string folder, string other) {
            try {
                string f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                string o = Path.TrimEndingDirectorySeparator(Path.GetFullPath(other));
                if (string.Equals(f, o, StringComparison.OrdinalIgnoreCase)) { return false; }
                string prefix = f.EndsWith(Path.DirectorySeparatorChar) ? f : f + Path.DirectorySeparatorChar;
                return o.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            } catch (Exception) {
                return false;
            }
        }

        /// <summary>
        /// <paramref name="path"/> if it exists, else its closest parent that does (NINA makes the target folder
        /// only when the first frame is saved). Null if none, or the path can't be read.
        /// </summary>
        internal static string? NearestExistingFolder(string? path) {
            if (string.IsNullOrWhiteSpace(path)) { return null; }
            try {
                string? p = Path.GetFullPath(path.Trim());
                while (!string.IsNullOrEmpty(p)) {
                    if (Directory.Exists(p)) { return p; }
                    p = Path.GetDirectoryName(p);
                }
            } catch (Exception) { }
            return null;
        }

        public override object Clone() {
            var c = new StartMonitoringInstruction(profileService) { WatchFolder = WatchFolder, OutputFolder = OutputFolder };
            c.CopyMetaData(this);
            return c;
        }

        public override string ToString() => $"Category: {Category}, Item: {nameof(StartMonitoringInstruction)}, Watch: {WatchFolder}, Output: {OutputFolder}";
    }
}
