using System.ComponentModel.Composition;
using System.Threading.Tasks;
using NINA.Plugin;
using NINA.Plugin.Interfaces;

namespace ArtTrail.SequenceTimeEstimate {

    /// <summary>
    /// Plugin manifest entry point. NINA discovers this export via MEF and reads plugin metadata
    /// from the assembly attributes defined in SequenceTimeEstimate.csproj.
    /// </summary>
    [Export(typeof(IPluginManifest))]
    public class SequenceTimeEstimatePlugin : PluginBase {

        [ImportingConstructor]
        public SequenceTimeEstimatePlugin() {
        }

        public override Task Teardown() {
            return base.Teardown();
        }
    }
}
