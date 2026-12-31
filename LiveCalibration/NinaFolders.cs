using System;
using System.IO;
using System.Linq;
using NINA.Core.Model;

namespace ArtTrail.LiveCalibration {

    /// <summary>
    /// Works out a target's top folder from NINA's image file settings (Options > Imaging > File path and
    /// Image file pattern), before any frame is saved.
    ///
    /// The top folder is the file path plus the pattern's leading folders that hold only plain text and
    /// $$TARGETNAME$$. It stops at the first folder with any other $$KEY$$ (date, filter, image type, ...),
    /// because those change during a target block - $$DATEUTC$$ changes at UTC midnight, and every filter
    /// gets its own folder. FITS Calibrator watches the top folder and all its subfolders.
    ///
    ///   D:\NINA Acquisitions\  +  $$TARGETNAME$$\$$DATEUTC$$\$$IMAGETYPE$$\$$FILTER$$\name
    ///   -> D:\NINA Acquisitions\HD 260655
    ///   C:\N.I.N.A  +  $$DATEMINUS12$$\$$IMAGETYPE$$\name    -> C:\N.I.N.A   (no target folder in the pattern)
    ///
    /// $$TARGETNAME$$ is filled in by NINA's own pattern engine (ImagePatterns), so the folder name is what
    /// NINA itself will use.
    /// </summary>
    public static class NinaFolders {

        private const string Token = "$$";

        /// <param name="filePath">NINA's file path (ImageFileSettings.FilePath).</param>
        /// <param name="filePattern">The LIGHT file pattern (ImageFileSettings.GetFilePattern("LIGHT")).</param>
        /// <param name="targetName">The target block's name.</param>
        public static string TargetTopFolder(string filePath, string filePattern, string targetName) {
            if (string.IsNullOrWhiteSpace(filePath)) { throw new ArgumentException("NINA's file path is empty."); }
            var parts = (filePattern ?? "").Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            // The last part is the file name, never a folder.
            var folders = parts.Take(Math.Max(0, parts.Length - 1))
                               .TakeWhile(OnlyTargetName)
                               .ToList();
            // Trim a trailing separator, but keep a drive root whole: "D:\\" must not become "D:", which
            // Windows reads as "the current folder on D:".
            string root = filePath.TrimEnd('\\', '/');
            if (root.Length == 0) { root = filePath; }
            else if (root.EndsWith(':')) { root += "\\"; }
            if (folders.Count == 0) { return root; }

            var patterns = new ImagePatterns();
            patterns.Set(ImagePatternKeys.TargetName, targetName ?? "");
            string relative = patterns.GetImageFileString(string.Join("\\", folders));
            return Path.Combine(root, relative);
        }

        /// <summary>True if every $$KEY$$ in the folder name is $$TARGETNAME$$ (or there are none).</summary>
        internal static bool OnlyTargetName(string folder) {
            int i = 0;
            while ((i = folder.IndexOf(Token, i, StringComparison.Ordinal)) >= 0) {
                int end = folder.IndexOf(Token, i + Token.Length, StringComparison.Ordinal);
                if (end < 0) { return true; }  // a lone "$$" is plain text
                string key = folder.Substring(i, end + Token.Length - i);
                if (!string.Equals(key, ImagePatternKeys.TargetName, StringComparison.Ordinal)) { return false; }
                i = end + Token.Length;
            }
            return true;
        }
    }
}
