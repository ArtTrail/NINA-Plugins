using System;
using System.Reflection;
using System.Runtime.InteropServices;
using NINA.Profile;
using NINA.Profile.Interfaces;

namespace ArtTrail.OptimizeExposure {

    /// <summary>
    /// 1.3.3: the plugin's own settings (Plugins tab > Optimize Exposure for Photometry), stored in the active
    /// NINA profile. Two kinds:
    ///  - Plugin-wide only: proper motion, save PNG, PNG folder. Read at run time by every instruction.
    ///  - Defaults: the starting values of a NEW instruction (and of the instruction's "Reset to defaults"
    ///    button). Instructions already in a sequence or template keep their own saved values.
    /// Factory defaults below are the values the instruction had before 1.3.3.
    /// </summary>
    internal sealed class PluginSettings {

        public static readonly Guid PluginGuid =
            Guid.Parse(typeof(PluginSettings).Assembly.GetCustomAttribute<GuidAttribute>()!.Value);

        public static readonly string[] HeadroomModes = { "Best seeing", "Multiplier", "Off" };

        private readonly PluginOptionsAccessor a;

        public PluginSettings(IProfileService profileService) {
            a = new PluginOptionsAccessor(profileService, PluginGuid);
        }

        /// <summary>Seeing is entered to one decimal place (1.3.3).</summary>
        public static double RoundSeeing(double v) => Math.Round(v, 1, MidpointRounding.AwayFromZero);

        // ── Plugin-wide only ──
        public bool UseGaiaProperMotion { get => a.GetValueBoolean(nameof(UseGaiaProperMotion), true); set => a.SetValueBoolean(nameof(UseGaiaProperMotion), value); }
        public bool SaveConfirmationImage { get => a.GetValueBoolean(nameof(SaveConfirmationImage), true); set => a.SetValueBoolean(nameof(SaveConfirmationImage), value); }
        public string OutputFolder { get => a.GetValueString(nameof(OutputFolder), "") ?? ""; set => a.SetValueString(nameof(OutputFolder), value ?? ""); }

        // ── Defaults for new instructions ──
        public double TargetFullWellPercent { get => D(nameof(TargetFullWellPercent), 50); set => S(nameof(TargetFullWellPercent), value); }
        public double SeedExposureSeconds { get => D(nameof(SeedExposureSeconds), 0); set => S(nameof(SeedExposureSeconds), value); }
        public int MaxIterations { get => a.GetValueInt32(nameof(MaxIterations), 6); set => a.SetValueInt32(nameof(MaxIterations), value); }
        public double MinExposureSeconds { get => D(nameof(MinExposureSeconds), 0.1); set => S(nameof(MinExposureSeconds), value); }
        public double MaxExposureSeconds { get => D(nameof(MaxExposureSeconds), 120); set => S(nameof(MaxExposureSeconds), value); }
        public string SeeingHeadroomMode {
            get { var v = a.GetValueString(nameof(SeeingHeadroomMode), "Best seeing"); return Array.IndexOf(HeadroomModes, v) >= 0 ? v : "Best seeing"; }
            set => a.SetValueString(nameof(SeeingHeadroomMode), value);
        }
        public double BestSeeingArcsec { get => RoundSeeing(D(nameof(BestSeeingArcsec), 2.0)); set => S(nameof(BestSeeingArcsec), RoundSeeing(value)); }
        public double PeakMultiplier { get => D(nameof(PeakMultiplier), 1.5); set => S(nameof(PeakMultiplier), value); }
        public double AirmassLookAheadHours { get => D(nameof(AirmassLookAheadHours), 3); set => S(nameof(AirmassLookAheadHours), value); }
        public double ExtinctionMagPerAirmass { get => D(nameof(ExtinctionMagPerAirmass), 0); set => S(nameof(ExtinctionMagPerAirmass), value); }
        public double PixelFullWellElectrons { get => D(nameof(PixelFullWellElectrons), 0); set => S(nameof(PixelFullWellElectrons), value); }
        public double ManualGainEPerAdu { get => D(nameof(ManualGainEPerAdu), 0); set => S(nameof(ManualGainEPerAdu), value); }
        public double CompWindowBrighterMag { get => D(nameof(CompWindowBrighterMag), 1.0); set => S(nameof(CompWindowBrighterMag), value); }
        public double CompWindowFainterMag { get => D(nameof(CompWindowFainterMag), 3.0); set => S(nameof(CompWindowFainterMag), value); }

        private double D(string key, double def) => a.GetValueDouble(key, def);
        private void S(string key, double v) => a.SetValueDouble(key, v);
    }
}
