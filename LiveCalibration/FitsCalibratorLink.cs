using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        private readonly string computer;
        private readonly IReadOnlyList<FolderMap> maps;
        private readonly OrbitLanOptions? lanOptions;

        /// <param name="computer">Fingerprint of the paired computer FITS Calibrator runs on; "" = this PC.</param>
        /// <param name="maps">For another computer: this PC's folders as it sees them.</param>
        /// <param name="registry">The Orbit file; null = the default one (tests pass their own).</param>
        public FitsCalibratorLink(bool startIfNotRunning, TimeSpan startWait, TimeSpan replyTimeout, OrbitRegistry? registry = null,
                                 string computer = "", IReadOnlyList<FolderMap>? maps = null, OrbitLanOptions? lanOptions = null) {
            this.computer = computer;
            this.maps = maps ?? Array.Empty<FolderMap>();
            this.lanOptions = lanOptions;
            this.startIfNotRunning = startIfNotRunning;
            this.startWait = startWait;
            this.replyTimeout = replyTimeout;
            this.registry = registry;
        }

        public Task<LinkOutcome> StartWatchAsync(string name, string watchFolder, string outputFolder, CancellationToken ct)
            => Run(Calibration.StartWatch, startIfNotRunning, ct, async peer => {
                if (Remote) {
                    string? there = RemoteFolder(maps, watchFolder);
                    if (there == null) {
                        // Sent as it is, it would mean a folder on the other computer's own drive, and be waited for all night.
                        return new LinkOutcome(false, $"{peer.Describe()} can't reach {watchFolder}: it is on this PC and not in a shared folder. Share the folder NINA saves to, or add it under Folders on both computers (Plugins > Live Calibration).");
                    }
                    watchFolder = there;
                    if (outputFolder.Length > 0) { outputFolder = FolderMap.Apply(maps, outputFolder) ?? outputFolder; }
                }
                StartWatchResult? r;
                try {
                    r = await peer.CallAsync<StartWatchResult>(Calibration.StartWatch, Calibration.Version1, new StartWatchArgs {
                        Name = name, WatchFolder = watchFolder, OutputFolder = outputFolder, IncludeSubfolders = true,
                        NewFramesOnly = true,   // never recalibrate earlier nights' frames under the target folder
                    }, ct).ConfigureAwait(false);
                } catch (OrbitException ex) when (outputFolder.Length == 0 && (ex.Failure == OrbitFailure.Refused || ex.ErrorCode == OrbitErrorCodes.BadArgs)) {
                    // An older FITS Calibrator has no live output folder setting, and refuses a blank one.
                    return new LinkOutcome(false, $"{ex.Message} (Output folder was left blank: that needs the live output folder set in FITS Calibrator, in a version that has it. Set it there, or type an Output folder in this instruction.)");
                }
                if (string.IsNullOrWhiteSpace(r?.SessionId)) {
                    return new LinkOutcome(false, $"{peer.Describe()} accepted but returned no session id.");
                }
                string summary = string.IsNullOrWhiteSpace(r.Summary) ? "" : " " + r.Summary.Trim();
                string ignored = r.ExistingIgnored is int n
                    ? $" New frames only: {n} frame{(n == 1 ? "" : "s")} already there {(n == 1 ? "is" : "are")} ignored."
                    : " New frames only.";
                string used = !string.IsNullOrWhiteSpace(r.OutputFolder) ? r.OutputFolder.Trim()
                            : outputFolder.Length > 0 ? outputFolder : "its live output folder";
                return new LinkOutcome(true, $"{peer.Describe()} is watching {watchFolder} -> {used}.{ignored}{summary}", r.SessionId);
            });

        /// <summary>A folder of this PC as the other computer opens it: a Folders row first, then a path that is
        /// already a network path, then this PC's own share of it. Null = the other computer can't reach it.</summary>
        internal static string? RemoteFolder(IReadOnlyList<FolderMap> maps, string folder)
            => FolderMap.Apply(maps, folder) ?? (FolderMap.IsNetworkPath(folder) ? folder : NetShares.NetworkPath(folder));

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

        /// <summary>The computer this link goes to (its fingerprint); "" = this PC.</summary>
        public string Computer => computer;
        private bool Remote => computer.Length > 0;
        /// <summary>FITS Calibrator is on another computer.</summary>
        public bool IsRemote => Remote;
        /// <summary>A folder of this PC as FITS Calibrator's computer opens it; null = it can't reach it.</summary>
        public string? AsSeenThere(string folder) => RemoteFolder(maps, folder);

        /// <summary>FITS Calibrators on the network that answer other computers.</summary>
        public async Task<IReadOnlyList<OrbitFound>> FindAsync(CancellationToken ct) {
            using var client = new OrbitClient(Self, registry, replyTimeout, lanOptions);
            return await client.FindAsync(Calibration.AppId, ct).ConfigureAwait(false);
        }

        /// <summary>Pair with the FITS Calibrator computer. SessionId of the outcome is its fingerprint.</summary>
        public Task<LinkOutcome> PairAsync(string address, string code, CancellationToken ct) => Guard(null, ct, async client => {
            var c = await client.PairAsync(address, Calibration.AppId, Calibration.AppName, code, ct).ConfigureAwait(false);
            return new LinkOutcome(true, $"Paired with {c.Machine}.", c.Fingerprint);
        });

        public Task<LinkOutcome> UnpairAsync(CancellationToken ct) => Guard(null, ct, async client => {
            var c = Find(client);
            if (c == null) { return new LinkOutcome(true, "It was not paired."); }
            bool told = await client.UnpairAsync(c, Calibration.AppId, Calibration.AppName, ct).ConfigureAwait(false);
            return new LinkOutcome(true, $"No longer paired with {c.Machine}." + (told ? "" : $" It could not be told: unpair this PC there too (Tools > Settings > Orbit)."));
        });

        /// <summary>The computers this PC is paired with.</summary>
        public static IReadOnlyList<OrbitComputer> Paired(OrbitRegistry? registry = null) {
            try { return new OrbitLanStore(registry).Computers; } catch (IOException) { return Array.Empty<OrbitComputer>(); }
        }

        private OrbitComputer? Find(OrbitClient client) => client.Lan.Computers.FirstOrDefault(c => c.Fingerprint == computer);

        /// <summary>For the settings page's Test connection button: hello + capabilities.</summary>
        public Task<LinkOutcome> TestAsync(CancellationToken ct)
            => Run(null, startIfNotRunning, ct, peer => {
                bool all = peer.Supports(Calibration.StartWatch, Calibration.Version1)
                           && peer.Supports(Calibration.EndSession, Calibration.Version1);
                return Task.FromResult(all
                    ? new LinkOutcome(true, $"Connected to {peer.Describe()}. It offers live calibration sessions."
                        )
                    : new LinkOutcome(false, $"Connected to {peer.Describe()}, but it does not offer live calibration sessions. It may need updating."));
            });

        private Task<LinkOutcome> Run(string? what, bool mayStart, CancellationToken ct, Func<OrbitPeer, Task<LinkOutcome>> act) => Guard(what, ct, async client => {
            OrbitPeer peer;
            if (Remote) {
                var c = Find(client);
                if (c == null) { return new LinkOutcome(false, "This PC is no longer paired with the FITS Calibrator computer. Pair again (Plugins > Live Calibration)."); }
                peer = await client.ConnectLanAsync(c, Calibration.AppId, Calibration.AppName, ct).ConfigureAwait(false);
            } else {
                peer = await client.ConnectLocalAsync(Calibration.AppId, Calibration.AppName, mayStart, startWait, ct).ConfigureAwait(false);
            }
            return await act(peer).ConfigureAwait(false);
        });

        private async Task<LinkOutcome> Guard(string? what, CancellationToken ct, Func<OrbitClient, Task<LinkOutcome>> act) {
            try {
                using var client = new OrbitClient(Self, registry, replyTimeout, lanOptions);
                return await act(client).ConfigureAwait(false);
            } catch (OperationCanceledException) when (ct.IsCancellationRequested) {
                throw;
            } catch (Exception ex) when (ex is OrbitException or OrbitDamagedFileException) {
                return new LinkOutcome(false, ex.Message);
            } catch (Exception ex) {
                return new LinkOutcome(false, $"Unexpected problem{(what == null ? "" : " with " + what)}: {ex.Message}");
            }
        }
    }
}
