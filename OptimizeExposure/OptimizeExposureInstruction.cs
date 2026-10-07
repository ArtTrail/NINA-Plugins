using System;
using System.IO;
using System.Linq;
using System.ComponentModel.Composition;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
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
    /// Photometry runs on the SAME in-memory pixels that were plate-solved (so the pixel coordinate
    /// frames match); the test frame is saved to a temp FITS only to read EGAIN/BITPIX from its header.
    /// </summary>
    [ExportMetadata("Name", "Optimize Exposure for Photometry")]
    [ExportMetadata("Description", "Takes a test frame, locates the target by plate solve, and sets the imaging exposure so the target peaks at a chosen % of full well (default 50%).")]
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
        }

        /// <summary>Target peak signal, as a percentage of full well. ~50% maximizes SNR while
        /// keeping headroom from saturation (better seeing raises the peak).</summary>
        [JsonProperty] public double TargetFullWellPercent { get; set; } = 50;

        /// <summary>Seed test exposure (seconds). 0 = use the imaging block's current exposure.</summary>
        [JsonProperty] public double TestExposureSeconds { get; set; } = 0;

        /// <summary>Safety cap on the number of measure-and-adjust passes.</summary>
        [JsonProperty] public int MaxIterations { get; set; } = 6;

        [JsonProperty] public double MinExposureSeconds { get; set; } = 0.1;
        [JsonProperty] public double MaxExposureSeconds { get; set; } = 120;

        public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) {
            var smartExposure = FindSiblingSmartExposure()
                ?? throw new Exception("Optimize Exposure: no Smart Exposure found in this target block to optimize.");
            var takeExposure = smartExposure.GetTakeExposure()
                ?? throw new Exception("Optimize Exposure: the Smart Exposure has no Take Exposure to set.");
            var targetCoords = FindTargetCoordinates()
                ?? throw new Exception("Optimize Exposure: no target coordinates found (this must live inside a Deep Sky Object / target container).");

            // Match the imaging configuration so the test frame is representative.
            int gain = takeExposure.Gain;
            int offset = takeExposure.Offset;
            var binning = takeExposure.Binning ?? new BinningMode(1, 1);
            var filter = smartExposure.GetSwitchFilter()?.Filter;

            double exp = TestExposureSeconds > 0
                ? TestExposureSeconds
                : (takeExposure.ExposureTime > 0 ? takeExposure.ExposureTime : 5.0);

            double targetFrac = Math.Clamp(TargetFullWellPercent, 1, 95) / 100.0;
            const double deadband = 0.05;   // +/- 5% of full well
            double achievedFrac = double.NaN;
            bool converged = false;

            var tempDir = Path.Combine(Path.GetTempPath(), "NINA_OptimizeExposure");
            Directory.CreateDirectory(tempDir);

            int maxIter = Math.Max(1, MaxIterations);
            for (int iter = 0; iter < maxIter; iter++) {
                token.ThrowIfCancellationRequested();
                progress?.Report(new ApplicationStatus { Status = $"Test exposure {exp:F2}s (pass {iter + 1}/{maxIter})", Source = Name });

                // --- capture a test frame -------------------------------------------------------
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

                // --- plate solve the held image -------------------------------------------------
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
                if (solve == null || !solve.Success) {
                    throw new Exception("Optimize Exposure: plate solve of the test frame failed.");
                }

                // target RA/Dec -> pixel (handle flip)
                var pt = targetCoords.XYProjection(
                    solve.Coordinates, new Point(w / 2.0, h / 2.0),
                    solve.Pixscale, solve.Pixscale,
                    360 - solve.PositionAngle, Coordinates.ProjectionType.Gnomonic);
                double sx = solve.Flipped ? (w - pt.X) : pt.X;
                double sy = pt.Y;

                // --- save a temp FITS, read its header (EGAIN/BITPIX) ---------------------------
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
                CameraProfileResolver.ResolveFullWell(profile, header);
                TryDelete(fitsPath);

                if (profile.GainEPerAdu is not double gainE || gainE <= 0) {
                    throw new Exception("Optimize Exposure: no EGAIN in the frame header -- can't convert to electrons. Check that NINA writes EGAIN for this camera.");
                }
                if (profile.FullWellElectrons is not double fwE || fwE <= 0) {
                    throw new Exception("Optimize Exposure: could not determine full well (missing BITPIX/gain).");
                }

                // --- measure the target star ----------------------------------------------------
                // Wider peak-search window: a plate-solve/catalogue seed has a larger error budget.
                var centroid = StarCentroid.TryCentroid(pixels, w, h, sx, sy, profile.GainEPerAdu, peakSearchRadius: 15);
                if (centroid is not StarCentroid.Result cen) {
                    throw new Exception("Optimize Exposure: no star found at the target position in the test frame.");
                }
                var aperture = new ApertureGeometry(cen.CenterX, cen.CenterY, cen.Radius, cen.AnnulusInner, cen.AnnulusOuter).Normalized();

                var result = PhotometryEngine.Analyze(pixels, w, h, header, aperture, profile);
                if (result == null || result.PeakElectrons is not double peakE) {
                    throw new Exception("Optimize Exposure: photometry failed on the test frame.");
                }

                double divisor = profile.AduScale is > 0 ? profile.AduScale.Value : 1.0;
                double skyE = (result.Aperture.SkyMedian / divisor) * gainE;
                achievedFrac = peakE / fwE;

                progress?.Report(new ApplicationStatus {
                    Status = $"Peak {achievedFrac * 100:F0}% of full well ({peakE:N0} e-) at {exp:F2}s",
                    Source = Name
                });

                if (Math.Abs(achievedFrac - targetFrac) <= deadband) {
                    converged = true;
                    break;
                }

                // --- compute the next exposure for the target peak ------------------------------
                double targetPeakE = targetFrac * fwE;
                double denom = peakE - skyE;
                double scale = denom > 0 ? (targetPeakE - skyE) / denom : 4.0; // undetected -> go longer
                scale = Math.Clamp(scale, 0.05, 20.0);
                double nextExp = Math.Clamp(exp * scale, MinExposureSeconds, MaxExposureSeconds);

                if (Math.Abs(nextExp - exp) < 1e-3) {
                    // Hit a clamp (too faint for max, or too bright for min) -- can't improve further.
                    break;
                }
                exp = nextExp;
            }

            takeExposure.ExposureTime = exp;

            string msg = double.IsNaN(achievedFrac)
                ? $"Set imaging exposure to {exp:F2}s."
                : converged
                    ? $"Converged: set imaging exposure to {exp:F2}s (peak ~{achievedFrac * 100:F0}% full well)."
                    : $"Did not fully converge; set imaging exposure to {exp:F2}s (last peak ~{achievedFrac * 100:F0}% full well).";
            Logger.Info("OptimizeExposure: " + msg);
            progress?.Report(new ApplicationStatus { Status = msg, Source = Name });
        }

        // ── Sequence-tree helpers ────────────────────────────────────────────────────────────────
        private SmartExposure FindSiblingSmartExposure() {
            var parent = Parent;
            if (parent == null) { return null; }
            var siblings = parent.Items;
            int myIndex = siblings.IndexOf(this);
            var se = siblings.Skip(myIndex + 1).OfType<SmartExposure>().FirstOrDefault()
                     ?? siblings.OfType<SmartExposure>().FirstOrDefault();
            if (se != null) { return se; }

            var target = RetrieveTargetContainer(parent);
            ISequenceContainer scope = (ISequenceContainer)target ?? ItemUtility.GetRootContainer(parent);
            return scope == null ? null : FindDescendant<SmartExposure>(scope);
        }

        private IDeepSkyObjectContainer RetrieveTargetContainer(ISequenceContainer p)
            => p == null ? null : (p as IDeepSkyObjectContainer) ?? RetrieveTargetContainer(p.Parent);

        private static T FindDescendant<T>(ISequenceContainer c) where T : class {
            foreach (var item in c.Items) {
                if (item is T hit) { return hit; }          // SmartExposure IS a container -> check before recursing
                if (item is ISequenceContainer child) {
                    var found = FindDescendant<T>(child);
                    if (found != null) { return found; }
                }
            }
            return null;
        }

        private Coordinates FindTargetCoordinates() {
            var dso = RetrieveTargetContainer(Parent);
            return dso?.Target?.InputCoordinates?.Coordinates;
        }

        private static void TryDelete(string path) {
            try { if (File.Exists(path)) { File.Delete(path); } } catch { }
        }

        public override object Clone() {
            var clone = new OptimizeExposureInstruction(profileService, cameraMediator, imagingMediator,
                filterWheelMediator, telescopeMediator, plateSolverFactory);
            clone.CopyMetaData(this);
            clone.TargetFullWellPercent = TargetFullWellPercent;
            clone.TestExposureSeconds = TestExposureSeconds;
            clone.MaxIterations = MaxIterations;
            clone.MinExposureSeconds = MinExposureSeconds;
            clone.MaxExposureSeconds = MaxExposureSeconds;
            return clone;
        }

        public override string ToString() => $"Category: {Category}, Item: {nameof(OptimizeExposureInstruction)}";
    }
}
