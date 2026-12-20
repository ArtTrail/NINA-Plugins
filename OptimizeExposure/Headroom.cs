using System;

namespace ArtTrail.OptimizeExposure {

    /// <summary>The headroom actually applied on a pass, with the inputs behind it (for the result
    /// line, log and confirmation image).</summary>
    public sealed record HeadroomResult(
        double Seeing, double Airmass,
        string SeeingNote, string AirmassNote) {

        public double Total => Seeing * Airmass;

        // 1.3.3: the inputs behind the factors, for the Headroom window. Null = not known / not used.
        public string Mode { get; init; } = "";
        public double? SeeingNowArcsec { get; init; }
        public double BestSeeingArcsec { get; init; }
        public double? AirmassNow { get; init; }
        public double? AirmassMin { get; init; }
        public double? ExtinctionK { get; init; }
        public double LookAheadHours { get; init; }
        public static HeadroomResult None { get; } = new(1, 1, "seeing off", "airmass off");

        public string Describe() =>
            $"peak rise x{Total:0.00} = seeing x{Seeing:0.00} ({SeeingNote}) * airmass x{Airmass:0.00} ({AirmassNote})";
    }

    /// <summary>1.3.3: one test frame of a run, for the Headroom window. Error != null = the pass failed.</summary>
    public sealed record PassInfo(int Pass, double ExposureSeconds, double? SeeingArcsec, double PeakNowFrac,
                                  double WorstFrac, double Headroom, string? Error);

    /// <summary>1.3.3: the last run of an instruction (kept while NINA is open).</summary>
    public sealed record LastRunInfo(DateTime When, string Target, string? Filter, double TargetFrac,
                                     System.Collections.Generic.IReadOnlyList<PassInfo> Passes, HeadroomResult? Final,
                                     double? SetExposure, bool Converged, string Outcome, string? CompWarning = null);

    /// <summary>1.3.3: the soft warning for a high Target peak (shown, never enforced).</summary>
    public static class TargetPeakAdvice {
        /// <summary>Above this Target peak (% of full well) the field shows a warning.</summary>
        public const double WarnAbovePercent = 70;
        public static bool IsHigh(double percent) => percent > WarnAbovePercent;
        public const string Text =
            "Above 70%: little precision gain, less room for surprises (seeing sharper than Best seeing, clearer sky, focus), " +
            "and comp stars brighter than the target clip first.";
    }

    /// <summary>
    /// Pure math for "headroom": how much brighter the target's PEAK pixel may get later in the
    /// block than it is in the test frame, so the exposure can be set safe for that worst case
    /// instead of only for the moment it was measured. No NINA types -- testable offline.
    ///
    /// Two independent causes, multiplied together:
    ///   1. Seeing. Total star flux doesn't depend on seeing, but the PEAK does: peak ~ flux / FWHM^2.
    ///      If the seeing tightens from the test frame's FWHM to the site's best, the peak rises by
    ///      (FWHM_now / FWHM_best)^2. This was the cause of the TOI-4463 drift into saturation
    ///      (peak tracked FWHM with r = -0.98 while airmass got WORSE). Same model as FluxLab's
    ///      Exposure Planner (v2.3.0).
    ///   2. Airmass. As the target climbs toward the meridian there is less atmosphere in the way:
    ///      the star brightens by 10^(0.4 * k * (X_now - X_min)) for extinction k (mag per airmass).
    ///
    /// Only the star signal (peak minus sky) is multiplied; the sky/bias pedestal is not.
    /// </summary>
    public static class Headroom {

        /// <summary>2-D Gaussian: peak = totalFlux * (4 ln2 / pi) / FWHM^2. Same constant as FluxLab.</summary>
        public const double GaussPeakConst = 0.882542;

        /// <summary>Effective Gaussian FWHM (pixels) from the star's sky-subtracted total flux and
        /// its peak signal above sky (both electrons). Null if inputs are unusable.</summary>
        public static double? EffectiveFwhmPx(double totalFluxE, double peakSignalE) =>
            totalFluxE > 0 && peakSignalE > 0 ? Math.Sqrt(GaussPeakConst * totalFluxE / peakSignalE) : null;

        /// <summary>Peak rise factor if the seeing improves from the current FWHM to the best seeing.
        /// Never below 1 (if this frame is already sharper than "best", it can't concentrate more).</summary>
        public static double SeeingFactor(double fwhmNowPx, double bestSeeingArcsec, double arcsecPerPixel) {
            if (fwhmNowPx <= 0 || bestSeeingArcsec <= 0 || arcsecPerPixel <= 0) { return 1.0; }
            double fwhmBestPx = bestSeeingArcsec / arcsecPerPixel;
            double r = fwhmNowPx / fwhmBestPx;
            return Math.Max(1.0, r * r);
        }

