namespace Skyline.DataMiner.Solutions.SatOps.GQI.Updates
{
    using System;
    using Skyline.DataMiner.Net.Apps.DataMinerObjectModel;
    using Skyline.DataMiner.Solutions.SatOps.Common.DOM.Model;

    /// <summary>
    /// Provides DOM definition identities for SatOps GQI subscriptions.
    /// </summary>
    /// <remarks>
    /// Each property returns a new identity so callers cannot mutate the generated DOM model's shared identities.
    /// </remarks>
    public static class SatOpsDomDefinitions
    {
        /// <summary>
        /// Gets the MediaOps Plan workflow job definition used by transponder reservations.
        /// </summary>
        public static DomDefinitionId Jobs
        {
            get
            {
                // MediaOps Plan 2.0 does not expose its generated workflow definition IDs publicly.
                return new DomDefinitionId(new Guid("094b7503-2cd8-4e86-a189-c33076cabfbc"))
                {
                    ModuleId = "(slc)workflow",
                };
            }
        }

        /// <summary>
        /// Gets the satellite definition.
        /// </summary>
        public static DomDefinitionId Satellites => Copy(SlcSatellite_ManagementIds.Definitions.Satellites);

        ///<summary>
        /// Gets the beam definition
        /// </summary>
        public static DomDefinitionId Beams => Copy(SlcSatellite_ManagementIds.Definitions.Beams);

        /// <summary>
        /// Gets the transponder definition.
        /// </summary>
        public static DomDefinitionId Transponders => Copy(SlcSatellite_ManagementIds.Definitions.Transponders);

        /// <summary>
        /// Gets the transponder plan definition.
        /// </summary>
        public static DomDefinitionId TransponderPlans => Copy(SlcSatellite_ManagementIds.Definitions.TransponderPlans);

        /// <summary>
        /// Gets the transponder plan row definition.
        /// </summary>
        public static DomDefinitionId TransponderPlanRows => Copy(SlcSatellite_ManagementIds.Definitions.TransponderPlanRows);

        /// <summary>
        /// Gets the transponder slot definition.
        /// </summary>
        public static DomDefinitionId TransponderSlots => Copy(SlcSatellite_ManagementIds.Definitions.TransponderSlots);

        private static DomDefinitionId Copy(DomDefinitionId definition)
        {
            return new DomDefinitionId(definition.Id) { ModuleId = definition.ModuleId };
        }
    }
}
