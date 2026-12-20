using System;
using System.Collections.Generic;
using System.Linq;

namespace ArtTrail.OptimizeExposure {

    /// <summary>One comparison-star candidate measured in the test frame.</summary>
    /// <remarks>WorstPeakFrac (1.3.3): the candidate's brightest pixel at the chosen exposure in the WORST case
    /// (the same seeing + airmass headroom as the target), as a fraction of full well.</remarks>
    public sealed record CompCandidate(double X, double Y, double Electrons, double DeltaMag, double WorstPeakFrac = double.NaN) {
        /// <summary>At or above this fraction of full well a candidate counts as likely to saturate.</summary>
        public const double RiskFrac = 0.98;
        public bool AtRisk => double.IsFinite(WorstPeakFrac) && WorstPeakFrac >= RiskFrac;
    }

    /// <summary>Summary of the comparison-star candidates, scaled to the chosen exposure.</summary>
    public sealed record CompCandidateReport(
        double BrighterMag, double FainterMag,
        double TargetElectrons,
        IReadOnlyList<CompCandidate> Candidates,   // electrons already scaled to the chosen exposure
        int SaturatedInWindow) {

        public int Count => Candidates.Count;

        /// <summary>1.3.3: candidates whose worst-case peak reaches saturation at the chosen exposure.</summary>
        public IReadOnlyList<CompCandidate> AtRisk => Candidates.Where(c => c.AtRisk).OrderByDescending(c => c.WorstPeakFrac).ToList();

        /// <summary>1.3.3: a warning when comp candidates may saturate in the worst case; null when none should.
        /// Report only -- the exposure is still set for the target.</summary>
        public string? SaturationWarning() {
            var risk = AtRisk;
            if (risk.Count == 0 && SaturatedInWindow == 0) { return null; }
            var parts = new List<string>();
            if (risk.Count > 0) {
                parts.Add($"{risk.Count} comp candidate{(risk.Count == 1 ? "" : "s")} may saturate at {(risk.Count == 1 ? "its" : "their")} projected peak " +
                          $"(brightest ~{risk[0].WorstPeakFrac * 100:0}% of full well)");
            }
            if (SaturatedInWindow > 0) {
                parts.Add($"{SaturatedInWindow} {(SaturatedInWindow == 1 ? "was" : "were")} already saturated in the test frame");
            }
            return "Warning: " + string.Join("; ", parts) + ". Saturated stars cannot be used as comps -- a lower Target peak would keep them.";
        }

        public double MedianElectrons {
            get {
                if (Candidates.Count == 0) { return double.NaN; }
                var s = Candidates.Select(c => c.Electrons).OrderBy(v => v).ToList();
                return s[s.Count / 2];
            }
        }

        public double FaintestElectrons => Candidates.Count == 0 ? double.NaN : Candidates.Min(c => c.Electrons);

        /// <summary>Total electrons of the 10 candidates closest to the target's brightness -- a stand-in
        /// for an ensemble of ~10 comps, which is typical of VariLab runs. An estimate: the real comps are
        /// chosen later by the photometry software.</summary>
        public double Nearest10Electrons =>
            Candidates.OrderBy(c => Math.Abs(c.DeltaMag)).Take(10).Sum(c => c.Electrons);

        public string Describe() {
            string win = $"-{BrighterMag:0.#}..+{FainterMag:0.#} mag";
            if (Candidates.Count == 0) {
                return $"Comp candidates ({win}): none found" + (SaturatedInWindow > 0 ? $" ({SaturatedInWindow} saturated, excluded)" : "");
            }
            string sat = SaturatedInWindow > 0 ? $", {SaturatedInWindow} saturated excluded" : "";
            return $"Comp candidates ({win}): {Count}{sat} | median {K(MedianElectrons)} e-, faintest {K(FaintestElectrons)} e- | "
                 + $"10 nearest in brightness ~{K(Nearest10Electrons)} e- total (target {K(TargetElectrons)} e-)";
        }

        private static string K(double e) => e >= 1e6 ? $"{e / 1e6:0.0#}M" : e >= 1e3 ? $"{e / 1e3:0}k" : $"{e:0}";
    }

