namespace Skyline.DataMiner.Solutions.SatOps.Common.API.Repositories.SatelliteManagement.Satellite
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Skyline.DataMiner.Solutions.MediaOps.Plan.API;
    using Skyline.DataMiner.Solutions.MediaOps.Plan.Exceptions;
    using Skyline.DataMiner.Solutions.SatOps.Common.API.Constants;
    using Skyline.DataMiner.Solutions.SatOps.Common.API.Objects.SatelliteManagement.Satellite;
    using Skyline.DataMiner.Solutions.SatOps.Common.API.Objects.SatelliteManagement.Transponder;

    internal sealed class SatelliteResourceRename
    {
        private readonly IMediaOpsPlanApi planApi;

        internal SatelliteResourceRename(IMediaOpsPlanApi planApi)
        {
            this.planApi = planApi ?? throw new ArgumentNullException(nameof(planApi));
        }

        internal Satellite Execute(
            IEnumerable<Transponder> transponders,
            string oldName,
            string name,
            bool removeOldOption,
            Func<Satellite> saveSatellite)
        {
            var resources = transponders
                .Where(item => item.DOMResource.HasValue && item.DOMResource.Value != Guid.Empty)
                .Select(item => item.DOMResource.Value)
                .Distinct()
                .Select(id => planApi.Resources.Read(id)
                    ?? throw new InvalidOperationException($"Cannot rename satellite '{name}': linked resource '{id}' was not found."))
                .ToList();

            if (resources.Count == 0)
                return saveSatellite();

            var capability = planApi.Capabilities.Read(PredefinedGuids.SatelliteCapabilityGuid)
                ?? throw new InvalidOperationException($"Cannot rename satellite '{name}': the Satellite capability was not found.");
            var settings = resources.Select(resource => GetSatelliteSettings(resource, capability.Id)).ToList();
            var originalValues = settings.Select(setting => setting.Discretes.ToList()).ToList();
            var changedResources = new List<int>();
            var addedDiscrete = false;
            var oldRemovalAttempted = false;
            var oldOptionExists = !string.IsNullOrEmpty(oldName) && capability.Discretes.Contains(oldName);

            if (!capability.Discretes.Contains(name))
            {
                capability.AddDiscrete(name);
                planApi.Capabilities.Update(capability);
                addedDiscrete = true;
            }

            try
            {
                for (int index = 0; index < resources.Count; index++)
                {
                    if (originalValues[index].SequenceEqual(new[] { name }))
                        continue;

                    settings[index].SetDiscretes(new[] { name });
                    changedResources.Add(index);
                    planApi.Resources.Update(resources[index]);
                }

                if (removeOldOption && oldOptionExists && !string.Equals(oldName, name, StringComparison.Ordinal))
                {
                    var currentCapability = planApi.Capabilities.Read(capability.Id)
                        ?? throw new InvalidOperationException("The Satellite capability was not found.");
                    if (currentCapability.Discretes.Contains(oldName))
                    {
                        oldRemovalAttempted = true;
                        currentCapability.RemoveDiscrete(oldName);
                        planApi.Capabilities.Update(currentCapability);
                    }
                }

                return saveSatellite();
            }
            catch (Exception failure)
            {
                RestoreResources(resources, settings, originalValues, changedResources, oldName, name, failure, addedDiscrete, oldRemovalAttempted);
                var reason = GetRenameFailureReason(failure);
                if (reason != null)
                    throw new RenameException(reason, new[] { failure });

                throw;
            }
        }

        private void RestoreResources(
            IReadOnlyList<Resource> resources,
            IReadOnlyList<CapabilitySettings> settings,
            IReadOnlyList<List<string>> originalValues,
            IEnumerable<int> changedResources,
            string oldName,
            string name,
            Exception failure,
            bool addedDiscrete,
            bool oldRemovalAttempted)
        {
            var errors = new List<Exception> { failure };
            if (oldRemovalAttempted)
            {
                try
                {
                    var capability = planApi.Capabilities.Read(PredefinedGuids.SatelliteCapabilityGuid)
                        ?? throw new InvalidOperationException("The Satellite capability was not found.");
                    if (!capability.Discretes.Contains(oldName))
                    {
                        capability.AddDiscrete(oldName);
                        planApi.Capabilities.Update(capability);
                    }
                }
                catch (Exception rollbackFailure)
                {
                    errors.Add(new InvalidOperationException(
                        $"Could not restore Satellite capability option '{oldName}'.", rollbackFailure));
                }
            }

            foreach (var index in changedResources.Reverse())
            {
                try
                {
                    settings[index].SetDiscretes(originalValues[index]);
                    planApi.Resources.Update(resources[index]);
                }
                catch (Exception rollbackFailure)
                {
                    errors.Add(new InvalidOperationException(
                        $"Could not restore Satellite capability on resource '{resources[index].Id}'.", rollbackFailure));
                }
            }

            if (addedDiscrete && errors.Count == 1)
            {
                try
                {
                    var capability = planApi.Capabilities.Read(PredefinedGuids.SatelliteCapabilityGuid)
                        ?? throw new InvalidOperationException("The Satellite capability was not found.");
                    if (capability.Discretes.Contains(name))
                    {
                        capability.RemoveDiscrete(name);
                        planApi.Capabilities.Update(capability);
                    }
                }
                catch (Exception rollbackFailure)
                {
                    errors.Add(new InvalidOperationException(
                        $"Could not remove Satellite capability option '{name}' after the failed rename.", rollbackFailure));
                }
            }

            if (errors.Count > 1)
            {
                var reason = GetRenameFailureReason(failure) ?? "This satellite couldn't be renamed.";
                throw new RenameException(reason + " Some related changes may not have been restored. Contact the SatOps team.", errors);
            }
        }

        private static string GetRenameFailureReason(Exception failure)
        {
            while (!(failure is MediaOpsException) && failure?.InnerException != null)
                failure = failure.InnerException;

            var errors = (failure as MediaOpsException)?.TraceData?.ErrorData;
            if (errors?.OfType<ResourceUpdateWouldQuarantineJobsError>().Any() == true)
                return "This satellite can't be renamed because the change would affect a booking using a linked transponder.";

            if (errors?.OfType<CapabilityDiscreteValueInUseError>().Any() == true)
                return "This satellite can't be renamed because its current name is still in use.";

            return null;
        }

        internal sealed class RenameException : AggregateException
        {
            private readonly string message;

            internal RenameException(string message, IEnumerable<Exception> errors)
                : base(message, errors)
            {
                this.message = message;
            }

            public override string Message => message;
        }

        private static CapabilitySettings GetSatelliteSettings(Resource resource, Guid capabilityId)
        {
            return resource.Capabilities.SingleOrDefault(setting => setting.Id == capabilityId)
                ?? throw new InvalidOperationException(
                    $"Cannot rename satellite: linked resource '{resource.Id}' has no Satellite capability.");
        }
    }
}
