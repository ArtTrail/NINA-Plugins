using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json;
using NINA.Astrometry;
using NINA.Core.Enum;
using NINA.Core.Model;
using NINA.Core.Model.Equipment;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Model;
using NINA.Image.FileFormat;
using NINA.Image.Interfaces;
using NINA.PlateSolving;
using NINA.PlateSolving.Interfaces;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Container;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.SequenceItem.Imaging;
using NINA.Sequencer.Utility;
using FitsPhotometry.Core;
using FitsPhotometry.Core.Fits;
using FitsPhotometry.Core.Photometry;
using CoreCameraProfile = FitsPhotometry.Core.Camera.CameraProfile;
using CameraProfileResolver = FitsPhotometry.Core.Camera.CameraProfileResolver;

namespace ArtTrail.OptimizeExposure {

    /// <summary>
    /// Advanced Sequencer instruction. Runs once in a target's preparation block: captures a test
    /// frame, plate-solves it, locates the target by its coordinates, measures the star with
    /// FluxLab's FitsPhotometry.Core, and sets the sibling Smart Exposure's exposure time so the
    /// target's peak sits at a chosen fraction of full well (default 50%). Iterates until converged.
    ///
    /// Robust by design: it NEVER fails the sequence. On any error, or if it cannot converge within
    /// the user-defined max passes, it sets the imaging exposure to the (user-defined) seed and
    /// advances. After a successful measurement it saves an annotated confirmation PNG (target
    /// circled, with name / exposure / total electrons) so the user can verify the right star.
    ///
    /// Photometry runs on the SAME in-memory pixels that were plate-solved (so the pixel coordinate
    /// frames match); the test frame is saved to a temp FITS only to read EGAIN/BITPIX from its header.
    /// </summary>
    [ExportMetadata("Name", "Optimize Exposure for Photometry")]
    [ExportMetadata("Description", "Takes a test frame, locates the target by plate solve, and sets the imaging exposure so the target's brightest pixel stays at a chosen % of full well even if the seeing sharpens or the target climbs to lower airmass later. Saves an annotated confirmation image; falls back to the seed exposure on failure.")]
    [ExportMetadata("Icon", "PuzzlePieceSVG")]
    [ExportMetadata("Category", "Photometry")]
    [Export(typeof(ISequenceItem))]
    [JsonObject(MemberSerialization.OptIn)]
    public class OptimizeExposureInstruction : SequenceItem {

        private readonly IProfileService profileService;
        private readonly ICameraMediator cameraMediator;
        private readonly IImagingMediator imagingMediator;
        private readonly IFilterWheelMediator filterWheelMediator;
        private readonly ITelescopeMediator telescopeMediator;
        private readonly IPlateSolverFactory plateSolverFactory;

        [ImportingConstructor]
        public OptimizeExposureInstruction(
                IProfileService profileService,
                ICameraMediator cameraMediator,
                IImagingMediator imagingMediator,
                IFilterWheelMediator filterWheelMediator,
                ITelescopeMediator telescopeMediator,
                IPlateSolverFactory plateSolverFactory) {
            this.profileService = profileService;
            this.cameraMediator = cameraMediator;
            this.imagingMediator = imagingMediator;
            this.filterWheelMediator = filterWheelMediator;
            this.telescopeMediator = telescopeMediator;
            this.plateSolverFactory = plateSolverFactory;
            try { ApplyDefaults(new PluginSettings(profileService), raise: false); } catch (Exception ex) {
                Logger.Warning("OptimizeExposure: could not read the plugin-page defaults -- using built-in values. " + ex.Message);
            }
        }

        /// <summary>1.3.3: plugin-wide settings (Plugins tab), read fresh at run time.</summary>
        private PluginSettings Settings => new PluginSettings(profileService);
        private bool SaveConfirmationImage => Settings.SaveConfirmationImage;
        private string OutputFolder => Settings.OutputFolder;
        private bool UseGaiaProperMotion => Settings.UseGaiaProperMotion;

        /// <summary>1.3.3: copy the plugin page's defaults into this instruction (new instructions, and the
        /// "Reset to defaults" button).</summary>
        private void ApplyDefaults(PluginSettings d, bool raise) {
            TargetFullWellPercent = d.TargetFullWellPercent;
            SeedExposureSeconds = d.SeedExposureSeconds;
            MaxIterations = d.MaxIterations;
            MinExposureSeconds = d.MinExposureSeconds;
            MaxExposureSeconds = d.MaxExposureSeconds;
            SeeingHeadroomMode = d.SeeingHeadroomMode;
            BestSeeingArcsec = d.BestSeeingArcsec;
            PeakMultiplier = d.PeakMultiplier;
            AirmassLookAheadHours = d.AirmassLookAheadHours;
            ExtinctionMagPerAirmass = d.ExtinctionMagPerAirmass;
            PixelFullWellElectrons = d.PixelFullWellElectrons;
            ManualGainEPerAdu = d.ManualGainEPerAdu;
            CompWindowBrighterMag = d.CompWindowBrighterMag;
            CompWindowFainterMag = d.CompWindowFainterMag;
            if (raise) {
                foreach (var n in new[] { nameof(TargetFullWellPercent), nameof(SeedExposureSeconds), nameof(MaxIterations),
                        nameof(MinExposureSeconds), nameof(MaxExposureSeconds), nameof(SeeingHeadroomMode), nameof(BestSeeingArcsec),
                        nameof(PeakMultiplier), nameof(AirmassLookAheadHours), nameof(ExtinctionMagPerAirmass),
                        nameof(PixelFullWellElectrons), nameof(ManualGainEPerAdu), nameof(CompWindowBrighterMag), nameof(CompWindowFainterMag) }) {
                    RaisePropertyChanged(n);
                }
            }
        }

        /// <summary>1.3.3: the Headroom button. Not saved with the sequence.</summary>
        [JsonIgnore] public System.Windows.Input.ICommand ShowHeadroomCommand => _showHeadroom ??= new SimpleCommand(() => HeadroomWindow.Show(this));
        private System.Windows.Input.ICommand? _showHeadroom;

