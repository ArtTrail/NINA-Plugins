using System.ComponentModel.Composition;
using System.Threading.Tasks;
using NINA.Plugin;
using NINA.Plugin.Interfaces;

namespace ArtTrail.PandoraTargets {

    /// <summary>
    /// Plugin manifest entry point. NINA discovers this export via MEF and reads the
    /// plugin metadata from the assembly attributes defined in PandoraTargets.csproj.
    /// PluginBase supplies the default IPluginManifest implementation.
    /// </summary>
    [Export(typeof(IPluginManifest))]
    public class PandoraTargetsPlugin : PluginBase {

        [ImportingConstructor]
        public PandoraTargetsPlugin() {
        }

        public override Task Teardown() {
            return base.Teardown();
        }
    }
}
