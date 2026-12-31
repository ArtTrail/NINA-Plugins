using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using NINA.Profile;
using NINA.Profile.Interfaces;

namespace ArtTrail.LiveCalibration {

    /// <summary>
    /// The plugin's settings (Plugins tab > Live Calibration), stored in the active NINA profile.
    /// </summary>
    internal sealed class PluginSettings {

        public static readonly Guid PluginGuid =
            Guid.Parse(typeof(PluginSettings).Assembly.GetCustomAttribute<GuidAttribute>()!.Value);

        private readonly PluginOptionsAccessor a;

        public PluginSettings(IProfileService profileService) {
            a = new PluginOptionsAccessor(profileService, PluginGuid);
        }

        /// <summary>Start FITS Calibrator if it isn't running (same PC only).</summary>
        public bool StartIfNotRunning { get => a.GetValueBoolean(nameof(StartIfNotRunning), true); set => a.SetValueBoolean(nameof(StartIfNotRunning), value); }

        /// <summary>How long to wait for a started FITS Calibrator to come up on Orbit.</summary>
        public int StartWaitSeconds { get => Clamp(a.GetValueInt32(nameof(StartWaitSeconds), 60), 5, 600); set => a.SetValueInt32(nameof(StartWaitSeconds), Clamp(value, 5, 600)); }

        /// <summary>How long one request may take before FITS Calibrator counts as not answering.</summary>
        public int ReplyTimeoutSeconds { get => Clamp(a.GetValueInt32(nameof(ReplyTimeoutSeconds), 15), 2, 120); set => a.SetValueInt32(nameof(ReplyTimeoutSeconds), Clamp(value, 2, 120)); }

        /// <summary>Fingerprint of the paired computer FITS Calibrator runs on; "" = this PC.</summary>
        public string Computer { get => a.GetValueString(nameof(Computer), "") ?? ""; set => a.SetValueString(nameof(Computer), value ?? ""); }

        /// <summary>This PC's folders as the FITS Calibrator computer sees them.</summary>
        public List<FolderMap> Folders {
            get {
                try { return JsonSerializer.Deserialize<List<FolderMap>>(a.GetValueString(nameof(Folders), "[]") ?? "[]") ?? new(); } catch (JsonException) { return new(); }
            }
            set => a.SetValueString(nameof(Folders), JsonSerializer.Serialize(value));
        }

        /// <param name="computer">Where FITS Calibrator is; null = as set now.</param>
        public FitsCalibratorLink NewLink(string? computer = null) => new(StartIfNotRunning, TimeSpan.FromSeconds(StartWaitSeconds), TimeSpan.FromSeconds(ReplyTimeoutSeconds), null, computer ?? Computer, Folders);

        private static int Clamp(int v, int lo, int hi) => Math.Min(hi, Math.Max(lo, v));
    }
}
