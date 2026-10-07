namespace ArtTrail.PandoraTargets {

    /// <summary>
    /// One Pandora programme target. Coordinates are the HOST STAR position (J2000),
    /// since NINA points the mount at the star, not the planet. Values were resolved
    /// once from the NASA Exoplanet Archive (pscomppars) and baked in — no runtime query.
    /// </summary>
    public sealed class PandoraTarget {

        public PandoraTarget(string planetName, string hostName, double raDegrees, double decDegrees, double vMag) {
            PlanetName = planetName;
            HostName = hostName;
            RADegrees = raDegrees;
            DecDegrees = decDegrees;
            VMag = vMag;
        }

        /// <summary>Planet designation shown in the dropdown, e.g. "HD 189733 b".</summary>
        public string PlanetName { get; }

        /// <summary>Host star name (what NINA actually points at), e.g. "HD 189733".</summary>
        public string HostName { get; }

        /// <summary>Right ascension of the host star, J2000, in decimal degrees.</summary>
        public double RADegrees { get; }

        /// <summary>Declination of the host star, J2000, in decimal degrees.</summary>
        public double DecDegrees { get; }

        /// <summary>Johnson V magnitude of the host star.</summary>
        public double VMag { get; }

        public override string ToString() => PlanetName;
    }
}
