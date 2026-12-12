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
    [ExportMetadata("Description", "Takes a test frame, locates the target by plate solve, and sets the imaging exposure so the target peaks at a chosen % of full well (default 50%). Saves an annotated confirmation image; falls back to the seed exposure on failure.")]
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

        /// <summary>Target peak signal, as a percentage of full well (~50% = best SNR with headroom).</summary>
        [JsonProperty] public double TargetFullWellPercent { get; set; } = 50;

        /// <summary>User-defined seed test exposure (seconds): the starting point AND the fallback.
        /// 0 = use the imaging block's current exposure as the seed.</summary>
        [JsonProperty] public double SeedExposureSeconds { get; set; } = 0;

        /// <summary>Max measure-and-adjust passes before falling back to the seed.</summary>
        [JsonProperty] public int MaxIterations { get; set; } = 6;

        [JsonProperty] public double MinExposureSeconds { get; set; } = 0.1;
        [JsonProperty] public double MaxExposureSeconds { get; set; } = 120;

        /// <summary>Save an annotated confirmation PNG after a successful measurement.</summary>
        [JsonProperty] public bool SaveConfirmationImage { get; set; } = true;

        /// <summary>Folder for the confirmation PNGs. Blank = the folder NINA saves this target's frames to (fallback Documents\OptimizeExposure).</summary>
        [JsonProperty] public string OutputFolder { get; set; } = "";

        // Runtime-only readout of the last run's outcome (not persisted).
        private string lastResult = "";
        public string LastResult { get => lastResult; private set { lastResult = value; RaisePropertyChanged(); } }

        public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) {
            var smartExposure = FindSiblingSmartExposure();
            var takeExposure = smartExposure?.GetTakeExposure();
            if (takeExposure == null) {
                Finish(progress, "No Smart Exposure found in this target block to optimize.");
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

            int gain = takeExposure.Gain;
            int offset = takeExposure.Offset;
            var binning = takeExposure.Binning ?? new BinningMode(1, 1);
            var filter = smartExposure!.GetSwitchFilter()?.Filter;

            double exp = seed;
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

            var tempDir = Path.Combine(Path.GetTempPath(), "NINA_OptimizeExposure");
            Directory.CreateDirectory(tempDir);

            int maxIter = Math.Max(1, MaxIterations);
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

                    var pt = targetCoords.XYProjection(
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
                    CameraProfileResolver.ResolveFullWell(profile, header);
                    TryDelete(fitsPath);

                    if (profile.GainEPerAdu is not double gainE || gainE <= 0) { throw new Exception("no EGAIN in frame header"); }
                    if (profile.FullWellElectrons is not double fwE || fwE <= 0) { throw new Exception("full well unknown (missing BITPIX/gain)"); }

                    var centroid = StarCentroid.TryCentroid(pixels, w, h, px, py, profile.GainEPerAdu, peakSearchRadius: 15);
                    if (centroid is not StarCentroid.Result cen) { throw new Exception("no star found at the target position"); }
                    var aperture = new ApertureGeometry(cen.CenterX, cen.CenterY, cen.Radius, cen.AnnulusInner, cen.AnnulusOuter).Normalized();

                    var analysis = PhotometryEngine.Analyze(pixels, w, h, header, aperture, profile);
                    if (analysis == null || analysis.PeakElectrons is not double peakE) { throw new Exception("photometry failed"); }

                    double divisor = profile.AduScale is > 0 ? profile.AduScale.Value : 1.0;
                    double skyE = (analysis.Aperture.SkyMedian / divisor) * gainE;
                    achievedFrac = peakE / fwE;
                    lastError = null;

                    // Remember this (successful) measurement for the confirmation image.
                    finalPixels = pixels; finalW = w; finalH = h;
                    finalCx = cen.CenterX; finalCy = cen.CenterY; finalRadius = cen.Radius;
                    finalElectrons = analysis.Electrons;
                    finalImageData = imageData;

                    progress?.Report(new ApplicationStatus {
                        Status = $"Peak {achievedFrac * 100:F0}% of full well ({peakE:N0} e-) at {exp:F2}s",
                        Source = Name
                    });

                    if (Math.Abs(achievedFrac - targetFrac) <= deadband) {
                        resultExp = exp; converged = true; break;
                    }

                    double targetPeakE = targetFrac * fwE;
                    double denom = peakE - skyE;
                    double scale = denom > 0 ? (targetPeakE - skyE) / denom : 4.0;
                    scale = Math.Clamp(scale, 0.05, 20.0);
                    double nextExp = Math.Clamp(exp * scale, MinExposureSeconds, MaxExposureSeconds);

                    if (Math.Abs(nextExp - exp) < 1e-3) {
                        resultExp = exp; break;   // hit the exposure clamp -> best achievable
                    }
                    exp = nextExp;
                } catch (OperationCanceledException) {
                    throw;
                } catch (Exception ex) {
                    lastError = ex.Message;
                    progress?.Report(new ApplicationStatus { Status = $"Pass {iter + 1} failed: {ex.Message}", Source = Name });
                }
            }

            string outcome;
            if (resultExp is double good) {
                takeExposure.ExposureTime = good;
                outcome = converged
                    ? $"Converged: set {good:F2}s (peak ~{achievedFrac * 100:F0}% full well)."
                    : $"Best achievable (clamped): set {good:F2}s (peak ~{achievedFrac * 100:F0}% full well).";

                if (SaveConfirmationImage && finalPixels != null) {
                    try {
                        string folder = ResolveConfirmationFolder(finalImageData, targetName, takeExposure.ImageType, good);
                        string png = SaveConfirmation(finalPixels, finalW, finalH, finalCx, finalCy, finalRadius, targetName, good, finalElectrons,
                                                      achievedFrac, targetFrac, passesRun, converged, folder);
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
            Finish(progress, outcome);
        }

        // ── Annotated confirmation image ─────────────────────────────────────────────────────────
        private string SaveConfirmation(float[] pixels, int w, int h, double cx, double cy, double apRadius,
                                        string? targetName, double exposure, double? electrons,
                                        double peakFrac, double targetFrac, int passes, bool converged, string folder) {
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
                    var ring = new Pen(markerBrush, 2);
                    dc.DrawEllipse(null, ring, new Point(mx, my), mr, mr);
                    var tick = new Pen(markerBrush, 1.5);
                    dc.DrawLine(tick, new Point(mx - mr - 6, my), new Point(mx - mr + 2, my));
                    dc.DrawLine(tick, new Point(mx + mr - 2, my), new Point(mx + mr + 6, my));
                    dc.DrawLine(tick, new Point(mx, my - mr - 6), new Point(mx, my - mr + 2));
                    dc.DrawLine(tick, new Point(mx, my + mr - 2), new Point(mx, my + mr + 6));

                    var lines = new List<string> {
                        targetName ?? "target",
                        $"Exposure: {exposure:F2} s",
                        electrons is double e ? $"Total: {e:N0} e-" : "Total: n/a",
                        double.IsFinite(peakFrac)
                            ? $"Peak: {peakFrac * 100:F0}% of full well (target {targetFrac * 100:F0}%)"
                            : "Peak: n/a",
                        $"Passes: {passes}" + (converged ? "" : "  (clamped at exposure limit)")
                    };
                    double y = 8;
                    foreach (var ln in lines) {
                        var ft = new FormattedText(ln, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                            new Typeface("Segoe UI"), 18, Brushes.White, 1.0);
                        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), null,
                            new Rect(6, y - 2, ft.Width + 10, ft.Height + 2));
                        dc.DrawText(ft, new Point(10, y));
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
        /// Where the confirmation PNG goes. Priority: the instruction's Output folder if set; else the folder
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

        private void Finish(IProgress<ApplicationStatus>? progress, string outcome) {
            Logger.Info("OptimizeExposure: " + outcome);
            SetResult(outcome);
            progress?.Report(new ApplicationStatus { Status = outcome, Source = Name });
        }

        private void SetResult(string text) {
            var disp = Application.Current?.Dispatcher;
            if (disp != null && !disp.CheckAccess()) { disp.BeginInvoke((Action)(() => LastResult = text)); } else { LastResult = text; }
        }

        // ── Sequence-tree helpers ────────────────────────────────────────────────────────────────
        private SmartExposure? FindSiblingSmartExposure() {
            var parent = Parent;
            if (parent == null) { return null; }
            var siblings = parent.Items;
            int myIndex = siblings.IndexOf(this);
            var se = siblings.Skip(myIndex + 1).OfType<SmartExposure>().FirstOrDefault()
                     ?? siblings.OfType<SmartExposure>().FirstOrDefault();
            if (se != null) { return se; }

            var target = RetrieveTargetContainer(parent);
            ISequenceContainer? scope = (ISequenceContainer?)target ?? ItemUtility.GetRootContainer(parent);
            return scope == null ? null : FindDescendant<SmartExposure>(scope);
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
            clone.TargetFullWellPercent = TargetFullWellPercent;
            clone.SeedExposureSeconds = SeedExposureSeconds;
            clone.MaxIterations = MaxIterations;
            clone.MinExposureSeconds = MinExposureSeconds;
            clone.MaxExposureSeconds = MaxExposureSeconds;
            clone.SaveConfirmationImage = SaveConfirmationImage;
            clone.OutputFolder = OutputFolder;
            return clone;
        }

        public override string ToString() => $"Category: {Category}, Item: {nameof(OptimizeExposureInstruction)}";
    }
}
