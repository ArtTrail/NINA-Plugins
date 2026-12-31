using System;
using System.ComponentModel;
using System.ComponentModel.Composition;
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
                var s = S;
                var link = new FitsCalibratorLink(s.StartIfNotRunning, TimeSpan.FromSeconds(s.StartWaitSeconds), TimeSpan.FromSeconds(s.ReplyTimeoutSeconds));
                var o = await Task.Run(() => link.TestAsync(CancellationToken.None));
                TestResult = o.Message;
            } finally {
                testing = false;
            }
        });
        private ICommand? _test;

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise([CallerMemberName] string? name = null) {
            var disp = Application.Current?.Dispatcher;
            if (disp != null && !disp.CheckAccess()) { disp.BeginInvoke((Action)(() => Raise(name))); return; }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        private void OnProfileChanged(object? sender, EventArgs e) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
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
