using System.ComponentModel.Composition;
using System.Windows;

namespace ArtTrail.OptimizeExposure {

    /// <summary>
    /// Exported ResourceDictionary holding the DataTemplate for the Optimize Exposure instruction.
    /// </summary>
    [Export(typeof(ResourceDictionary))]
    public partial class OptimizeExposureTemplates : ResourceDictionary {
        public OptimizeExposureTemplates() {
            InitializeComponent();
        }
    }
}
