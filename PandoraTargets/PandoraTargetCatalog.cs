using System.Collections.Generic;

namespace ArtTrail.PandoraTargets {

    /// <summary>
    /// The fixed list of 21 Pandora targets. Host-star coordinates are true J2000 (decimal degrees),
    /// baked in deliberately — there is no database/CSV lookup at runtime.
    ///
    /// Source: NASA Exoplanet Archive composite table (pscomppars), which reports positions at the
    /// Gaia epoch J2015.5. Those were proper-motion-corrected back to J2000 on 2026-10-06
    /// (pos_J2000 = pos_2015.5 − pm × 15.5 yr). This matters: several hosts are nearby high-proper-
    /// motion stars, so the uncorrected 2015.5 positions were off from J2000 by up to ~19" (GJ 436),
    /// ~13" (HD 260655). Verified: GJ 436's corrected value matches its SIMBAD J2000 position.
    /// </summary>
    public static class PandoraTargetCatalog {

        public static IReadOnlyList<PandoraTarget> Targets { get; } = new List<PandoraTarget> {
            //                 planet          host          RA(deg J2000)  Dec(deg J2000) V
            new PandoraTarget("GJ 3470 b",    "GJ 3470",     119.7743315,  15.3914555,  12.33),
            new PandoraTarget("GJ 436 b",     "GJ 436",      175.5462226,  26.7065718,  10.67),
            new PandoraTarget("HD 189733 b",  "HD 189733",   300.1821377,  22.7108533,   7.67),
            new PandoraTarget("HD 260655 c",  "HD 260655",    99.2949956,  17.5648152,   9.63),
            new PandoraTarget("TOI-1807 b",   "TOI-1807",    201.2833161,  38.9224850,  10.00),
            new PandoraTarget("TOI-181 b",    "TOI-181",     352.1719592, -34.4913988,  11.19),
            new PandoraTarget("TOI-544 b",    "TOI-544",      82.2899239,  -0.3425619,  10.78),
            new PandoraTarget("TOI-674 b",    "TOI-674",     164.5874378, -36.8580930,  14.20),
            new PandoraTarget("V1298 Tau c",  "V1298 Tau",    61.3316300,  20.1571010,  10.12),
            new PandoraTarget("WASP-52 b",    "WASP-52",     348.4948232,   8.7612698,  12.19),
            new PandoraTarget("HAT-P-11 b",   "HAT-P-11",    297.7093644,  48.0808604,   9.46),
            new PandoraTarget("HAT-P-26 b",   "HAT-P-26",    213.1563875,   4.0600327,  11.76),
            new PandoraTarget("HD 110067 b",  "HD 110067",   189.8395999,  20.0277880,   8.42),
            new PandoraTarget("L 98-59 d",    "L 98-59",     124.5317562, -68.3129999,  11.69),
            new PandoraTarget("TOI-1268 b",   "TOI-1268",    198.3892037,  62.3054459,  10.92),
            new PandoraTarget("TOI-2076 b",   "TOI-2076",    217.3926784,  39.7904291,   9.14),
            new PandoraTarget("TOI-3884 b",   "TOI-3884",    181.5726544,  12.5069128,  15.74),
            new PandoraTarget("TOI-700 c",    "TOI-700",      97.0967865, -65.5793116,  13.15),
            new PandoraTarget("WASP-107 b",   "WASP-107",    188.3868504, -10.1461733,  11.59),
            new PandoraTarget("WASP-69 b",    "WASP-69",     315.0258205,  -5.0944547,   9.87),
            new PandoraTarget("WASP-80 b",    "WASP-80",     303.1673716,  -2.1442198,  11.84),
        };
    }
}
