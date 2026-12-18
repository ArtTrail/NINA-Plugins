using System;

namespace ArtTrail.OptimizeExposure {
    /// <summary>Issue #5: tidy the imaging exposure before it is set. Pure math, no NINA dependencies.</summary>
    public static class ExposureRounding {
        /// <summary>Exposures at or above this are set in whole seconds; shorter ones to the nearest 0.1 s.</summary>
        public const double WholeSecondThreshold = 10.0;

        /// <summary>The rounding step used for an exposure of this length.</summary>
        public static double StepFor(double seconds) => seconds >= WholeSecondThreshold ? 1.0 : 0.1;

        /// <summary>
        /// Rounds to the nearest whole second (10 s and longer) or nearest 0.1 s (under 10 s), halves up
        /// (37.5 -> 38, 3.75 -> 3.8), then keeps the result inside [min, max]. If rounding lands outside
        /// the limits, the nearest step that is still inside them is used; only when no step fits is the
        /// limit itself returned. The rounding error stays at or below 5% for anything from 1 s up.
        /// </summary>
        public static double Round(double seconds, double min, double max) {
            if (max < min) { (min, max) = (max, min); }
            double step = StepFor(seconds);
            double r = Snap(seconds, step, Math.Round);
            if (r < min) {
                double up = Snap(min, StepFor(min), Math.Ceiling);
                return up <= max ? up : min;
            }
            if (r > max) {
                double down = Snap(max, StepFor(max), Math.Floor);
                return down >= min ? down : max;
            }
            return r;
        }

        // Rounds value to a multiple of step with the given integer rounding function. The quotient is
        // first cleaned to 9 decimals so float noise (1.1 / 0.1 = 11.000000000000002) can't push a
        // Ceiling/Floor to the next step; the result is cleaned to 1 decimal (37.6, not 37.600000000000001).
        private static double Snap(double value, double step, Func<double, double> roundFn) {
            double q = Math.Round(value / step, 9);
            double n = roundFn == Math.Round ? Math.Round(q, MidpointRounding.AwayFromZero) : roundFn(q);
            return Math.Round(n * step, 1);
        }
    }
}
