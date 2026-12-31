using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ArtTrail.Orbit;
using ArtTrail.Orbit.Contracts;

namespace ArtTrail.LiveCalibration {

    /// <summary>The outcome of one request, as shown on the instruction and written to the NINA log.</summary>
    public sealed record LinkOutcome(bool Ok, string Message, string? SessionId = null);

    /// <summary>
    /// Talks to FITS Calibrator over Orbit. Never throws except for cancellation: every problem comes back as
    /// a <see cref="LinkOutcome"/> with Ok = false and a message for the user, so the sequence carries on.
    /// No NINA types here, so the test harness drives it directly.
    /// </summary>
    public sealed class FitsCalibratorLink {

        public static readonly OrbitAppInfo Self = new("LiveCalibration", "Live Calibration (NINA)",
            typeof(FitsCalibratorLink).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");

        private readonly OrbitRegistry? registry;
        private readonly bool startIfNotRunning;
        private readonly TimeSpan startWait;
        private readonly TimeSpan replyTimeout;

        /// <param name="registry">The Orbit file; null = the default one (tests pass their own).</param>
        public FitsCalibratorLink(bool startIfNotRunning, TimeSpan startWait, TimeSpan replyTimeout, OrbitRegistry? registry = null) {
            this.startIfNotRunning = startIfNotRunning;
            this.startWait = startWait;
            this.replyTimeout = replyTimeout;
            this.registry = registry;
        }

        public Task<LinkOutcome> StartWatchAsync(string name, string watchFolder, string outputFolder, CancellationToken ct)
            => Run(Calibration.StartWatch, startIfNotRunning, ct, async peer => {
                var r = await peer.CallAsync<StartWatchResult>(Calibration.StartWatch, Calibration.Version1, new StartWatchArgs {
                    Name = name, WatchFolder = watchFolder, OutputFolder = outputFolder, IncludeSubfolders = true,
                    NewFramesOnly = true,   // never recalibrate earlier nights' frames under the target folder
                }, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(r?.SessionId)) {
                    return new LinkOutcome(false, $"{peer.Describe()} accepted but returned no session id.");
                }
                string summary = string.IsNullOrWhiteSpace(r.Summary) ? "" : " " + r.Summary.Trim();
                string ignored = r.ExistingIgnored is int n
                    ? $" New frames only: {n} frame{(n == 1 ? "" : "s")} already there {(n == 1 ? "is" : "are")} ignored."
                    : " New frames only.";
                return new LinkOutcome(true, $"{peer.Describe()} is watching {watchFolder} -> {outputFolder}.{ignored}{summary}", r.SessionId);
            });

        public Task<LinkOutcome> EndSessionAsync(string sessionId, CancellationToken ct)
            // Never starts FITS Calibrator: a freshly started copy has no session to end.
            => Run(Calibration.EndSession, false, ct, async peer => {
                var r = await peer.CallAsync<EndSessionResult>(Calibration.EndSession, Calibration.Version1,
                    new EndSessionArgs { SessionId = sessionId }, ct).ConfigureAwait(false);
                string msg = string.IsNullOrWhiteSpace(r?.Message)
                    ? (r?.WasOpen == true ? "session ending; it will finish the frames it has." : "no such session was open.")
                    : r!.Message.Trim();
                return new LinkOutcome(true, $"{peer.Describe()}: {msg}");
            });

        /// <summary>For the settings page's Test connection button: hello + capabilities.</summary>
        public Task<LinkOutcome> TestAsync(CancellationToken ct)
            => Run(null, startIfNotRunning, ct, peer => {
                bool all = peer.Supports(Calibration.StartWatch, Calibration.Version1)
                           && peer.Supports(Calibration.EndSession, Calibration.Version1);
                return Task.FromResult(all
                    ? new LinkOutcome(true, $"Connected to {peer.Describe()}. It offers live calibration sessions.")
                    : new LinkOutcome(false, $"Connected to {peer.Describe()}, but it does not offer live calibration sessions. It may need updating."));
            });

        private async Task<LinkOutcome> Run(string? what, bool mayStart, CancellationToken ct, Func<OrbitPeer, Task<LinkOutcome>> act) {
            try {
                using var client = new OrbitClient(Self, registry, replyTimeout);
                var peer = await client.ConnectLocalAsync(Calibration.AppId, Calibration.AppName, mayStart, startWait, ct).ConfigureAwait(false);
                return await act(peer).ConfigureAwait(false);
            } catch (OperationCanceledException) when (ct.IsCancellationRequested) {
                throw;
            } catch (OrbitException ex) {
                return new LinkOutcome(false, ex.Message);
            } catch (Exception ex) {
                return new LinkOutcome(false, $"Unexpected problem{(what == null ? "" : " with " + what)}: {ex.Message}");
            }
        }
    }
}