    /// <summary>
    /// Finds stars in the test frame whose brightness is within a window around the target's -- the stars
    /// a comparison-star picker is likely to choose from -- and measures their electrons with the target's
    /// own aperture radius. Report only: it never changes the exposure.
    /// Window default (1 mag brighter .. 3 mag fainter) comes from 81 comps VariLab chose on this telescope:
    /// 86% fell inside it.
    /// </summary>
    public static class CompCandidates {

        public static CompCandidateReport? Measure(float[] px, int w, int h, double tx, double ty, double apRadius,
                                                   double ePerStoredUnit, double saturationStored,
                                                   double brighterMag, double fainterMag, double exposureScale,
                                                   double headroom = 1.0, double fullWellE = 0) {
            if (w < 50 || h < 50 || apRadius <= 0 || ePerStoredUnit <= 0) { return null; }
            int rAp = Math.Max(3, (int)Math.Ceiling(apRadius));
            int rIn = rAp + 8, rOut = rAp + 20;

            // Background and noise from a coarse sample.
            var samp = new List<float>();
            for (int i = 0; i < px.Length; i += 97) { if (float.IsFinite(px[i])) { samp.Add(px[i]); } }
            if (samp.Count < 100) { return null; }
            samp.Sort();
            double bg = samp[samp.Count / 2];
            var dev = samp.Select(v => Math.Abs(v - bg)).OrderBy(v => v).ToList();
            double sigma = Math.Max(1e-3, 1.4826 * dev[dev.Count / 2]);
            double thr = bg + 8 * sigma;

            // Peaks: 3x3 mean above threshold (rejects single hot pixels), then keep the brightest within 12 px.
            int mx = (int)(0.05 * w), my = (int)(0.05 * h);
            mx = Math.Max(mx, rOut + 3); my = Math.Max(my, rOut + 3);
            var raw = new List<(int x, int y, double v)>();
            for (int y = my; y < h - my; y++) {
                int row = y * w;
                for (int x = mx; x < w - mx; x++) {
                    float v = px[row + x];
                    if (v <= thr) { continue; }
                    // Must be a true local maximum (5x5): a bright star's halo slopes toward its core and
                    // fails this, so halos are not counted as extra stars.
                    bool isMax = true;
                    for (int dy = -2; dy <= 2 && isMax; dy++) { int r = (y + dy) * w; for (int dx = -2; dx <= 2; dx++) { if (px[r + x + dx] > v) { isMax = false; break; } } }
                    if (!isMax) { continue; }
                    double s = 0;
                    for (int dy = -1; dy <= 1; dy++) { int r = (y + dy) * w; for (int dx = -1; dx <= 1; dx++) { s += px[r + x + dx]; } }
                    s /= 9.0;
                    if (s > thr) { raw.Add((x, y, s)); }
                }
            }
            raw.Sort((a, b) => b.v.CompareTo(a.v));
            var peaks = new List<(int x, int y)>();
            var taken = new HashSet<long>();
            int cell = Math.Max(12, 2 * rAp);   // one star per aperture-sized patch
            foreach (var p in raw) {
                int cx = p.x / cell, cy = p.y / cell; bool near = false;
                for (int gy = cy - 1; gy <= cy + 1 && !near; gy++) {
                    for (int gx = cx - 1; gx <= cx + 1 && !near; gx++) {
                        if (taken.Contains(((long)gy << 32) | (uint)gx)) {
                            foreach (var q in peaks) { if (Math.Abs(q.x - p.x) <= cell && Math.Abs(q.y - p.y) <= cell) { near = true; break; } }
                        }
                    }
                }
                if (near) { continue; }
                peaks.Add((p.x, p.y)); taken.Add(((long)cy << 32) | (uint)cx);
                if (peaks.Count >= 3000) { break; }
            }

            // Target measured the same way, so the ratio is like-for-like.
            var t = Phot(px, w, h, (int)Math.Round(tx), (int)Math.Round(ty), rAp, rIn, rOut);
            if (t is not (double tFlux, _, _) || tFlux <= 0) { return null; }
            double hr = double.IsFinite(headroom) && headroom >= 1 ? headroom : 1.0;

            var list = new List<CompCandidate>(); int saturated = 0;
            foreach (var (x, y) in peaks) {
                if (Math.Abs(x - tx) <= 2 * rAp && Math.Abs(y - ty) <= 2 * rAp) { continue; }
                var m = Phot(px, w, h, x, y, rAp, rIn, rOut);
                if (m is not (double flux, double maxv, double sky) || flux <= 0) { continue; }
                double dm = -2.5 * Math.Log10(flux / tFlux);
                if (dm < -brighterMag || dm > fainterMag) { continue; }
                // The star's own peak, not the aperture max: raw frames have hot pixels, and one inside a comp's
                // aperture made it look like a very sharp star (V1298 Tau SR 12/16: 11 hot pixels > 20,000 ADU).
                double peak = StarPeak(px, w, x, y, sky);
                if (peak >= saturationStored) { saturated++; continue; }
                // Worst-case peak, the same way as the target's: sky (incl. the camera's offset, left as measured)
                // + star signal x headroom, the signal scaled to the chosen exposure.
                double worstFrac = fullWellE > 0
                    ? (sky + Math.Max(0, peak - sky) * exposureScale * hr) * ePerStoredUnit / fullWellE
                    : double.NaN;
                list.Add(new CompCandidate(x, y, flux * ePerStoredUnit * exposureScale, dm, worstFrac));
            }
            return new CompCandidateReport(brighterMag, fainterMag, tFlux * ePerStoredUnit * exposureScale, list, saturated);
        }

