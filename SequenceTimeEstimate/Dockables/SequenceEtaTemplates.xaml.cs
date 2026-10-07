using System.ComponentModel.Composition;
using System.Windows;

namespace ArtTrail.SequenceTimeEstimate.Dockables {

    /// <summary>
    /// Exported ResourceDictionary holding the DataTemplate for the Sequence ETA dockable panel.
    /// NINA merges plugin ResourceDictionary exports and resolves the panel's view by the
    /// "&lt;FullTypeName&gt;_Dockable" key.
    /// </summary>
    [Export(typeof(ResourceDictionary))]
    public partial class SequenceEtaTemplates : ResourceDictionary {
        public SequenceEtaTemplates() {
            InitializeComponent();
        }
    }
}
