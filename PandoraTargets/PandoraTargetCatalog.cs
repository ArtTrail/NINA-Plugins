using System.Collections.Generic;

namespace ArtTrail.PandoraTargets {

    /// <summary>
    /// The fixed list of 21 Pandora targets. Host-star coordinates (J2000, decimal degrees)
    /// were resolved once from the NASA Exoplanet Archive composite table (pscomppars) on
    /// 2026-10-05 and are baked in deliberately — there is no database/CSV lookup at runtime.
    /// Cross-checked vs the existing Pandora1.json sequence (TOI-2076, WASP-107, WASP-69 matched).
    /// </summary>
    public static class PandoraTargetCatalog {

        public static IReadOnlyList<PandoraTarget> Targets { get; } = new List<PandoraTarget> {
            //                 planet          host          RA(deg)        Dec(deg)       V
            new PandoraTarget("GJ 3470 b",    "GJ 3470",    119.7735021,   15.3912090,   12.33),
            new PandoraTarget("GJ 436 b",     "GJ 436",     175.5505363,   26.7030669,   10.67),
            new PandoraTarget("HD 189733 b",  "HD 189733",  300.1821223,   22.7097759,    7.67),
            new PandoraTarget("HD 260655 c",  "HD 260655",   99.2915429,   17.5662696,    9.63),
            new PandoraTarget("TOI-1807 b",   "TOI-1807",   201.2826259,   38.9223671,   10.00),
            new PandoraTarget("TOI-181 b",    "TOI-181",    352.1725409,  -34.4914099,   11.19),
            new PandoraTarget("TOI-544 b",    "TOI-544",     82.2900716,   -0.3428983,   10.78),
            new PandoraTarget("TOI-674 b",    "TOI-674",    164.5865592,  -36.8581092,   14.20),
            new PandoraTarget("V1298 Tau c",  "V1298 Tau",   61.3316540,   20.1570318,   10.12),
            new PandoraTarget("WASP-52 b",    "WASP-52",    348.4947931,    8.7610793,   12.19),
            new PandoraTarget("HAT-P-11 b",   "HAT-P-11",   297.7101763,   48.0818635,    9.46),
            new PandoraTarget("HAT-P-26 b",   "HAT-P-26",   213.1565508,    4.0594175,   11.76),
            new PandoraTarget("HD 110067 b",  "HD 110067",  189.8392243,   20.0273377,    8.42),
            new PandoraTarget("L 98-59 d",    "L 98-59",    124.5328604,  -68.3144658,   11.69),
            new PandoraTarget("TOI-1268 b",   "TOI-1268",   198.3885831,   62.3053799,   10.92),
            new PandoraTarget("TOI-2076 b",   "TOI-2076",   217.3920159,   39.7903991,    9.14),
            new PandoraTarget("TOI-3884 b",   "TOI-3884",   181.5718341,   12.5070258,   15.74),
            new PandoraTarget("TOI-700 c",    "TOI-700",     97.0957165,  -65.5786149,   13.15),
            new PandoraTarget("WASP-107 b",   "WASP-107",   188.3864277,  -10.1462141,   11.59),
            new PandoraTarget("WASP-69 b",    "WASP-69",    315.0259661,   -5.0948570,    9.87),
            new PandoraTarget("WASP-80 b",    "WASP-80",    303.1667996,   -2.1444369,   11.84),
        };
    }
}