        /// <summary>1.3.3: what the last run of this instruction measured, pass by pass (kept while NINA is open,
        /// not saved with the sequence). Null until it has run.</summary>
        internal LastRunInfo? LastRun { get; private set; }
        internal event Action? LastRunChanged;
        internal void SetLastRun(LastRunInfo info) { LastRun = info; LastRunChanged?.Invoke(); }

        /// <summary>1.3.3: inputs for the Headroom window's preview: the target block's coordinates and the
        /// Smart Exposure's filter, as they stand now. Either may be null.</summary>
        internal (Coordinates? coords, string? filter) PreviewInputs() {
            Coordinates? c = null; string? f = null;
            try { c = RetrieveTargetContainer(Parent)?.Target?.InputCoordinates?.Coordinates; } catch { }
            try { f = FindSiblingSmartExposure()?.GetSwitchFilter()?.Filter?.Name; } catch { }
            if (string.IsNullOrWhiteSpace(f)) { f = WheelFilterName(); }
            return (c, f);
        }

        /// <summary>The filter in the wheel right now, or null (no wheel / not connected).</summary>
        private string? WheelFilterName() {
            try { var n = filterWheelMediator?.GetInfo()?.SelectedFilter?.Name; return string.IsNullOrWhiteSpace(n) ? null : n; }
            catch { return null; }
        }

        /// <summary>The "Reset to defaults" button. Not saved with the sequence.</summary>
        [JsonIgnore] public System.Windows.Input.ICommand ResetToDefaultsCommand => _resetDefaults ??= new SimpleCommand(() => {
            try { ApplyDefaults(Settings, raise: true); } catch (Exception ex) { Logger.Warning("OptimizeExposure: reset to defaults failed -- " + ex.Message); }
        });
        private System.Windows.Input.ICommand? _resetDefaults;

        /// <summary>Target peak signal, as a percentage of full well (~50% = best SNR with headroom).</summary>
        [JsonProperty] public double TargetFullWellPercent { get => _targetFullWellPercent; set { _targetFullWellPercent = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(TargetPeakHigh)); } }
        /// <summary>1.3.3: true above 70% -- the field shows a warning (nothing is enforced).</summary>
        [JsonIgnore] public bool TargetPeakHigh => TargetPeakAdvice.IsHigh(TargetFullWellPercent);
        [JsonIgnore] public string TargetPeakWarning => TargetPeakAdvice.Text;
        private double _targetFullWellPercent = 50;

        /// <summary>User-defined seed test exposure (seconds): the starting point AND the fallback.
        /// 0 = use the imaging block's current exposure as the seed.</summary>
        [JsonProperty] public double SeedExposureSeconds { get => _seedExposureSeconds; set { _seedExposureSeconds = value; RaisePropertyChanged(); } }
        private double _seedExposureSeconds = 0;

        /// <summary>Max measure-and-adjust passes before falling back to the seed.</summary>
        [JsonProperty] public int MaxIterations { get => _maxIterations; set { _maxIterations = value; RaisePropertyChanged(); } }
        private int _maxIterations = 6;

        [JsonProperty] public double MinExposureSeconds { get => _minExposureSeconds; set { _minExposureSeconds = value; RaisePropertyChanged(); } }
        private double _minExposureSeconds = 0.1;
        [JsonProperty] public double MaxExposureSeconds { get => _maxExposureSeconds; set { _maxExposureSeconds = value; RaisePropertyChanged(); } }
        private double _maxExposureSeconds = 120;

        // 1.3.3: SaveConfirmationImage, OutputFolder and UseGaiaProperMotion moved to the plugin page (plugin-wide).
        // Values saved in older sequences are ignored when they load.

        // ── Headroom (v1.2.0): set the exposure safe for the BRIGHTEST the target should get during the
        //    block, not just for the moment it was measured. See Headroom.cs for the physics. ──

        /// <summary>ComboBox items (instance property: WPF bindings don't resolve statics by path).</summary>
        public string[] HeadroomModes => PluginSettings.HeadroomModes;

        /// <summary>How to allow for the peak rising when the seeing improves. "Best seeing" (default)
        /// derives it from BestSeeingArcsec vs the test frame; "Multiplier" uses PeakMultiplier as-is;
        /// "Off" = no seeing allowance (the v1.1 behaviour).</summary>
        [JsonProperty] public string SeeingHeadroomMode { get => _seeingHeadroomMode; set { _seeingHeadroomMode = value; RaisePropertyChanged(); } }
        private string _seeingHeadroomMode = "Best seeing";

        /// <summary>The sharpest seeing (FWHM, arcsec) the site realistically delivers.
        /// 1.3.3: one decimal place.</summary>
        [JsonProperty] public double BestSeeingArcsec { get => bestSeeing; set { bestSeeing = PluginSettings.RoundSeeing(value); RaisePropertyChanged(); } }
        private double bestSeeing = 2.0;

        /// <summary>Used in "Multiplier" mode: how many times higher the peak may climb (1 = none).</summary>
        [JsonProperty] public double PeakMultiplier { get => _peakMultiplier; set { _peakMultiplier = value; RaisePropertyChanged(); } }
        private double _peakMultiplier = 1.5;

        /// <summary>Hours ahead to look for the target climbing to a lower airmass. 0 = no airmass allowance.</summary>
        [JsonProperty] public double AirmassLookAheadHours { get => _airmassLookAheadHours; set { _airmassLookAheadHours = value; RaisePropertyChanged(); } }
        private double _airmassLookAheadHours = 3;

        /// <summary>Extinction, magnitudes per airmass. 0 = typical value for the filter's name.</summary>
        [JsonProperty] public double ExtinctionMagPerAirmass { get => _extinctionMagPerAirmass; set { _extinctionMagPerAirmass = value; RaisePropertyChanged(); } }
        private double _extinctionMagPerAirmass = 0;

        /// <summary>The sensor's physical pixel capacity (e-) from its datasheet. 0 = not used, and full
        /// well is the ADC ceiling. When set, the LOWER of the two is used (same rule as FluxLab).</summary>
        [JsonProperty] public double PixelFullWellElectrons { get => _pixelFullWellElectrons; set { _pixelFullWellElectrons = value; RaisePropertyChanged(); } }
        private double _pixelFullWellElectrons = 0;

