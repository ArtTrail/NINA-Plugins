using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using NINA.Plugin;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;

namespace ArtTrail.LiveCalibration {

    /// <summary>
    /// Plugin manifest entry point (metadata comes from LiveCalibration.csproj) and the DataContext of the
    /// settings page in the Plugins tab (DataTemplate "LiveCalibration_Options").
    /// </summary>
    [Export(typeof(IPluginManifest))]
    public class LiveCalibrationPlugin : PluginBase, INotifyPropertyChanged {

        private readonly IProfileService profileService;

        [ImportingConstructor]
        public LiveCalibrationPlugin(IProfileService profileService) {
            this.profileService = profileService;
            profileService.ProfileChanged += OnProfileChanged;
            LoadProfile();
        }

        public override Task Teardown() {
            profileService.ProfileChanged -= OnProfileChanged;
            return base.Teardown();
        }

        private PluginSettings S => new PluginSettings(profileService);

        public bool StartIfNotRunning { get => S.StartIfNotRunning; set { S.StartIfNotRunning = value; Raise(); } }
        public int StartWaitSeconds { get => S.StartWaitSeconds; set { S.StartWaitSeconds = value; Raise(); } }
        public int ReplyTimeoutSeconds { get => S.ReplyTimeoutSeconds; set { S.ReplyTimeoutSeconds = value; Raise(); } }

        private string testResult = "";
        public string TestResult { get => testResult; private set { testResult = value; Raise(); } }

        private bool testing;
        public ICommand TestConnectionCommand => _test ??= new RelayCommand(async () => {
            if (testing) { return; }
            testing = true;
            TestResult = "Testing...";
            try {
                var link = S.NewLink();
                var o = await Task.Run(() => link.TestAsync(CancellationToken.None));
                TestResult = o.Message;
            } finally {
                testing = false;
            }
        });
        private ICommand? _test;

        // ---- FITS Calibrator on another computer ----

        /// <summary>Where FITS Calibrator can be: this PC, or a paired computer.</summary>
        public sealed record Place(string Fingerprint, string Text);
        public ObservableCollection<Place> Places { get; } = new();

        public Place? SelectedPlace {
            get => Places.FirstOrDefault(p => p.Fingerprint == S.Computer);
            set { if (value == null || loading) { return; } S.Computer = value.Fingerprint; Raise(); Raise(nameof(IsRemote)); Raise(nameof(IsLocal)); TestResult = ""; }
        }
        public bool IsRemote => S.Computer.Length > 0;
        public bool IsLocal => !IsRemote;

        private string pairAddress = "";
        /// <summary>Name or IP address of the computer to pair with.</summary>
        public string PairAddress { get => pairAddress; set { pairAddress = value ?? ""; Raise(); } }
        public ObservableCollection<string> FoundComputers { get; } = new();
        private string pairCode = "";
        public string PairCode { get => pairCode; set { pairCode = value ?? ""; Raise(); } }
        private string pairResult = "";
        public string PairResult { get => pairResult; private set { pairResult = value; Raise(); } }

        private bool pairing, loading;

        public ICommand FindCommand => _find ??= new RelayCommand(() => Once("Looking for FITS Calibrator on the network...", async () => {
            var found = await Task.Run(() => S.NewLink().FindAsync(CancellationToken.None));
            FoundComputers.Clear();
            foreach (var f in found) { FoundComputers.Add($"{f.Address}:{f.Port}"); }
            if (found.Count == 0) { return "None found. In FITS Calibrator, allow Orbit connections from other computers (Tools > Settings > Orbit), or type its computer's name or IP address."; }
            PairAddress = FoundComputers[0];
            return "Found " + string.Join(", ", found.Select(f => $"{f.Name} {f.Version} on {f.Machine} ({f.Address})")) + ".";
        }));
        private ICommand? _find;

        public ICommand PairCommand => _pair ??= new RelayCommand(() => Once("Pairing...", async () => {
            string address = PairAddress, code = PairCode;
            var o = await Task.Run(() => S.NewLink().PairAsync(address, code, CancellationToken.None));
            if (o.Ok) { S.Computer = o.SessionId!; PairCode = ""; LoadProfile(); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); }
            return o.Message;
        }));
        private ICommand? _pair;

        public ICommand UnpairCommand => _unpair ??= new RelayCommand(() => Once("Unpairing...", async () => {
            var o = await Task.Run(() => S.NewLink().UnpairAsync(CancellationToken.None));
            if (o.Ok) { S.Computer = ""; LoadProfile(); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); }
            return o.Message;
        }));
        private ICommand? _unpair;

        private async Task Once(string busy, Func<Task<string>> run) {
            if (pairing) { return; }
            pairing = true;
            PairResult = busy;
            try { PairResult = await run(); } catch (Exception ex) { PairResult = ex.Message; } finally { pairing = false; }
        }

        /// <summary>One line of the folder list; every change is saved.</summary>
        public sealed class FolderRow {
            private readonly LiveCalibrationPlugin owner;
            private string here, there;
            public FolderRow(LiveCalibrationPlugin owner, FolderMap m) { this.owner = owner; here = m.Here; there = m.There; }
            public string Here { get => here; set { here = value ?? ""; owner.SaveFolders(); } }
            public string There { get => there; set { there = value ?? ""; owner.SaveFolders(); } }
            public ICommand RemoveCommand => new RelayCommand(() => { owner.Folders.Remove(this); owner.SaveFolders(); return Task.CompletedTask; });
        }
        public ObservableCollection<FolderRow> Folders { get; } = new();
        public ICommand AddFolderCommand => new RelayCommand(() => { Folders.Add(new FolderRow(this, new FolderMap())); return Task.CompletedTask; });
        private void SaveFolders() => S.Folders = Folders.Select(f => new FolderMap { Here = f.Here.Trim(), There = f.There.Trim() }).ToList();

        private void LoadProfile() {
            loading = true;     // clearing the list makes the ComboBox report "nothing selected"
            try {
                Places.Clear();
                Places.Add(new Place("", "This PC"));
                foreach (var c in FitsCalibratorLink.Paired()) { Places.Add(new Place(c.Fingerprint, c.Machine)); }
                string now = S.Computer;
                if (Places.All(p => p.Fingerprint != now)) { Places.Add(new Place(now, "(no longer paired)")); }
                Folders.Clear();
                foreach (var m in S.Folders) { Folders.Add(new FolderRow(this, m)); }
                // One empty line to start with: the folder NINA saves to.
                if (Folders.Count == 0) {
                    string root = "";
                    try { root = profileService.ActiveProfile?.ImageFileSettings?.FilePath ?? ""; } catch (Exception) { }
                    Folders.Add(new FolderRow(this, new FolderMap { Here = root }));
                }
            } finally { loading = false; }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise([CallerMemberName] string? name = null) {
            var disp = Application.Current?.Dispatcher;
            if (disp != null && !disp.CheckAccess()) { disp.BeginInvoke((Action)(() => Raise(name))); return; }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        private void OnProfileChanged(object? sender, EventArgs e) {
            var disp = Application.Current?.Dispatcher;
            if (disp != null && !disp.CheckAccess()) { disp.BeginInvoke((Action)(() => OnProfileChanged(sender, e))); return; }
            LoadProfile();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    /// <summary>A button command that runs an async action.</summary>
    internal sealed class RelayCommand : ICommand {
        private readonly Func<Task> run;
        public RelayCommand(Func<Task> run) { this.run = run; }
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public async void Execute(object? parameter) {
            try { await run(); } catch (Exception ex) { NINA.Core.Utility.Logger.Error("LiveCalibration: " + ex); }
        }
    }
}
