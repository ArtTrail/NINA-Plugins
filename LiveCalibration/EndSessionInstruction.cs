using System;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NINA.Core.Model;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Container;
using NINA.Sequencer.SequenceItem;

namespace ArtTrail.LiveCalibration {

    /// <summary>
    /// End of a target block: tells FITS Calibrator the target is done and moves on at once (it does not
    /// wait for the remaining frames). Ends the session opened by the nearest Start FITS Calibrator
    /// Monitoring: first in its own target block, then further out. Never fails the sequence.
    /// </summary>
    [ExportMetadata("Name", "End FITS Calibrator Session")]
    [ExportMetadata("Description", "Tells FITS Calibrator this target is done. It finishes the frames it already has and logs a summary; the sequence moves on at once. Put it at the end of the target block that has Start FITS Calibrator Monitoring. Never fails the sequence.")]
    [ExportMetadata("Icon", "PuzzlePieceSVG")]
    [ExportMetadata("Category", "Live Calibration")]
    [Export(typeof(ISequenceItem))]
    [JsonObject(MemberSerialization.OptIn)]
    public class EndSessionInstruction : LiveCalibrationItem {

        [ImportingConstructor]
        public EndSessionInstruction(IProfileService profileService) : base(profileService) { }

        public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) {
            var start = FindOpenStart();
            if (start?.SessionId == null) {
                Finish(progress, false, "no FITS Calibrator session is open for this block (Start FITS Calibrator Monitoring did not run, or did not succeed). Nothing to end.");
                return;
            }
            string id = start.SessionId;
            var o = await NewLink(start.SessionComputer).EndSessionAsync(id, token).ConfigureAwait(false);
            if (o.Ok) { start.SessionId = null; }
            Finish(progress, o.Ok, o.Message);
        }

        /// <summary>
        /// The Start instruction whose session this ends: search outward from this instruction's container,
        /// one level at a time; at each level take the most recently started open session.
        /// </summary>
        internal StartMonitoringInstruction? FindOpenStart() {
            for (ISequenceContainer? c = Parent; c != null; c = c.Parent) {
                var hit = Descendants<StartMonitoringInstruction>(c)
                    .Where(s => s.SessionId != null)
                    .OrderByDescending(s => s.StartedUtc)
                    .FirstOrDefault();
                if (hit != null) { return hit; }
            }
            return null;
        }

        public override object Clone() {
            var c = new EndSessionInstruction(profileService);
            c.CopyMetaData(this);
            return c;
        }

        public override string ToString() => $"Category: {Category}, Item: {nameof(EndSessionInstruction)}";
    }
}
