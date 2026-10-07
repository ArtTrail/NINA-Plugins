using System.ComponentModel.Composition;
using System.Windows;

namespace ArtTrail.PandoraTargets {

    /// <summary>
    /// Exported ResourceDictionary holding the DataTemplate for PandoraTargetContainer.
    /// NINA discovers ResourceDictionary exports from plugin assemblies and merges them into
    /// the application resources, so the DataTemplate below is applied to our container.
    /// </summary>
    [Export(typeof(ResourceDictionary))]
    public partial class PandoraTargetTemplates : ResourceDictionary {
        public PandoraTargetTemplates() {
            InitializeComponent();
        }
    }
}