        /// <summary>Issue #2: camera gain in electrons per ADC count, used only when the frame's FITS header
        /// has no EGAIN. 0 = header only (a frame without EGAIN then fails, as before).</summary>
        [JsonProperty] public double ManualGainEPerAdu { get => _manualGainEPerAdu; set { _manualGainEPerAdu = value; RaisePropertyChanged(); } }
        private double _manualGainEPerAdu = 0;

        /// <summary>Comparison-star candidate window (report only): stars up to this many magnitudes BRIGHTER than the target.</summary>
        /// <summary>Opens the large-print notes window (the Notes button). Not saved with the sequence.</summary>
        [JsonIgnore] public System.Windows.Input.ICommand ShowNotesCommand => _showNotes ??= new SimpleCommand(NotesWindow.Show);
        private System.Windows.Input.ICommand? _showNotes;

        [JsonProperty] public double CompWindowBrighterMag { get => _compWindowBrighterMag; set { _compWindowBrighterMag = value; RaisePropertyChanged(); } }
        private double _compWindowBrighterMag = 1.0;
        /// <summary>Comparison-star candidate window (report only): stars up to this many magnitudes FAINTER than the target.</summary>
        [JsonProperty] public double CompWindowFainterMag { get => _compWindowFainterMag; set { _compWindowFainterMag = value; RaisePropertyChanged(); } }
        private double _compWindowFainterMag = 3.0;

        // Runtime-only readout of the last run's outcome (not persisted).
        private string lastResult = "";
        public string LastResult { get => lastResult; private set { lastResult = value; RaisePropertyChanged(); } }