        /// <summary>Brightening factor from airmass falling from xNow to xMin. Never below 1.</summary>
        public static double AirmassFactor(double xNow, double xMin, double kMagPerAirmass) {
            if (kMagPerAirmass <= 0 || xMin >= xNow) { return 1.0; }
            return Math.Pow(10.0, 0.4 * kMagPerAirmass * (xNow - xMin));
        }

        /// <summary>
        /// Published sea-level extinction coefficients (mag per airmass) by filter name, used when the
        /// user has not entered their own. V 0.25: Henden, AAVSO CCD photometry workshop ("0.25 mag/airmass
        /// for sea level for V"). U, B, R, I: UCSB photometry handbook, standard sea-level atmosphere
        /// (U 0.65, B 0.34, R 0.14, I 0.07; its V is 0.20). Sloan bands have no published sea-level set and
        /// borrow the nearest Johnson-Cousins band (u=U, g=midway B/V, r=R, i=I, z=I). Unknown names
        /// (clear, luminance, custom) get 0.20, a middle value. Real values vary by site and night.
        /// </summary>
        public static double TypicalExtinction(string? filterName) {
            string n = (filterName ?? "").ToUpperInvariant()
                .Replace("SLOAN", "").Replace("SDSS", "").Replace("'", "").Replace("’", "")
                .Replace(" ", "").Replace("-", "").Replace("_", "");
            return n switch {
                "U" or "UJ" => 0.65,
                "B" or "BJ" => 0.34,
                "V" or "VJ" => 0.25,
                "R" or "RC" => 0.14,
                "I" or "IC" => 0.07,
                "SU" or "UP" => 0.65,
                "SG" or "G" or "GP" => 0.30,
                "SR" or "RP" => 0.14,
                "SI" or "IP" => 0.07,
                "SZ" or "Z" or "ZP" => 0.07,
                _ => 0.20,
            };
        }

        /// <summary>Airmass for an altitude in degrees (Kasten &amp; Young 1989). Null below the horizon.</summary>
        public static double? Airmass(double altitudeDeg) {
            if (altitudeDeg <= 0) { return null; }
            double h = altitudeDeg * Math.PI / 180.0;
            return 1.0 / (Math.Sin(h) + 0.50572 * Math.Pow(altitudeDeg + 6.07995, -1.6364));
        }

        /// <summary>Altitude (degrees) of RA (hours) / Dec (degrees) for a site at the given UTC time.
        /// Longitude east-positive. Accuracy ~0.1 deg -- ample for airmass.</summary>
        public static double AltitudeDeg(double raHours, double decDeg, double latDeg, double lonDeg, DateTime utc) {
            double jd = utc.ToOADate() + 2415018.5;                       // OADate epoch 1899-12-30
            double d = jd - 2451545.0;
            double gmstHours = 18.697374558 + 24.06570982441908 * d;
            double lstDeg = ((gmstHours * 15.0 + lonDeg) % 360.0 + 360.0) % 360.0;
            double haRad = (lstDeg - raHours * 15.0) * Math.PI / 180.0;
            double lat = latDeg * Math.PI / 180.0, dec = decDeg * Math.PI / 180.0;
            double sinAlt = Math.Sin(lat) * Math.Sin(dec) + Math.Cos(lat) * Math.Cos(dec) * Math.Cos(haRad);
            return Math.Asin(Math.Clamp(sinAlt, -1, 1)) * 180.0 / Math.PI;
        }

        /// <summary>
        /// Airmass now, and the lowest airmass the target reaches between now and now + lookAhead
        /// (sampled every 5 min, ignoring times below 10 deg altitude). Null if the target is below
        /// 10 deg now.
        /// </summary>
        public static (double xNow, double xMin)? AirmassNowAndMin(double raHours, double decDeg,
                double latDeg, double lonDeg, DateTime utcNow, double lookAheadHours) {
            double altNow = AltitudeDeg(raHours, decDeg, latDeg, lonDeg, utcNow);
            if (altNow < 10 || Airmass(altNow) is not double xNow) { return null; }
            double xMin = xNow;
            int steps = (int)Math.Ceiling(Math.Max(0, lookAheadHours) * 12);
            for (int i = 1; i <= steps; i++) {
                double alt = AltitudeDeg(raHours, decDeg, latDeg, lonDeg, utcNow.AddMinutes(5 * i));
                if (alt >= 10 && Airmass(alt) is double x && x < xMin) { xMin = x; }
            }
            return (xNow, xMin);
        }
    }
}
