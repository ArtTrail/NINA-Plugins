using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace ArtTrail.LiveCalibration {
    /// <summary>This PC's shared folders, so a folder of this PC can be given as another computer opens it.</summary>
    internal static class NetShares {
        /// <summary>\\THIS-PC\share\rest for <paramref name="folder"/>, from the share nearest to it; null if no share
        /// covers it. Hidden shares (name ending in $) are left out: other computers need an administrator for those.</summary>
        public static string? NetworkPath(string? folder) {
            if (string.IsNullOrWhiteSpace(folder)) { return null; }
            try {
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim()));
                if (full.StartsWith(@"\\", StringComparison.Ordinal)) { return null; }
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
    }
}
