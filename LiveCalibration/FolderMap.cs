using System;
using System.Collections.Generic;
using System.Linq;

namespace ArtTrail.LiveCalibration {

    /// <summary>One folder on this PC and the same folder as the FITS Calibrator computer sees it.</summary>
    public sealed class FolderMap {
        public string Here { get; set; } = "";
        public string There { get; set; } = "";

        /// <summary>
        /// <paramref name="path"/> as the other computer sees it: the longest matching folder is replaced. Null when
        /// no pair covers it. D:\NINA = \\ASTRO\NINA turns D:\NINA\M 31 into \\ASTRO\NINA\M 31, but not D:\NINA2.
        /// </summary>
        public static string? Apply(IEnumerable<FolderMap> maps, string path) {
            string p = Norm(path);
            var m = maps.Where(x => Norm(x.Here).Length > 0 && !string.IsNullOrWhiteSpace(x.There))
                        .Where(x => p.Equals(Norm(x.Here), StringComparison.OrdinalIgnoreCase)
                                    || p.StartsWith(Norm(x.Here) + "\\", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(x => Norm(x.Here).Length).FirstOrDefault();
            if (m == null) { return null; }
            string rest = p[Norm(m.Here).Length..], there = m.There.Trim();
            if (there.StartsWith('/') && !there.StartsWith("//", StringComparison.Ordinal)) {
                // A Mac or Linux computer: /Volumes/NINA
                string full = there.TrimEnd('/') + rest.Replace('\\', '/');
                return full.Length == 0 ? "/" : full;
            }
            there = Norm(there);
            // "W:" alone would mean the current folder of drive W:
            return rest.Length == 0 && there.EndsWith(':') ? there + "\\" : there + rest;
        }

        /// <summary>A path both computers read the same way (\\computer\share\...).</summary>
        public static bool IsNetworkPath(string path) => path.Trim().Replace('/', '\\').StartsWith("\\\\", StringComparison.Ordinal);

        private static string Norm(string? p) => (p ?? "").Trim().Replace('/', '\\').TrimEnd('\\');
    }
}
