using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ArtTrail.LiveCalibration {
    /// <summary>This PC's shared folders, so a folder of this PC can be given as another computer opens it.</summary>
    internal static class NetShares {
        /// <summary>The folder as another computer opens it: the network path of a mapped network drive, or
        /// \\THIS-PC\share\rest from the share of this PC nearest to it; null if neither
        /// covers it. Hidden shares (name ending in $) are left out: other computers need an administrator for those.</summary>
        public static string? NetworkPath(string? folder) {
            if (string.IsNullOrWhiteSpace(folder)) { return null; }
            try {
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim()));
                if (full.StartsWith(@"\\", StringComparison.Ordinal)) { return null; }
                // A mapped network drive (Z: = \\OTHER-PC\share) is already on the network: give its network path.
                if (MappedDrive(full) is { } mapped) { return mapped; }
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Shares");
                if (key == null) { return null; }
                string? bestName = null, bestPath = null;
                foreach (string name in key.GetValueNames()) {
                    if (name.EndsWith("$", StringComparison.Ordinal)) { continue; }
                    if (key.GetValue(name) is not string[] lines) { continue; }
                    string? p = lines.FirstOrDefault(l => l.StartsWith("Path=", StringComparison.OrdinalIgnoreCase))?[5..];
                    if (string.IsNullOrWhiteSpace(p)) { continue; }
                    p = Path.TrimEndingDirectorySeparator(p);
                    bool covers = full.Equals(p, StringComparison.OrdinalIgnoreCase)
                               || full.StartsWith(p.EndsWith('\\') ? p : p + "\\", StringComparison.OrdinalIgnoreCase);
                    if (covers && (bestPath == null || p.Length > bestPath.Length)) { bestName = name; bestPath = p; }
                }
                if (bestName == null || bestPath == null) { return null; }
                string rest = full.Length > bestPath.Length ? full[bestPath.Length..].TrimStart('\\') : "";
                // The DNS name, not the NetBIOS one (Environment.MachineName is cut to 15 characters).
                return $@"\\{System.Net.Dns.GetHostName()}\{bestName}" + (rest.Length > 0 ? "\\" + rest : "");
            } catch (Exception) {
                return null;
            }
        }

        /// <summary>\\OTHER-PC\share\rest when <paramref name="full"/> is on a mapped network drive; else null.</summary>
        internal static string? MappedDrive(string full) {
            if (full.Length < 2 || full[1] != ':' || !char.IsLetter(full[0])) { return null; }
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            int err = WNetGetConnection(full[..2], sb, ref size);
            // 1201 = remembered but not connected just now: the name is still given, and the other computer may reach it.
            if ((err != 0 && err != 1201) || sb.Length == 0) { return null; }
            string root = sb.ToString().TrimEnd('\\');
            string rest = full.Length > 2 ? full[2..].TrimStart('\\') : "";
            return root + (rest.Length > 0 ? "\\" + rest : "");
        }

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        private static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);
    }
}
