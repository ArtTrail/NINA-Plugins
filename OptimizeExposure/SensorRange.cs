using System;

namespace ArtTrail.OptimizeExposure {
    /// <summary>
    /// Issue #3: the highest value a pixel can actually hold in the saved image ("stored units").
    /// Pure math, no NINA dependencies.
    ///
    /// Two kinds of camera store a 12- or 14-bit reading in a 16-bit image:
    ///  - SCALED (ZWO and others): the reading is multiplied up to fill 0..65,535 (x16 for 12-bit).
    ///    The ADU-scale detector sees the multiple (16), and 65,535 is the right ceiling.
    ///  - UNSCALED (many DSLRs and some drivers): the reading is stored as-is, so a 14-bit camera
    ///    tops out at 16,383. The detector finds scale 1, and assuming 65,535 would put the
    ///    saturation ceiling 4x (14-bit) to 16x (12-bit) too high.
    /// For unscaled data the camera's own bit depth (from NINA's camera info) sets the ceiling.
    /// </summary>
    public static class SensorRange {
        public readonly record struct Result(double StoredMax, string Source);

        /// <param name="bitpix">FITS BITPIX of the frame (16 for NINA's integer saves).</param>
        /// <param name="aduScale">Detected ADU scale (16 on a ZWO 12-bit camera, 1 when unscaled).</param>
        /// <param name="cameraBitDepth">The camera's ADC bit depth as NINA reports it; 0 or less = unknown.</param>
        public static Result StoredMax(int? bitpix, double? aduScale, int cameraBitDepth) {
            int containerBits = bitpix is int b && b > 0 && b <= 16 ? b : 16;
            double container = Math.Pow(2, containerBits) - 1;

            if (aduScale is double s && s > 1) {
                return new Result(container, $"{containerBits}-bit image, readings scaled x{s:0.##}");
            }
            if (cameraBitDepth > 0 && cameraBitDepth < containerBits) {
                return new Result(Math.Pow(2, cameraBitDepth) - 1,
                    $"camera {cameraBitDepth}-bit, readings stored unscaled");
            }
            string why = cameraBitDepth > 0 ? $"camera {cameraBitDepth}-bit" : "camera bit depth unknown";
            return new Result(container, $"{containerBits}-bit image ({why})");
        }

        /// <summary>
        /// Full well in electrons: the ADC ceiling (StoredMax / aduScale x gain), or the user's pixel
        /// full well when that is LOWER (the pixel fills before the ADC does). Same min() rule as
        /// FluxLab, but with the real stored maximum instead of an assumed 2^BITPIX - 1.
        /// </summary>
        public static (double Electrons, string Source) FullWell(double storedMax, double? aduScale, double gainEPerAdu,
                                                                 double pixelFullWellElectrons) {
            double scale = aduScale is double s && s > 0 ? s : 1.0;
            double adc = storedMax / scale * gainEPerAdu;
            if (pixelFullWellElectrons > 0 && pixelFullWellElectrons < adc) {
                return (pixelFullWellElectrons, "Pixel full well setting (lower than the ADC ceiling)");
            }
            return (adc, "ADC ceiling x gain");
        }
    }
}