        public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) {
            var smartExposure = FindSiblingSmartExposure();
            var takeExposure = smartExposure?.GetTakeExposure();
            _targetLabel = smartExposure == null ? "" : DescribeTarget(smartExposure);
            if (takeExposure == null) {
                Finish(progress, "No Smart Exposure found in this block (the container holding Optimize Exposure, including nested containers) -- nothing updated.");
                return;
            }

            double seed = SeedExposureSeconds > 0
                ? SeedExposureSeconds
                : (takeExposure.ExposureTime > 0 ? takeExposure.ExposureTime : 5.0);
            seed = Math.Clamp(seed, MinExposureSeconds, MaxExposureSeconds);

            var dso = RetrieveTargetContainer(Parent);
            var targetCoords = dso?.Target?.InputCoordinates?.Coordinates;
            string targetName = dso?.Target?.TargetName ?? "target";
            if (string.IsNullOrWhiteSpace(targetName)) { targetName = "target"; }
            if (targetCoords == null) {
                takeExposure.ExposureTime = seed;
                Finish(progress, $"No target coordinates (needs a Deep Sky Object container) -- used seed {seed:F2}s.");
                return;
            }

            // Proper motion (1.3.2): where the star actually is tonight. Falls back to the block's coordinates.
            var measureCoords = targetCoords;
            string pmNote = "";
            if (UseGaiaProperMotion) {
                try {
                    progress?.Report(new ApplicationStatus { Status = "Looking up the target in Gaia DR3 (proper motion)", Source = Name });
                    var c2000 = targetCoords.Transform(Epoch.J2000);
                    var pm = await GaiaProperMotion.ResolveAsync(c2000.RADegrees, c2000.Dec, DateTime.UtcNow, token);
                    if (pm.Match is GaiaProperMotion.Match m) {
                        measureCoords = new Coordinates(Angle.ByDegree(m.RaNow), Angle.ByDegree(m.DecNow), Epoch.J2000);
                        pmNote = $"Proper motion: Gaia DR3 {m.Star.SourceId} (G {m.Star.G:0.0}) is {m.ShiftArcsec:0.0}\" from the target coordinates tonight";
                        Logger.Info($"OptimizeExposure: {pmNote}; pm {m.Star.PmRa:0.0}/{m.Star.PmDec:0.0} mas/yr; path passes {m.MinSepArcsec:0.0}\" from the coordinates; source: {pm.Note}");
                    } else {
                        pmNote = "Proper motion: not applied (" + pm.Note + ")";
                        Logger.Warning("OptimizeExposure: " + pmNote + " -- using the target block's coordinates as they are");
                    }
                } catch (OperationCanceledException) {
                    throw;
                } catch (Exception ex) {
                    pmNote = "Proper motion: not applied (" + ex.Message + ")";
                    Logger.Warning("OptimizeExposure: " + pmNote);
                }
            }

            int gain = takeExposure.Gain;
            int offset = takeExposure.Offset;
            var binning = takeExposure.Binning ?? new BinningMode(1, 1);
            var filter = smartExposure!.GetSwitchFilter()?.Filter;
            // The filter's name picks the typical extinction. When the Smart Exposure leaves its filter at
            // "current" (a separate Switch Filter does the change), use what is in the wheel now: the test
            // frames are taken through it. (12/19: both runs fell back to the unknown-filter 0.20.)
            string? filterName = !string.IsNullOrWhiteSpace(filter?.Name) ? filter!.Name : WheelFilterName();

            // Test frames use the same rounding as the final exposure (whole seconds from 10 s up), so the
            // measured pass is the exposure that gets set.
            double exp = ExposureRounding.Round(seed, MinExposureSeconds, MaxExposureSeconds);
            double targetFrac = Math.Clamp(TargetFullWellPercent, 1, 95) / 100.0;
            const double deadband = 0.05;
            double achievedFrac = double.NaN;
            double? resultExp = null;
            bool converged = false;
            string? lastError = null;

            // Captured data from the latest successful measurement, for the confirmation image.
            float[]? finalPixels = null; int finalW = 0, finalH = 0;
            double finalCx = 0, finalCy = 0, finalRadius = 0;
            double? finalElectrons = null;
            IImageData? finalImageData = null;   // kept to resolve NINA's own target folder for the PNG
            int passesRun = 0;
            double finalWorstFrac = double.NaN;
            HeadroomResult finalHeadroom = HeadroomResult.None;
            double finalFullWellE = 0; string finalFullWellSource = "";
            double finalPassExp = 0, finalPerStoredUnit = 0;
            double finalStoredMax = 65535; string finalRangeSource = "", finalGainSource = "";
            double finalGainE = 0, finalAduScale = 1;

            // Issue #3: the camera's real ADC bit depth (0 = unknown / not connected).
            int cameraBitDepth = 0;
            try { cameraBitDepth = cameraMediator.GetInfo()?.BitDepth ?? 0; } catch { cameraBitDepth = 0; }

            var tempDir = Path.Combine(Path.GetTempPath(), "NINA_OptimizeExposure");
            Directory.CreateDirectory(tempDir);

            int maxIter = Math.Max(1, MaxIterations);
            var passLog = new List<PassInfo>();   // 1.3.3: for the Headroom window
            for (int iter = 0; iter < maxIter; iter++) {
                token.ThrowIfCancellationRequested();
                passesRun = iter + 1;
                progress?.Report(new ApplicationStatus { Status = $"Test exposure {exp:F2}s (pass {iter + 1}/{maxIter})", Source = Name });

                try {
                    var capture = new CaptureSequence {
                        ExposureTime = exp,
                        ImageType = CaptureSequence.ImageTypes.SNAPSHOT,
                        Gain = gain,
                        Offset = offset,
                        Binning = binning,
                        FilterType = filter,
                        TotalExposureCount = 1
                    };
                    var exposureData = await imagingMediator.CaptureImage(capture, token, progress);
                    var imageData = await exposureData.ToImageData(progress, token);
                    int w = imageData.Properties.Width, h = imageData.Properties.Height;
                    var flat = imageData.Data.FlatArray;
                    var pixels = new float[flat.Length];
                    for (int i = 0; i < flat.Length; i++) { pixels[i] = flat[i]; }

                    var psSettings = profileService.ActiveProfile.PlateSolveSettings;
                    var plateSolver = plateSolverFactory.GetPlateSolver(psSettings);
                    var blindSolver = plateSolverFactory.GetBlindSolver(psSettings);
                    var imageSolver = plateSolverFactory.GetImageSolver(plateSolver, blindSolver);
                    var parameter = new PlateSolveParameter {
                        Coordinates = targetCoords,
                        FocalLength = profileService.ActiveProfile.TelescopeSettings.FocalLength,
                        PixelSize = profileService.ActiveProfile.CameraSettings.PixelSize,
                        Binning = (short)binning.X,
                        SearchRadius = psSettings.SearchRadius,
                        Regions = psSettings.Regions,
                        DownSampleFactor = psSettings.DownSampleFactor,
                        MaxObjects = psSettings.MaxObjects,
                        BlindFailoverEnabled = psSettings.BlindFailoverEnabled
                    };
                    var solve = await imageSolver.Solve(imageData, parameter, progress, token);
                    if (solve == null || !solve.Success) { throw new Exception("plate solve failed"); }

                    var pt = measureCoords.XYProjection(
                        solve.Coordinates, new Point(w / 2.0, h / 2.0),
                        solve.Pixscale, solve.Pixscale,
                        360 - solve.PositionAngle, Coordinates.ProjectionType.Gnomonic);
                    double px = solve.Flipped ? (w - pt.X) : pt.X;
                    double py = pt.Y;

                    var fsi = new FileSaveInfo {
                        FilePath = tempDir,
                        FilePattern = "optexp_" + DateTime.UtcNow.Ticks,
                        FileType = FileTypeEnum.FITS
                    };
                    string fitsPath = await imageData.SaveToDisk(fsi, token, true);
                    var header = FitsHeader.Read(fitsPath);

                    var profile = new CoreCameraProfile();
                    CameraProfileResolver.ResolveAduScale(profile, header, pixels);
                    CameraProfileResolver.ResolveGain(profile, header);

                    // Issue #2: manual gain, used only when the header has no EGAIN.
                    double? headerEgain = header.GetDouble("EGAIN");
                    if (headerEgain is double hg && hg > 0) {
                        if (ManualGainEPerAdu > 0 && Math.Abs(ManualGainEPerAdu - hg) / hg > 0.05) {
                            Logger.Warning($"OptimizeExposure: the Gain setting ({ManualGainEPerAdu:0.###} e-/ADU) differs from the frame's EGAIN ({hg:0.###}); using EGAIN.");
                        }
                    } else if (ManualGainEPerAdu > 0) {
                        profile.GainEPerAdu = ManualGainEPerAdu;
                        profile.GainSource = "Gain setting (no EGAIN in header)";
                    }
                    int? bitpix = header.GetInt("BITPIX");
                    TryDelete(fitsPath);

                    if (profile.GainEPerAdu is not double gainE || gainE <= 0) {
                        throw new StopPassesException("no EGAIN in frame header (enter the camera's gain in the Gain setting)");
                    }

                    // Issue #3: full well from the REAL stored maximum (camera bit depth for unscaled data),
                    // not an assumed 0-65,535. Identical to FluxLab's ResolveFullWell for scaled data.
                    var range = SensorRange.StoredMax(bitpix, profile.AduScale, cameraBitDepth);
                    var (fwE, fwSource) = SensorRange.FullWell(range.StoredMax, profile.AduScale, gainE, PixelFullWellElectrons);
                    if (fwE <= 0) { throw new StopPassesException("full well unknown (missing bit depth/gain)"); }
                    profile.FullWellElectrons = fwE;
                    profile.FullWellSource = fwSource;
                    finalStoredMax = range.StoredMax; finalRangeSource = range.Source;
                    finalGainE = gainE; finalGainSource = profile.GainSource;
                    finalAduScale = profile.AduScale is > 0 ? profile.AduScale.Value : 1.0;

                    // The centroider's SNR-optimal radius search works on STORED pixel values, so it needs
                    // electrons per stored unit = EGAIN / ADU scale (3.62 / 16 = 0.226 on a 12-bit ASI183).
                    // Passing raw EGAIN (as FitsPhotometry.Core's own callers do; FluxLab #29) overstates the
                    // electrons 16x and picks too small an aperture (9.5 vs 16.5 px on a real frame).
                    double perStoredUnit = gainE / (profile.AduScale is > 0 ? profile.AduScale.Value : 1.0);
                    var centroid = StarCentroid.TryCentroid(pixels, w, h, px, py, perStoredUnit, peakSearchRadius: 15);
                    if (centroid is not StarCentroid.Result cen) {
                        throw new StopPassesException("no star found at the target position" +
                            (UseGaiaProperMotion && measureCoords == targetCoords ? " (proper motion was not applied -- see log)" : ""));
                    }
                    var aperture = new ApertureGeometry(cen.CenterX, cen.CenterY, cen.Radius, cen.AnnulusInner, cen.AnnulusOuter).Normalized();

                    var analysis = PhotometryEngine.Analyze(pixels, w, h, header, aperture, profile);
                    if (analysis == null || analysis.PeakElectrons is not double peakE) { throw new Exception("photometry failed"); }

                    double divisor = profile.AduScale is > 0 ? profile.AduScale.Value : 1.0;
                    double skyE = (analysis.Aperture.SkyMedian / divisor) * gainE;
                    achievedFrac = peakE / fwE;
                    lastError = null;

                    // Headroom: how much brighter the peak may get later in the block (>= 1).
                    double signalE = Math.Max(0, peakE - skyE);
                    var hr = ComputeHeadroom(analysis.Electrons, signalE, solve.Pixscale, targetCoords, filterName);
                    double worstFrac = (skyE + signalE * hr.Total) / fwE;   // projected peak at the worst case
                    finalWorstFrac = worstFrac; finalHeadroom = hr;
                    passLog.Add(new PassInfo(iter + 1, exp, hr.SeeingNowArcsec, achievedFrac, worstFrac, hr.Total, null));
                    finalFullWellE = fwE; finalFullWellSource = profile.FullWellSource;

                    // Remember this (successful) measurement for the confirmation image.
                    finalPixels = pixels; finalW = w; finalH = h;
                    finalCx = cen.CenterX; finalCy = cen.CenterY; finalRadius = cen.Radius;
                    finalElectrons = analysis.Electrons;
                    finalImageData = imageData;
                    finalPassExp = exp; finalPerStoredUnit = perStoredUnit;

                    progress?.Report(new ApplicationStatus {
                        Status = $"Peak {achievedFrac * 100:F0}% of full well now, projected peak ~{worstFrac * 100:F0}% (peak rise x{hr.Total:0.00}) at {exp:0.##}s",
                        Source = Name
                    });

                    // Converge on the WORST-CASE peak, not today's. With headroom x1 this is exactly v1.1.
                    if (Math.Abs(worstFrac - targetFrac) <= deadband) {
                        resultExp = exp; converged = true; break;
                    }

                    double targetPeakE = targetFrac * fwE;
                    double denom = signalE * hr.Total;
                    double scale = denom > 0 ? (targetPeakE - skyE) / denom : 4.0;
                    scale = Math.Clamp(scale, 0.05, 20.0);
                    double rawNext = exp * scale;
                    double nextExp = ExposureRounding.Round(Math.Clamp(rawNext, MinExposureSeconds, MaxExposureSeconds), MinExposureSeconds, MaxExposureSeconds);

                    if (Math.Abs(nextExp - exp) < 1e-3) {
                        // Same exposure again: either the exposure limit (best achievable), or the rounding step is
                        // already the closest exposure to the target (converged).
                        resultExp = exp; converged = rawNext >= MinExposureSeconds && rawNext <= MaxExposureSeconds; break;
                    }
                    exp = nextExp;
                } catch (OperationCanceledException) {
                    throw;
                } catch (StopPassesException ex) {
                    // Plate solve worked but the measurement cannot: another pass at the SAME exposure would
                    // fail the same way (HD 260655, 12/18: 6 identical passes per filter). Stop now.
                    lastError = ex.Message + " -- stopped after pass " + (iter + 1) + ", a repeat would fail the same way";
                    passLog.Add(new PassInfo(iter + 1, exp, null, double.NaN, double.NaN, double.NaN, ex.Message));
                    progress?.Report(new ApplicationStatus { Status = $"Pass {iter + 1} failed: {ex.Message}", Source = Name });
                    break;
                } catch (Exception ex) {
                    lastError = ex.Message;
                    passLog.Add(new PassInfo(iter + 1, exp, null, double.NaN, double.NaN, double.NaN, ex.Message));
                    progress?.Report(new ApplicationStatus { Status = $"Pass {iter + 1} failed: {ex.Message}", Source = Name });
                }
            }

            string outcome;
            string? compWarning = null;   // 1.3.3: comp candidates that may saturate
            if (resultExp is double computedExp) {
                // Issue #5: whole seconds from 10 s up, nearest 0.1 s below 10 s, kept inside Min/Max.
                double good = ExposureRounding.Round(computedExp, MinExposureSeconds, MaxExposureSeconds);
                takeExposure.ExposureTime = good;
                string peakText = $"peak ~{achievedFrac * 100:F0}% of full well now, projected peak ~{finalWorstFrac * 100:F0}% at {computedExp:0.##}s; {finalHeadroom.Describe()}";
                string roundedText = Math.Abs(good - computedExp) >= 0.005 ? $" (computed {computedExp:0.##}s)" : "";
                outcome = converged
                    ? $"Converged: set {good:0.##}s{roundedText} ({peakText})."
                    : $"Best achievable (clamped at exposure limit): set {good:0.##}s{roundedText} ({peakText}).";
                Logger.Info($"OptimizeExposure: computed {computedExp:F2}s -> set {good:0.##}s (whole seconds from 10 s, 0.1 s below; within {MinExposureSeconds:0.###}-{MaxExposureSeconds:0.###}s)");
                Logger.Info($"OptimizeExposure: full well {finalFullWellE:N0} e- ({finalFullWellSource}); gain {finalGainE:0.###} e-/ADU ({finalGainSource}); ADU scale {finalAduScale:0.##}; pixel max {finalStoredMax:N0} ({finalRangeSource})");

                CompCandidateReport? comps = null;
                if (finalPixels != null && finalPassExp > 0) {
                    try {
                        comps = CompCandidates.Measure(finalPixels, finalW, finalH, finalCx, finalCy, finalRadius,
                            finalPerStoredUnit, 0.98 * finalStoredMax,
                            Math.Max(0, CompWindowBrighterMag), Math.Max(0, CompWindowFainterMag), good / finalPassExp,
                            finalHeadroom.Total, finalFullWellE);
                        if (comps != null) { Logger.Info("OptimizeExposure: " + comps.Describe() + "  [estimate at the chosen exposure; the real comps are picked later]"); }
                        compWarning = comps?.SaturationWarning();
                        if (compWarning != null) {
                            Logger.Warning("OptimizeExposure: " + compWarning + $" [Target peak {TargetFullWellPercent:0.#}%, peak rise x{finalHeadroom.Total:0.00}]");
                            outcome += "  " + compWarning;
                        }
                    } catch (Exception ex) {
                        Logger.Warning("OptimizeExposure: comp-candidate report failed -- " + ex.Message);
                    }
                }

                if (SaveConfirmationImage && finalPixels != null) {
                    try {
                        string folder = ResolveConfirmationFolder(finalImageData, targetName, takeExposure.ImageType, good);
                        string png = SaveConfirmation(finalPixels, finalW, finalH, finalCx, finalCy, finalRadius, targetName, good, finalElectrons,
                                                      achievedFrac, finalWorstFrac, targetFrac, finalHeadroom, finalFullWellE, passesRun, converged, folder, comps, pmNote, compWarning);
                        outcome += $"  Saved {png}";
                    } catch (Exception ex) {
                        Logger.Error("OptimizeExposure: confirmation image failed -- " + ex.Message);
                        outcome += "  (confirmation image failed -- see log)";
                    }
                }
            } else {
                takeExposure.ExposureTime = seed;
                outcome = lastError != null
                    ? $"Failed after {maxIter} passes ({lastError}) -- used seed {seed:F2}s."
                    : $"Did not converge in {maxIter} passes -- used seed {seed:F2}s.";
            }
            try {
                SetLastRun(new LastRunInfo(DateTime.Now, targetName, filterName, targetFrac, passLog,
                    passLog.Any(p => p.Error == null) ? finalHeadroom : null,
                    resultExp is double ce ? ExposureRounding.Round(ce, MinExposureSeconds, MaxExposureSeconds) : null,
                    resultExp != null && converged, outcome, compWarning));
            } catch (Exception ex) { Logger.Warning("OptimizeExposure: could not record the run for the Headroom window -- " + ex.Message); }
            Finish(progress, outcome);
        }

        // ── Annotated confirmation image ─────────────────────────────────────────────────────────
        private string SaveConfirmation(float[] pixels, int w, int h, double cx, double cy, double apRadius,
                                        string? targetName, double exposure, double? electrons,
                                        double peakFrac, double worstFrac, double targetFrac, HeadroomResult headroom,
                                        double fullWellE, int passes, bool converged, string folder, CompCandidateReport? comps,
                                        string pmNote = "", string? compWarning = null) {
            // Display stretch: 1st / 99.5th percentile from a subsample.
            int n = pixels.Length;
            int stepPx = Math.Max(1, n / 50000);
            var sample = new List<float>(n / stepPx + 1);
            for (int i = 0; i < n; i += stepPx) { float v = pixels[i]; if (float.IsFinite(v)) { sample.Add(v); } }
            sample.Sort();
            double lo = sample.Count > 0 ? sample[(int)(sample.Count * 0.01)] : 0;
            double hi = sample.Count > 0 ? sample[Math.Min(sample.Count - 1, (int)(sample.Count * 0.995))] : lo + 1;
            if (hi <= lo) { hi = lo + 1; }
            double invRange = 255.0 / (hi - lo);

            var gray = new byte[n];
            for (int i = 0; i < n; i++) {
                double t = (pixels[i] - lo) * invRange;
                gray[i] = t <= 0 ? (byte)0 : (t >= 255 ? (byte)255 : (byte)t);
            }

            const int maxDim = 1400;
            double scale = Math.Min(1.0, (double)maxDim / Math.Max(w, h));
            int ow = Math.Max(1, (int)Math.Round(w * scale));
            int oh = Math.Max(1, (int)Math.Round(h * scale));

            Directory.CreateDirectory(folder);
            string safeName = string.Concat((targetName ?? "target").Split(Path.GetInvalidFileNameChars()));
            if (string.IsNullOrWhiteSpace(safeName)) { safeName = "target"; }
            string path = Path.Combine(folder, $"{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.png");

            var disp = Application.Current?.Dispatcher
                ?? throw new Exception("no UI dispatcher available to render the confirmation image");

            disp.Invoke(() => {
                var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, gray, w);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen()) {
                    dc.DrawImage(src, new Rect(0, 0, ow, oh));

                    double mx = cx * scale, my = cy * scale;
                    double mr = Math.Max(apRadius * scale, 10);
                    var markerBrush = new SolidColorBrush(Color.FromRgb(60, 255, 90));
                    var compBrush = new SolidColorBrush(Color.FromRgb(70, 200, 255));
                    var riskBrush = new SolidColorBrush(Color.FromRgb(255, 150, 40));   // 1.3.3: may saturate
                    var ring = new Pen(markerBrush, 2);
                    dc.DrawEllipse(null, ring, new Point(mx, my), mr, mr);
                    var tick = new Pen(markerBrush, 1.5);
                    dc.DrawLine(tick, new Point(mx - mr - 6, my), new Point(mx - mr + 2, my));
                    dc.DrawLine(tick, new Point(mx + mr - 2, my), new Point(mx + mr + 6, my));
                    dc.DrawLine(tick, new Point(mx, my - mr - 6), new Point(mx, my - mr + 2));
                    dc.DrawLine(tick, new Point(mx, my + mr - 2), new Point(mx, my + mr + 6));

                    var lines = new List<string> {
                        targetName ?? "target",
                        $"Exposure: {exposure:0.##} s",
                        electrons is double e ? $"Total: {e:N0} e-" : "Total: n/a",
                        double.IsFinite(peakFrac)
                            ? $"Peak now: {peakFrac * 100:F0}% of full well ({fullWellE:N0} e-)"
                            : "Peak now: n/a",
                        double.IsFinite(worstFrac)
                            ? $"Projected peak: {worstFrac * 100:F0}% (target {targetFrac * 100:F0}%)"
                            : "Projected peak: n/a",
                        headroom.Describe(),
                        $"Passes: {passes}" + (converged ? "" : "  (clamped at exposure limit)")
                    };
                    if (!string.IsNullOrEmpty(pmNote)) { lines.Add(pmNote); }
                    // 1.3.3: a small ring in front of a line says which rings in the picture it describes (a legend).
                    var legend = new Dictionary<int, Brush> { [0] = markerBrush };
                    if (comps != null) {
                        legend[lines.Count] = compBrush;
                        // Split the one-line summary over two PNG lines so it stays readable.
                        var parts = comps.Describe().Split(" | ");
                        lines.Add(parts[0]);
                        if (parts.Length > 1) { lines.Add("   " + string.Join(" | ", parts.Skip(1))); }
                        // Small cyan rings on the candidates, so it is clear which stars were counted.
                        var cPen = new Pen(compBrush, 1.2);
                        var rPen = new Pen(riskBrush, 2.4);
                        foreach (var c in comps.Candidates) {
                            double rr = Math.Max(apRadius * scale, 6);
                            dc.DrawEllipse(null, c.AtRisk ? rPen : cPen, new Point(c.X * scale, c.Y * scale), rr, rr);
                        }
                    }
                    var lineBrush = new Dictionary<int, Brush>();
                    if (!string.IsNullOrEmpty(compWarning)) {
                        // 1.3.3: orange line; its legend ring matches the orange rings on the at-risk candidates.
                        legend[lines.Count] = riskBrush;
                        int cut = compWarning.IndexOf(". ", StringComparison.Ordinal);   // two lines, so it fits
                        lineBrush[lines.Count] = riskBrush;
                        lines.Add(cut > 0 ? compWarning[..(cut + 1)] : compWarning);
                        if (cut > 0) { lineBrush[lines.Count] = riskBrush; lines.Add("   " + compWarning[(cut + 2)..]); }
                    }
                    double y = 8;
                    const double gutter = 24;   // room for the legend rings; every line is indented the same
                    for (int li = 0; li < lines.Count; li++) {
                        var ft = new FormattedText(lines[li], CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                            new Typeface("Segoe UI"), 18, lineBrush.TryGetValue(li, out var fb) ? fb : Brushes.White, 1.0);
                        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), null,
                            new Rect(6, y - 2, ft.Width + gutter + 10, ft.Height + 2));
                        if (legend.TryGetValue(li, out var lb)) {
                            dc.DrawEllipse(null, new Pen(lb, 2), new Point(10 + gutter / 2 - 2, y + ft.Height / 2), 7, 7);
                        }
                        dc.DrawText(ft, new Point(10 + gutter, y));
                        y += ft.Height + 4;
                    }
                }
                var rtb = new RenderTargetBitmap(ow, oh, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var outFs = new FileStream(path, FileMode.Create, FileAccess.Write);
                enc.Save(outFs);
            });

            Logger.Info($"OptimizeExposure: saved confirmation image {path}");
            return path;
        }

        /// <summary>
        /// Where the confirmation PNG goes. Priority: the plugin page's PNG folder if set; else the folder
        /// NINA will save this target's frames into, resolved with NINA's OWN file-pattern engine from the
        /// active profile (Options > Imaging > Image file pattern) -- e.g. "D:\NINA Acquisitions\HD 189733 b\
        /// 2026-12-11\LIGHT\R". NINA only creates that folder when it saves the first frame, which comes AFTER
        /// this instruction, so the caller creates it. Falls back to Documents\OptimizeExposure if resolution fails.
        /// </summary>
        private string ResolveConfirmationFolder(IImageData? imageData, string targetName, string? imageType, double exposure) {
            if (!string.IsNullOrWhiteSpace(OutputFolder)) { return OutputFolder; }
            string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OptimizeExposure");
            if (imageData == null) { return fallback; }
            try {
                // The test frame was a SNAPSHOT with no target attached; dress its metadata the way the imaging
                // exposure's will be, so $$TARGETNAME$$ / $$IMAGETYPE$$ / $$EXPOSURETIME$$ resolve the same.
                string type = string.IsNullOrWhiteSpace(imageType) ? "LIGHT" : imageType!;
                imageData.MetaData.Target.Name = targetName;
                imageData.MetaData.Image.ImageType = type;
                imageData.MetaData.Image.ExposureTime = exposure;

                var fileSettings = profileService.ActiveProfile.ImageFileSettings;
                string relative = imageData.GetImagePatterns().GetImageFileString(fileSettings.GetFilePattern(type));
                string? dir = Path.GetDirectoryName(Path.Combine(fileSettings.FilePath, relative));
                if (string.IsNullOrWhiteSpace(dir)) { return fallback; }
                Logger.Info($"OptimizeExposure: confirmation image folder resolved from NINA file pattern -> {dir}");
                return dir;
            } catch (Exception ex) {
                Logger.Warning("OptimizeExposure: could not resolve NINA's target folder (" + ex.Message + "); using " + fallback);
                return fallback;
            }
        }

        private string _targetLabel = "";

        private void Finish(IProgress<ApplicationStatus>? progress, string outcome) {
            if (!string.IsNullOrEmpty(_targetLabel)) { outcome = $"[{_targetLabel}] " + outcome; }
            Logger.Info("OptimizeExposure: " + outcome);
            SetResult(outcome);
            progress?.Report(new ApplicationStatus { Status = outcome, Source = Name });
        }

        private void SetResult(string text) {
            var disp = Application.Current?.Dispatcher;
            if (disp != null && !disp.CheckAccess()) { disp.BeginInvoke((Action)(() => LastResult = text)); } else { LastResult = text; }
        }

        // ── Headroom ────────────────────────────────────────────────────────────────────────────
        private HeadroomResult ComputeHeadroom(double? totalFluxE, double peakSignalE, double arcsecPerPixel,
                                               Coordinates target, string? filterName) {
            double? seeingNow = totalFluxE is double flux && Headroom.EffectiveFwhmPx(flux, peakSignalE) is double fwhmPx
                                && arcsecPerPixel > 0 ? fwhmPx * arcsecPerPixel : null;
            return ComputeHeadroomFor(seeingNow, target, filterName, DateTime.UtcNow);
        }

        /// <summary>Headroom from this instruction's settings, given the star's size now (FWHM, arcsec; measured on a
        /// test frame, or the Headroom window's example) and the target. Used by a run and by the Headroom window.</summary>
        internal HeadroomResult ComputeHeadroomFor(double? seeingNowArcsec, Coordinates? target, string? filterName, DateTime utc) {
            // Seeing
            double seeing = 1.0; string seeingNote;
            string mode = SeeingHeadroomMode ?? "Best seeing";
            if (mode == "Off") {
                seeingNote = "off";
            } else if (mode == "Multiplier") {
                seeing = Math.Max(1.0, PeakMultiplier);
                seeingNote = $"fixed multiplier {PeakMultiplier:0.0#}";
            } else if (seeingNowArcsec is double sNow && sNow > 0) {
                seeing = Headroom.SeeingFactor(sNow, BestSeeingArcsec, 1.0);
                seeingNote = $"{sNow:0.0}\" now -> Best seeing {BestSeeingArcsec:0.0}\"";
            } else {
                seeingNote = "couldn't estimate this frame's seeing - none applied";
            }
            double? xNowOut = null, xMinOut = null, kOut = null;

            // Airmass
            double airmass = 1.0; string airmassNote;
            if (AirmassLookAheadHours <= 0) {
                airmassNote = "off";
            } else if (target == null) {
                airmassNote = "no target coordinates - none applied";
            } else {
                var astro = profileService.ActiveProfile.AstrometrySettings;
                double k = ExtinctionMagPerAirmass > 0 ? ExtinctionMagPerAirmass : Headroom.TypicalExtinction(filterName);
                kOut = k;
                var jnow = target.Transform(Epoch.JNOW);   // altitude needs today's equinox, not J2000
                var xs = Headroom.AirmassNowAndMin(jnow.RA, jnow.Dec, astro.Latitude, astro.Longitude,
                                                   utc, AirmassLookAheadHours);
                if (xs is (double xNow, double xMin)) {
                    airmass = Headroom.AirmassFactor(xNow, xMin, k);
                    airmassNote = $"airmass {xNow:0.00} now -> {xMin:0.00} lowest in next {AirmassLookAheadHours:0.#} h, extinction {k:0.00} mag/airmass";
                    xNowOut = xNow; xMinOut = xMin;
                } else {
                    airmassNote = "target below 10 deg - none applied";
                }
            }
            return new HeadroomResult(seeing, airmass, seeingNote, airmassNote) {
                Mode = mode, SeeingNowArcsec = seeingNowArcsec, BestSeeingArcsec = BestSeeingArcsec,
                AirmassNow = xNowOut, AirmassMin = xMinOut, ExtinctionK = kOut, LookAheadHours = AirmassLookAheadHours
            };
        }

        // ── Sequence-tree helpers ────────────────────────────────────────────────────────────────
        /// <summary>
        /// Finds the Smart Exposure this instruction should update: searched ONLY within the
        /// container holding this instruction (its "block", e.g. an "R Filter" container),
        /// including nested containers such as a Sequential Instruction Set. Items after this
        /// instruction are preferred, then items before it. It never reaches into other blocks:
        /// up to v1.2.1 a Smart Exposure nested one level down was missed and the first Smart
        /// Exposure of the whole target (usually another filter's) was updated instead.
        /// </summary>
        private SmartExposure? FindSiblingSmartExposure() {
            var parent = Parent;
            if (parent == null) { return null; }
            var siblings = parent.Items.ToList();
            int myIndex = siblings.IndexOf(this);
            foreach (var item in siblings.Skip(myIndex + 1).Concat(siblings.Take(Math.Max(myIndex, 0)))) {
                if (item is SmartExposure se) { return se; }
                if (item is ISequenceContainer c && FindDescendant<SmartExposure>(c) is SmartExposure nested) { return nested; }
            }
            return null;
        }

        /// <summary>Human label for the updated Smart Exposure, for the log: block name + filter.</summary>
        private string DescribeTarget(SmartExposure se) {
            string block = Parent?.Name ?? "?";
            string? f = se.GetSwitchFilter()?.Filter?.Name;
            return string.IsNullOrWhiteSpace(f) ? $"Smart Exposure in '{block}'" : $"Smart Exposure in '{block}' (filter {f})";
        }

        private IDeepSkyObjectContainer? RetrieveTargetContainer(ISequenceContainer? p)
            => p == null ? null : (p as IDeepSkyObjectContainer) ?? RetrieveTargetContainer(p.Parent);

        private static T? FindDescendant<T>(ISequenceContainer c) where T : class {
            foreach (var item in c.Items) {
                if (item is T hit) { return hit; }
                if (item is ISequenceContainer child) {
                    var found = FindDescendant<T>(child);
                    if (found != null) { return found; }
                }
            }
            return null;
        }

        private static void TryDelete(string path) {
            try { if (File.Exists(path)) { File.Delete(path); } } catch { }
        }

        public override object Clone() {
            var clone = new OptimizeExposureInstruction(profileService, cameraMediator, imagingMediator,
                filterWheelMediator, telescopeMediator, plateSolverFactory);
            clone.CopyMetaData(this);
            // 1.3.3: NINA makes a new instruction by cloning its sidebar prototype (no parent). The constructor
            // has already given the clone the CURRENT plugin-page defaults; copying the prototype's values would
            // bring back the defaults as they were when NINA started. Copies of an instruction that sits in a
            // sequence (copy/paste, templates) keep that instruction's values.
            if (Parent == null) { return clone; }
            clone.TargetFullWellPercent = TargetFullWellPercent;
            clone.SeedExposureSeconds = SeedExposureSeconds;
            clone.MaxIterations = MaxIterations;
            clone.MinExposureSeconds = MinExposureSeconds;
            clone.MaxExposureSeconds = MaxExposureSeconds;
            clone.SeeingHeadroomMode = SeeingHeadroomMode;
            clone.BestSeeingArcsec = BestSeeingArcsec;
            clone.PeakMultiplier = PeakMultiplier;
            clone.AirmassLookAheadHours = AirmassLookAheadHours;
            clone.ExtinctionMagPerAirmass = ExtinctionMagPerAirmass;
            clone.PixelFullWellElectrons = PixelFullWellElectrons;
            clone.ManualGainEPerAdu = ManualGainEPerAdu;
            clone.CompWindowBrighterMag = CompWindowBrighterMag;
            clone.CompWindowFainterMag = CompWindowFainterMag;
            return clone;
        }

        public override string ToString() => $"Category: {Category}, Item: {nameof(OptimizeExposureInstruction)}";
    }

    /// <summary>A failure that another pass at the same exposure cannot fix (1.3.2): stop the passes.</summary>
    internal sealed class StopPassesException : Exception {
        public StopPassesException(string message) : base(message) { }
    }
}
