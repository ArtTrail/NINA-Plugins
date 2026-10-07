using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel.Composition;
using System.Linq;
using Newtonsoft.Json;
using NINA.Astrometry;
using NINA.Astrometry.Interfaces;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Trigger;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.ViewModel;

namespace ArtTrail.PandoraTargets {

    /// <summary>
    /// Advanced Sequencer container for the Pandora programme. Derives from NINA's own
    /// DeepSkyObjectContainer so it inherits the target (InputTarget) + NighttimeData, and
    /// therefore NINA's built-in nighttime altitude chart, for free. The only thing added is
    /// a fixed dropdown of 21 Pandora targets: selecting one sets the host-star coordinates,
    /// which makes the inherited chart re-plot automatically.
    ///
    /// Iteration 3 (next) will add the generator that fills the prep/imaging instruction blocks.
    /// </summary>
    [ExportMetadata("Name", "Pandora Target")]
    [ExportMetadata("Description", "Pick a Pandora exoplanet target; shows its RA/Dec and altitude chart and (next) builds the transit imaging block.")]
    [ExportMetadata("Icon", "TelescopeSVG")]
    [ExportMetadata("Category", "Pandora")]
    [Export(typeof(ISequenceItem))]
    [Export(typeof(ISequenceContainer))]
    [JsonObject(MemberSerialization.OptIn)]
    public class PandoraTargetContainer : DeepSkyObjectContainer {

        // The base class keeps these private, so we hold our own references for Clone().
        private readonly IProfileService profileService;
        private readonly INighttimeCalculator nighttimeCalculator;
        private readonly IFramingAssistantVM framingAssistantVM;
        private readonly IApplicationMediator applicationMediator;
        private readonly IPlanetariumFactory planetariumFactory;
        private readonly ICameraMediator cameraMediator;
        private readonly IFilterWheelMediator filterWheelMediator;

        private PandoraTarget? selectedTarget;

        [ImportingConstructor]
        public PandoraTargetContainer(
                IProfileService profileService,
                INighttimeCalculator nighttimeCalculator,
                IFramingAssistantVM framingAssistantVM,
                IApplicationMediator applicationMediator,
                IPlanetariumFactory planetariumFactory,
                ICameraMediator cameraMediator,
                IFilterWheelMediator filterWheelMediator)
            : base(profileService, nighttimeCalculator, framingAssistantVM, applicationMediator,
                   planetariumFactory, cameraMediator, filterWheelMediator) {
            this.profileService = profileService;
            this.nighttimeCalculator = nighttimeCalculator;
            this.framingAssistantVM = framingAssistantVM;
            this.applicationMediator = applicationMediator;
            this.planetariumFactory = planetariumFactory;
            this.cameraMediator = cameraMediator;
            this.filterWheelMediator = filterWheelMediator;
        }

        /// <summary>The fixed Pandora target list that backs the dropdown.</summary>
        public IReadOnlyList<PandoraTarget> Targets => PandoraTargetCatalog.Targets;

        /// <summary>RA of the selected target formatted to 0.01s precision. NINA's own
        /// Coordinates.RAString only shows whole seconds, which is too coarse for photometry.</summary>
        public string RaText {
            get {
                var ic = Target?.InputCoordinates;
                return ic == null ? "" : $"{ic.RAHours:00}:{ic.RAMinutes:00}:{ic.RASeconds:00.00}";
            }
        }

        /// <summary>Dec of the selected target formatted to 0.1 arcsec precision.</summary>
        public string DecText {
            get {
                var ic = Target?.InputCoordinates;
                if (ic == null) return "";
                return $"{(ic.NegativeDec ? "-" : "+")}{ic.DecDegrees:00}:{ic.DecMinutes:00}:{ic.DecSeconds:00.0}";
            }
        }

        /// <summary>
        /// The currently selected dropdown target. Setting it pushes the host-star name and
        /// J2000 coordinates into the inherited <see cref="DeepSkyObjectContainer.Target"/>,
        /// which raises CoordinatesChanged and makes the altitude chart re-plot.
        /// </summary>
        public PandoraTarget? SelectedTarget {
            get => selectedTarget;
            set {
                selectedTarget = value;
                if (value != null && Target != null) {
                    Target.TargetName = value.PlanetName;
                    Target.InputCoordinates.Coordinates = new Coordinates(
                        Angle.ByDegree(value.RADegrees), Angle.ByDegree(value.DecDegrees), Epoch.J2000);
                    Target.PositionAngle = 0;
                    Name = value.PlanetName;
                }
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(RaText));
                RaisePropertyChanged(nameof(DecText));
            }
        }

        /// <summary>Persists the selection by planet name so the dropdown restores on reload.</summary>
        [JsonProperty]
        public string? SelectedPlanetName {
            get => selectedTarget?.PlanetName;
            set {
                var match = PandoraTargetCatalog.Targets.FirstOrDefault(t => t.PlanetName == value);
                if (match != null) {
                    SelectedTarget = match;
                }
            }
        }

        public override object Clone() {
            var clone = new PandoraTargetContainer(profileService, nighttimeCalculator, framingAssistantVM,
                    applicationMediator, planetariumFactory, cameraMediator, filterWheelMediator) {
                Icon = Icon,
                Name = Name,
                Category = Category,
                Description = Description,
                Items = new ObservableCollection<ISequenceItem>(Items.Select(i => (ISequenceItem)i.Clone())),
                Triggers = new ObservableCollection<ISequenceTrigger>(Triggers.Select(t => (ISequenceTrigger)t.Clone())),
                Conditions = new ObservableCollection<ISequenceCondition>(Conditions.Select(c => (ISequenceCondition)c.Clone())),
            };

            if (selectedTarget != null) {
                clone.SelectedTarget = selectedTarget;
            } else {
                clone.Target.TargetName = Target.TargetName;
                clone.Target.InputCoordinates.Coordinates = Target.InputCoordinates.Coordinates.Transform(Epoch.J2000);
                clone.Target.PositionAngle = Target.PositionAngle;
            }

            foreach (var item in clone.Items) {
                item.AttachNewParent(clone);
            }
            foreach (var condition in clone.Conditions) {
                condition.AttachNewParent(clone);
            }
            foreach (var trigger in clone.Triggers) {
                trigger.AttachNewParent(clone);
            }

            return clone;
        }
    }
}