        /// <summary>Brightest pixel of the star's core (3x3 around its peak), ignoring a lone hot pixel: a star here is
        /// many pixels wide, so its brightest pixel is never more than about twice the next one above the sky.</summary>
        internal static double StarPeak(float[] px, int w, int x, int y, double sky) {
            double v0 = double.MinValue, v1 = double.MinValue;
            for (int dy = -1; dy <= 1; dy++) {
                int r = (y + dy) * w;
                for (int dx = -1; dx <= 1; dx++) {
                    double v = px[r + x + dx];
                    if (v > v0) { v1 = v0; v0 = v; } else if (v > v1) { v1 = v; }
                }
            }
            return (v0 - sky) > 2 * Math.Max(0, v1 - sky) && v1 < v0 ? v1 : v0;
        }

        /// <summary>Sky-subtracted aperture sum (stored units), the aperture's max pixel, and the sky level per pixel.</summary>
        private static (double flux, double max, double sky)? Phot(float[] px, int w, int h, int x, int y, int rAp, int rIn, int rOut) {
            if (x - rOut < 0 || y - rOut < 0 || x + rOut >= w || y + rOut >= h) { return null; }
            var ann = new List<float>();
            double sum = 0, max = double.MinValue; int n = 0;
            int a2 = rAp * rAp, i2 = rIn * rIn, o2 = rOut * rOut;
            for (int dy = -rOut; dy <= rOut; dy++) {
                int row = (y + dy) * w;
                for (int dx = -rOut; dx <= rOut; dx++) {
                    int d2 = dx * dx + dy * dy; float v = px[row + x + dx];
                    if (d2 <= a2) { sum += v; n++; if (v > max) { max = v; } }
                    else if (d2 >= i2 && d2 <= o2) { ann.Add(v); }
                }
            }
            if (n == 0 || ann.Count < 20) { return null; }
            ann.Sort();
            double sky = ann[ann.Count / 2];
            return (sum - sky * n, max, sky);
        }
    }
}
