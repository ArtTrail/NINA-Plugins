using System;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using NINA.Plugin;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;

namespace ArtTrail.OptimizeExposure {

    /// <summary>
    /// Plugin manifest entry point. NINA discovers this export via MEF and reads plugin metadata
    /// from the assembly attributes defined in OptimizeExposure.csproj.
    ///
    /// 1.3.3: also the DataContext of the plugin's settings page in the Plugins tab (the DataTemplate keyed
    /// "Optimize Exposure for Photometry_Options" in OptimizeExposureTemplates.xaml). Every property here
    /// reads and writes the active NINA profile through <see cref="PluginSettings"/>.
    /// </summary>
    [Export(typeof(IPluginManifest))]
    public class OptimizeExposurePlugin : PluginBase, INotifyPropertyChanged {

        private readonly IProfileService profileService;

        [ImportingConstructor]
        public OptimizeExposurePlugin(IProfileService profileService) {
            this.profileService = profileService;
            profileService.ProfileChanged += OnProfileChanged;
        }

        public override Task Teardown() {
            profileService.ProfileChanged -= OnProfileChanged;
            return base.Teardown();
        }

        private PluginSettings S => new PluginSettings(profileService);

        public string[] HeadroomModes => PluginSettings.HeadroomModes;

        // ── Plugin-wide ──
        public bool UseGaiaProperMotion { get => S.UseGaiaProperMotion; set { S.UseGaiaProperMotion = value; Raise(); } }
        public bool SaveConfirmationImage { get => S.SaveConfirmationImage; set { S.SaveConfirmationImage = value; Raise(); } }
        public string OutputFolder { get => S.OutputFolder; set { S.OutputFolder = value; Raise(); } }

        // ── Defaults for new instructions ──
        public double TargetFullWellPercent { get => S.TargetFullWellPercent; set { S.TargetFullWellPercent = value; Raise(); Raise(nameof(TargetPeakHigh)); } }
        public bool TargetPeakHigh => TargetPeakAdvice.IsHigh(TargetFullWellPercent);
        public string TargetPeakWarning => TargetPeakAdvice.Text;
        public double SeedExposureSeconds { get => S.SeedExposureSeconds; set { S.SeedExposureSeconds = value; Raise(); } }
        public int MaxIterations { get => S.MaxIterations; set { S.MaxIterations = value; Raise(); } }
        public double MinExposureSeconds { get => S.MinExposureSeconds; set { S.MinExposureSeconds = value; Raise(); } }
        public double MaxExposureSeconds { get => S.MaxExposureSeconds; set { S.MaxExposureSeconds = value; Raise(); } }
        public string SeeingHeadroomMode { get => S.SeeingHeadroomMode; set { S.SeeingHeadroomMode = value; Raise(); } }
        public double BestSeeingArcsec { get => S.BestSeeingArcsec; set { S.BestSeeingArcsec = value; Raise(); } }
        public double PeakMultiplier { get => S.PeakMultiplier; set { S.PeakMultiplier = value; Raise(); } }
        public double AirmassLookAheadHours { get => S.AirmassLookAheadHours; set { S.AirmassLookAheadHours = value; Raise(); } }
        public double ExtinctionMagPerAirmass { get => S.ExtinctionMagPerAirmass; set { S.ExtinctionMagPerAirmass = value; Raise(); } }
        public double PixelFullWellElectrons { get => S.PixelFullWellElectrons; set { S.PixelFullWellElectrons = value; Raise(); } }
        public double ManualGainEPerAdu { get => S.ManualGainEPerAdu; set { S.ManualGainEPerAdu = value; Raise(); } }
        public double CompWindowBrighterMag { get => S.CompWindowBrighterMag; set { S.CompWindowBrighterMag = value; Raise(); } }
        public double CompWindowFainterMag { get => S.CompWindowFainterMag; set { S.CompWindowFainterMag = value; Raise(); } }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        // A different profile has different settings: refresh every field on the page.
        private void OnProfileChanged(object? sender, EventArgs e) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}
