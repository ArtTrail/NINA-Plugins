using System.ComponentModel.Composition;
using System.Windows;

namespace ArtTrail.LiveCalibration {

    /// <summary>Exported ResourceDictionary with the instructions' templates and the settings page.</summary>
    [Export(typeof(ResourceDictionary))]
    public partial class LiveCalibrationTemplates : ResourceDictionary {
        public LiveCalibrationTemplates() {
            InitializeComponent();
        }
    }
}
