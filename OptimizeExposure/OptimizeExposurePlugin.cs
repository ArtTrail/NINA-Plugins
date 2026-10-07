using System.ComponentModel.Composition;
using System.Threading.Tasks;
using NINA.Plugin;
using NINA.Plugin.Interfaces;

namespace ArtTrail.OptimizeExposure {

    /// <summary>
    /// Plugin manifest entry point. NINA discovers this export via MEF and reads plugin metadata
    /// from the assembly attributes defined in OptimizeExposure.csproj.
    /// </summary>
    [Export(typeof(IPluginManifest))]
    public class OptimizeExposurePlugin : PluginBase {

        [ImportingConstructor]
        public OptimizeExposurePlugin() {
        }

        public override Task Teardown() {
            return base.Teardown();
        }
    }
}
