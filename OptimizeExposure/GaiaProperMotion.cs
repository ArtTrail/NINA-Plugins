using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ArtTrail.OptimizeExposure {
    /// <summary>
    /// Proper-motion correction for the target (1.3.2). The target block's coordinates are a catalogue
    /// position for some past epoch (usually 2000), but a nearby star can move tens of arcsec in decades:
    /// HD 260655 was ~22" (~88 px) from its J2000 position in Dec 2026, so the centroid search (+/-15 px)
    /// never found it. This looks the star up in Gaia DR3 (positions at epoch 2016.0 + proper motions)
    /// and moves it to tonight.
    ///
    /// Matching does not need to know the epoch of the input coordinates: each Gaia star's path across
    /// the sky (1990 to now) is compared with the input position, and the star whose path passes closest
    /// is the target. Results are saved per target, so after the first lookup no network is needed.
    /// Sources: the GAVO data centre (ARI Heidelberg), then the ESA Gaia archive (Madrid). Neither depends
    /// on CDS (SIMBAD/VizieR).
    /// </summary>
    public static class GaiaProperMotion {
        public const double GaiaEpoch = 2016.0;
        public const double EarliestEpoch = 1990.0;
        public const double SearchRadiusArcsec = 90.0;   // covers ~2"/yr over 36 years
        public const double MatchToleranceArcsec = 12.0; // catalogue coords rounded to 1 s of RA can be ~7" off
        public static readonly TimeSpan ServiceTimeout = TimeSpan.FromSeconds(30);

        public sealed record GaiaStar(long SourceId, double Ra, double Dec, double? PmRa, double? PmDec, double? G);

        public sealed record Match(GaiaStar Star, double MinSepArcsec, double RaNow, double DecNow,
                                   double ShiftArcsec, double NowEpoch);

        public sealed record Outcome(Match? Match, string Note);

        // ── Pure math (unit-tested) ──────────────────────────────────────────────────────────────

        /// <summary>Decimal (Julian) year of a UTC time: 2000.0 + (JD - 2451545.0) / 365.25.</summary>
        public static double JulianYear(DateTime utc) {
            double jd = utc.ToOADate() + 2415018.5;
            return 2000.0 + (jd - 2451545.0) / 365.25;
        }

        /// <summary>Linear proper-motion propagation from Gaia's 2016.0 position. pmRa is mu_alpha* (cos dec
        /// already applied), mas/yr, as Gaia publishes it.</summary>
        public static (double Ra, double Dec) Propagate(GaiaStar s, double epoch) {
            double dt = epoch - GaiaEpoch;
            double pmRa = s.PmRa ?? 0, pmDec = s.PmDec ?? 0;
            double dec = s.Dec + pmDec * dt / 3.6e6;
            double cosDec = Math.Cos(s.Dec * Math.PI / 180.0);
            double ra = s.Ra + (cosDec > 1e-9 ? pmRa * dt / (3.6e6 * cosDec) : 0);
            ra = ((ra % 360) + 360) % 360;
            return (ra, dec);
        }

        /// <summary>Separation in arcsec (small-angle, tangent plane at the second point).</summary>
        public static double SepArcsec(double ra1, double dec1, double ra2, double dec2) {
            double dRa = ra1 - ra2;
            if (dRa > 180) { dRa -= 360; } else if (dRa < -180) { dRa += 360; }
            double x = dRa * Math.Cos(dec2 * Math.PI / 180.0) * 3600.0;
            double y = (dec1 - dec2) * 3600.0;
            return Math.Sqrt(x * x + y * y);
        }

        /// <summary>Closest approach of a star's path (EarliestEpoch..nowEpoch) to (ra, dec), in arcsec.</summary>
        public static double ClosestApproachArcsec(GaiaStar s, double ra, double dec, double nowEpoch) {
            // Motion is linear in the tangent plane, so the closest approach has a closed form.
            var (raA, decA) = Propagate(s, EarliestEpoch);
            var (raB, decB) = Propagate(s, nowEpoch);
            double cos = Math.Cos(dec * Math.PI / 180.0);
            double Dx(double r) { double d = r - ra; if (d > 180) d -= 360; else if (d < -180) d += 360; return d * cos * 3600; }
            double ax = Dx(raA), ay = (decA - dec) * 3600, bx = Dx(raB), by = (decB - dec) * 3600;
            double vx = bx - ax, vy = by - ay, vv = vx * vx + vy * vy;
            double t = vv > 0 ? Math.Clamp(-(ax * vx + ay * vy) / vv, 0, 1) : 0;
            double px = ax + t * vx, py = ay + t * vy;
            return Math.Sqrt(px * px + py * py);
        }

        /// <summary>The Gaia star whose path passes closest to the target coordinates (within tolerance).
        /// Near-ties (within 2") go to the brighter star.</summary>
        public static Match? FindTarget(IReadOnlyList<GaiaStar> stars, double ra, double dec, double nowEpoch) {
            var scored = stars
                .Select(s => (Star: s, Sep: ClosestApproachArcsec(s, ra, dec, nowEpoch)))
                .Where(x => x.Sep <= MatchToleranceArcsec)
                .OrderBy(x => x.Sep).ToList();
            if (scored.Count == 0) { return null; }
            double best = scored[0].Sep;
            var pick = scored.Where(x => x.Sep <= best + 2.0)
                             .OrderBy(x => x.Star.G ?? 99).ThenBy(x => x.Sep).First();
            var (raNow, decNow) = Propagate(pick.Star, nowEpoch);
            return new Match(pick.Star, pick.Sep, raNow, decNow, SepArcsec(raNow, decNow, ra, dec), nowEpoch);
        }

        // ── Network + cache ──────────────────────────────────────────────────────────────────────

        private static readonly HttpClient http = CreateClient();
        private static HttpClient CreateClient() {
            var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };   // per-request timeouts below
            c.DefaultRequestHeaders.UserAgent.ParseAdd("OptimizeExposure-NINA-plugin/1.3");
            return c;
        }

        private static readonly (string Name, string Url, string Table)[] services = {
            // Same Gaia DR3 data from both; Heidelberg answered in 2-7 s in tests, ESA in 2-20 s.
            ("GAVO Heidelberg", "https://dc.zah.uni-heidelberg.de/tap/sync", "gaia.dr3lite"),
            ("ESA Gaia archive", "https://gea.esac.esa.int/tap-server/tap/sync", "gaiadr3.gaia_source"),
        };

        /// <summary>Test harnesses set this so they never touch the real %LOCALAPPDATA%.</summary>
        public static string? CachePathOverride { get; set; }

        public static string CachePath => CachePathOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NINA", "OptimizeExposure", "gaia_target_cache.json");

        private static readonly object cacheLock = new();

        private sealed class CacheEntry {
            public long SourceId { get; set; }
            public double Ra { get; set; }
            public double Dec { get; set; }
            public double? PmRa { get; set; }
            public double? PmDec { get; set; }
            public double? G { get; set; }
            public string Service { get; set; } = "";
            public DateTime SavedUtc { get; set; }
        }

        /// <summary>Key = the input coordinates to ~0.04" (5 decimals of a degree), culture-invariant.</summary>
        public static string CacheKey(double ra, double dec) =>
            ra.ToString("F5", CultureInfo.InvariantCulture) + "|" + dec.ToString("F5", CultureInfo.InvariantCulture);

        private static Dictionary<string, CacheEntry> LoadCache() {
            try {
                if (File.Exists(CachePath)) {
                    return JsonSerializer.Deserialize<Dictionary<string, CacheEntry>>(File.ReadAllText(CachePath))
                           ?? new();
                }
            } catch { /* unreadable cache = empty cache */ }
            return new();
        }

        private static void SaveToCache(string key, GaiaStar s, string service) {
            lock (cacheLock) {
                var cache = LoadCache();
                cache[key] = new CacheEntry {
                    SourceId = s.SourceId, Ra = s.Ra, Dec = s.Dec, PmRa = s.PmRa, PmDec = s.PmDec, G = s.G,
                    Service = service, SavedUtc = DateTime.UtcNow
                };
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
                string tmp = CachePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(cache, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, CachePath, overwrite: true);
            }
        }

        /// <summary>Gaia DR3 stars within SearchRadiusArcsec of (ra, dec); null if the service failed.</summary>
        public static async Task<List<GaiaStar>?> QueryAsync(string url, string table, double ra, double dec,
                                                              CancellationToken token) {
            string F(double v) => v.ToString("F7", CultureInfo.InvariantCulture);
            string adql = $"SELECT source_id, ra, dec, pmra, pmdec, phot_g_mean_mag FROM {table} " +
                          $"WHERE 1=CONTAINS(POINT('ICRS',ra,dec),CIRCLE('ICRS',{F(ra)},{F(dec)},{F(SearchRadiusArcsec / 3600.0)}))";
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(ServiceTimeout);
            try {
                using var content = new FormUrlEncodedContent(new Dictionary<string, string> {
                    ["REQUEST"] = "doQuery", ["LANG"] = "ADQL", ["FORMAT"] = "csv", ["QUERY"] = adql
                });
                using var resp = await http.PostAsync(url, content, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) { return null; }
                string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                return ParseCsv(body);
            } catch (OperationCanceledException) when (!token.IsCancellationRequested) {
                return null;   // this service timed out; the caller tries the next one
            } catch (HttpRequestException) {
                return null;
            }
        }

        /// <summary>Parses the TAP CSV (header row: source_id,ra,dec,pmra,pmdec,phot_g_mean_mag). Returns
        /// null if the body is not that table (e.g. an error page).</summary>
        public static List<GaiaStar>? ParseCsv(string body) {
            var lines = body.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) { return null; }
            var head = lines[0].Split(',').Select(h => h.Trim().Trim('"').ToLowerInvariant()).ToList();
            int iId = head.IndexOf("source_id"), iRa = head.IndexOf("ra"), iDec = head.IndexOf("dec"),
                iPr = head.IndexOf("pmra"), iPd = head.IndexOf("pmdec"), iG = head.IndexOf("phot_g_mean_mag");
            if (iId < 0 || iRa < 0 || iDec < 0) { return null; }
            static double? D(string[] c, int i) =>
                i >= 0 && i < c.Length && double.TryParse(c[i].Trim().Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                    ? v : null;
            var stars = new List<GaiaStar>();
            foreach (var line in lines.Skip(1)) {
                var c = line.Split(',');
                if (!long.TryParse(c[iId].Trim().Trim('"'), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)) { continue; }
                if (D(c, iRa) is not double ra || D(c, iDec) is not double dec) { continue; }
                stars.Add(new GaiaStar(id, ra, dec, D(c, iPr), D(c, iPd), D(c, iG)));
            }
            return stars;
        }

        /// <summary>
        /// Saved result first; otherwise GAVO Heidelberg, then ESA. Never throws for network problems: the Note says
        /// what happened and Match is null when the raw coordinates must be used.
        /// </summary>
        public static async Task<Outcome> ResolveAsync(double ra, double dec, DateTime utcNow, CancellationToken token) {
            double now = JulianYear(utcNow);
            string key = CacheKey(ra, dec);

            CacheEntry? saved;
            lock (cacheLock) { LoadCache().TryGetValue(key, out saved); }
            if (saved != null) {
                var star = new GaiaStar(saved.SourceId, saved.Ra, saved.Dec, saved.PmRa, saved.PmDec, saved.G);
                var m = FindTarget(new[] { star }, ra, dec, now);
                if (m != null) { return new Outcome(m, $"saved result ({saved.Service}, {saved.SavedUtc:yyyy-MM-dd})"); }
            }

            var failed = new List<string>();
            foreach (var (name, url, table) in services) {
                token.ThrowIfCancellationRequested();
                var stars = await QueryAsync(url, table, ra, dec, token).ConfigureAwait(false);
                if (stars == null) { failed.Add(name); continue; }
                var m = FindTarget(stars, ra, dec, now);
                if (m == null) {
                    return new Outcome(null, $"{name}: no Gaia DR3 star passes within {MatchToleranceArcsec:0}\" of the target coordinates ({stars.Count} stars checked)");
                }
                try { SaveToCache(key, m.Star, name); } catch { /* a cache write failure must not stop imaging */ }
                return new Outcome(m, name);
            }
            return new Outcome(null, $"Gaia lookup failed ({string.Join(", ", failed)} not reachable) and no saved result");
        }
    }
}
