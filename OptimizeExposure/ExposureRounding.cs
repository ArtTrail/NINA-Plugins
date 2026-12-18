using System;

namespace ArtTrail.OptimizeExposure {
    /// <summary>Issue #5: the imaging exposure is set in whole seconds. Pure math, no NINA dependencies.</summary>
    public static class ExposureRounding {
        /// <summary>
        /// Rounds to the nearest whole second (halves round up: 37.5 -> 38), then keeps the result
        /// inside [min, max]. If rounding lands outside the limits, the nearest whole second that is
        /// still inside them is used; only when no whole second fits (e.g. min 0.1, max 0.5) is the
        /// limit itself returned.
        /// </summary>
        public static double ToWholeSeconds(double seconds, double min, double max) {
            if (max < min) { (min, max) = (max, min); }
            double r = Math.Round(seconds, MidpointRounding.AwayFromZero);
            if (r < min) {
                double up = Math.Ceiling(min);
                return up <= max ? up : min;
            }
            if (r > max) {
                double down = Math.Floor(max);
                return down >= min ? down : max;
            }
            return r;
        }
    }
}
