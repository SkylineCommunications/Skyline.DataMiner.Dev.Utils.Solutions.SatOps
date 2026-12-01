namespace Skyline.DataMiner.Solutions.SatOps.Common.API.Repositories.SatelliteManagement.Satellite
{
    using Skyline.DataMiner.Net.Apps.DataMinerObjectModel;
    using Skyline.DataMiner.Net.Messages.SLDataGateway;
    using Skyline.DataMiner.SDM;
    using Skyline.DataMiner.Solutions.SatOps.Common.API;
    using Skyline.DataMiner.Solutions.SatOps.Common.API.Objects.SatelliteManagement;
    using Skyline.DataMiner.Solutions.SatOps.Common.API.Objects.SatelliteManagement.Satellite;
    using Skyline.DataMiner.Solutions.SatOps.Common.API.Querying;
    using Skyline.DataMiner.Solutions.SatOps.Common.API.Querying.Satellite;
    using Skyline.DataMiner.Solutions.SatOps.Common.API.Repositories;
    using Skyline.DataMiner.Solutions.SatOps.Common.DOM.Model;
    using Skyline.DataMiner.Solutions.SatOps.Common.Logging;
    using SLDataGateway.API.Types.Querying;
    using SLDataGateway.API.Querying;
    using System;
    using System.Collections.Generic;
    using System.Linq;

    internal class SatelliteRepository : Repository, ISatelliteRepository
    {

        public SatelliteRepository(SatOpsApi satOpsApi) : base(satOpsApi)
        {
        }

        private readonly SatelliteFilterTranslator filterTranslator = new SatelliteFilterTranslator();

        private DomHelper DomHelper => SatOpsApi.SlcSatelliteManagementHelper.DomHelper;

        private static bool IsSatelliteInstance(DomInstance instance)
        {
            return instance.DomDefinitionId.Equals(SlcSatellite_ManagementIds.Definitions.Satellites);
        }

        public long Count()
        {
            return DomHelper.DomInstances.Read(new TRUEFilterElement<DomInstance>())
                .LongCount(IsSatelliteInstance);
        }

        public IReadOnlyCollection<Satellite> Create(IEnumerable<Satellite> oToCreate)
        {
            return oToCreate.Select(Create).ToList();
        }

        public Satellite Create(Satellite oToCreate)
        {
            if (oToCreate.Id != Guid.Empty && Read(oToCreate.Id) != null)
                throw new InvalidOperationException(ExceptionMessages.CannotCreateExistingSatellite);

            return CreateInternal(oToCreate);
        }

        public IReadOnlyCollection<Satellite> CreateOrUpdate(IEnumerable<Satellite> oToCreateOrUpdate)
        {
            var results = new List<Satellite>();
            foreach (var satellite in oToCreateOrUpdate)
            {
                var existing = satellite.Id != Guid.Empty ? Read(satellite.Id) : null;
                var result = existing == null ? CreateInternal(satellite) : UpdateInternal(satellite, existing);
                results.Add(result);
            }

            return results;
        }

        public void Delete(Guid apiObjectId)
        {
            if (apiObjectId == Guid.Empty)
                throw new ArgumentException(ExceptionMessages.ValueCannotBeEmptyGuid, nameof(apiObjectId));

            var satellite = Read(apiObjectId);

            satellite?.ToOriginalInstance().Delete(DomHelper);
        }

        public void Delete(IEnumerable<Guid> apiObjectIds)
        {
            if (apiObjectIds == null)
                throw new ArgumentNullException(nameof(apiObjectIds));

            foreach (var id in apiObjectIds)
            {
                if (id == Guid.Empty)
                    throw new ArgumentException(ExceptionMessages.CollectionCannotContainEmptyGuidValues, nameof(apiObjectIds));

                Delete(id);
            }
        }

        public void Delete(IEnumerable<Satellite> oToDelete)
        {
            foreach (var satellite in oToDelete)
            {
                Delete(satellite);
            }
        }

        public void Delete(Satellite oToDelete)
        {
            oToDelete.ToOriginalInstance().Delete(DomHelper);
        }

        public IEnumerable<Satellite> Read()
        {
            return DomHelper.DomInstances.Read(DomInstanceExposers.DomDefinitionId.Equal(SlcSatellite_ManagementIds.Definitions.Satellites.Id))
                .Where(IsSatelliteInstance)
                .Select(di => Satellite.FromInstance(new SatellitesInstance(di)));
        }

        public Satellite Read(Guid id)
        {
            if (id == Guid.Empty)
                throw new ArgumentException(ExceptionMessages.ValueCannotBeEmptyGuid, nameof(id));

            var filter = DomInstanceExposers.Id.Equal(new DomInstanceId(id) { ModuleId = SlcSatellite_ManagementIds.ModuleId });
            var domInstance = DomHelper.DomInstances.Read(filter).FirstOrDefault();
            if (domInstance == null || !IsSatelliteInstance(domInstance))
                return null;

            return Satellite.FromInstance(new SatellitesInstance(domInstance));
        }

        public IEnumerable<Satellite> Read(IEnumerable<Guid> ids)
        {
            if (ids == null)
                throw new ArgumentNullException(nameof(ids));

            var idSet = new HashSet<Guid>();
            foreach (var id in ids)
            {
                if (id == Guid.Empty)
                    throw new ArgumentException(ExceptionMessages.CollectionCannotContainEmptyGuidValues, nameof(ids));

                idSet.Add(id);
            }

            var idFilter = DomInstanceFilterHelper.BuildIdOrFilter(idSet, SlcSatellite_ManagementIds.ModuleId);
            if (idFilter == null)
                return Enumerable.Empty<Satellite>();

            return DomHelper.DomInstances.Read(idFilter)
                .Where(di => IsSatelliteInstance(di) && idSet.Contains(di.ID.Id))
                .Select(di => Satellite.FromInstance(new SatellitesInstance(di)));
        }

        public IEnumerable<Satellite> Read(FilterElement<Satellite> filter)
        {
            if (filter.isEmpty())
            {
                return Enumerable.Empty<Satellite>();
            }

            var domFilter = filterTranslator.Translate(filter);
            return Satellite.InstantiateSatellites(SatOpsApi.SlcSatelliteManagementHelper.GetSatellites(domFilter));
        }

        public IEnumerable<Satellite> Read(IQuery<Satellite> query)
        {
            if (query == null)
                throw new ArgumentNullException(nameof(query));

            var domQuery = filterTranslator.TranslateQuery(query);
            return Satellite.InstantiateSatellites(SatOpsApi.SlcSatelliteManagementHelper.GetSatellites(domQuery));
        }

        public IEnumerable<Satellite> ReadFiltered(InstanceStatus? status = null, HemisphereType? hemisphere = null, FilterElement<Satellite> filter = null)
        {
            if (filter is FALSEFilterElement<Satellite> || (filter != null && filter.isEmpty()))
                return Enumerable.Empty<Satellite>();

            if (!status.HasValue && !hemisphere.HasValue && filter == null)
                return Read();

            return Satellite.InstantiateSatellites(SatOpsApi.SlcSatelliteManagementHelper.GetSatellites(BuildReadFilter(status, hemisphere, filter)));
        }

        internal FilterElement<DomInstance> BuildReadFilter(InstanceStatus? status, HemisphereType? hemisphere, FilterElement<Satellite> filter)
        {
            var domFilter = filterTranslator.Translate(filter ?? new TRUEFilterElement<Satellite>());
            if (status.HasValue)
            {
                var statusId = InstanceStatusFilterHelper.ToStatusId(
                    status.Value,
                    SlcSatellite_ManagementIds.Behaviors.SatellitesBehavior.Statuses.Draft,
                    SlcSatellite_ManagementIds.Behaviors.SatellitesBehavior.Statuses.Active,
                    SlcSatellite_ManagementIds.Behaviors.SatellitesBehavior.Statuses.Deprecated,
                    SlcSatellite_ManagementIds.Behaviors.SatellitesBehavior.Statuses.Error);
                domFilter = domFilter.AND(DomInstanceExposers.StatusId.Equal(statusId));
            }

            if (hemisphere.HasValue)
            {
                var hemisphereValue = SatelliteFilterTranslator.ConvertHemisphere(hemisphere.Value);
                domFilter = domFilter.AND(DomInstanceExposers.FieldValues.DomInstanceField(SlcSatellite_ManagementIds.Sections.General.Hemisphere).Equal(hemisphereValue));
            }

            return domFilter;
        }

        public Satellite Activate(Guid id)
        {
            if (id == Guid.Empty)
                throw new ArgumentException(ExceptionMessages.ValueCannotBeEmptyGuid, nameof(id));

            return DoTransition(id, SlcSatellite_ManagementIds.Behaviors.SatellitesBehavior.Transitions.Draft_To_Active);
        }
        public Satellite Activate(Satellite satellite)
        {
            if (satellite == null)
                throw new ArgumentNullException(nameof(satellite));

            return Activate(satellite.Id);
        }

        public IReadOnlyCollection<Satellite> Activate(IEnumerable<Satellite> satellites)
        {
            if (satellites == null)
                throw new ArgumentNullException(nameof(satellites));

            if(satellites.Any(satellite => satellite == null))
                throw new ArgumentException(ExceptionMessages.CollectionCannotContainNullItems, nameof(satellites));

            return satellites.Select(s => Activate(s)).ToList();
        }

        public IReadOnlyCollection<Satellite> Activate(IEnumerable<Guid> satelliteIds)
        {
            if (satelliteIds == null)
                throw new ArgumentNullException(nameof(satelliteIds));

            foreach (var satelliteId in satelliteIds)
            {
                if (satelliteId == Guid.Empty)
                    throw new ArgumentException(ExceptionMessages.CollectionCannotContainEmptyGuidValues, nameof(satelliteIds));
            }

            return satelliteIds.Select(id => Activate(id)).ToList();
        }

        public Satellite Deprecate(Guid id)
        {
            if (id == Guid.Empty)
                throw new ArgumentException(ExceptionMessages.ValueCannotBeEmptyGuid, nameof(id));

            return DoTransition(id, SlcSatellite_ManagementIds.Behaviors.SatellitesBehavior.Transitions.Active_To_Deprecated);
        }
        public Satellite Deprecate(Satellite satellite)
        {
            if (satellite == null)
                throw new ArgumentNullException(nameof(satellite));

            return Deprecate(satellite.Id);
        }

        public IReadOnlyCollection<Satellite> Deprecate(IEnumerable<Satellite> satellites)
        {
            if (satellites == null)
                throw new ArgumentNullException(nameof(satellites));

            if (satellites.Any(satellite => satellite == null))
                throw new ArgumentException(ExceptionMessages.CollectionCannotContainNullItems, nameof(satellites));

            return satellites.Select(s => Deprecate(s)).ToList();
        }

        public IReadOnlyCollection<Satellite> Deprecate(IEnumerable<Guid> satelliteIds)
        {
            if (satelliteIds == null)
                throw new ArgumentNullException(nameof(satelliteIds));

            foreach (var satelliteId in satelliteIds)
            {
                if (satelliteId == Guid.Empty)
                    throw new ArgumentException(ExceptionMessages.CollectionCannotContainEmptyGuidValues, nameof(satelliteIds));
            }

            return satelliteIds.Select(id => Deprecate(id)).ToList();
        }

        public Satellite Reactivate(Guid id)
        {
            if (id == Guid.Empty)
                throw new ArgumentException(ExceptionMessages.ValueCannotBeEmptyGuid, nameof(id));

            return DoTransition(id, SlcSatellite_ManagementIds.Behaviors.SatellitesBehavior.Transitions.Deprecated_To_Active);
        }

        public Satellite Reactivate(Satellite satellite)
        {
            if (satellite == null)
                throw new ArgumentNullException(nameof(satellite));

            return Reactivate(satellite.Id);
        }

        public IReadOnlyCollection<Satellite> Reactivate(IEnumerable<Satellite> satellites)
        {
            if (satellites == null)
                throw new ArgumentNullException(nameof(satellites));

            if (satellites.Any(satellite => satellite == null))
                throw new ArgumentException(ExceptionMessages.CollectionCannotContainNullItems, nameof(satellites));

            return satellites.Select(s => Reactivate(s)).ToList();
        }

        public IReadOnlyCollection<Satellite> Reactivate(IEnumerable<Guid> satelliteIds)
        {
            if (satelliteIds == null)
                throw new ArgumentNullException(nameof(satelliteIds));

            foreach (var satelliteId in satelliteIds)
            {
                if (satelliteId == Guid.Empty)
                    throw new ArgumentException(ExceptionMessages.CollectionCannotContainEmptyGuidValues, nameof(satelliteIds));
            }

            return satelliteIds.Select(id => Reactivate(id)).ToList();
        }

        private Satellite DoTransition(Guid id, string transitionId)
        {
            var satellite = Read(id) ?? throw new ArgumentException(string.Format(ExceptionMessages.SatelliteWithIdWasNotFound, id), nameof(id));

            var domInstanceId = satellite.ToOriginalInstance().ID;
            var transitionedDomInstance = DomHelper.DomInstances.DoStatusTransition(domInstanceId, transitionId);
            return Satellite.FromInstance(new SatellitesInstance(transitionedDomInstance));
        }

        private Satellite CreateInternal(Satellite satellite)
        {
            var updatedInstance = satellite.ToUpdatedInstance();
            var createdDomInstance = DomHelper.DomInstances.Create(updatedInstance.ToInstance());
            return Satellite.FromInstance(new SatellitesInstance(createdDomInstance));
        }

        private Satellite UpdateInternal(Satellite satellite, Satellite existing)
        {
            if (!string.Equals(existing.Name, satellite.Name, StringComparison.Ordinal))
            {
                var transponders = SatOpsApi.Transponders.ReadBySatellite(satellite.Id).ToList();
                if (transponders.Any(item => item.DOMResource.HasValue && item.DOMResource.Value != Guid.Empty))
                {
                    var oldNameIsShared = Read(SatelliteExposers.Name.Equal(existing.Name))
                        .Any(item => item.Id != satellite.Id);
                    return new SatelliteResourceRename(SatOpsApi.MediaOpsPlan)
                        .Execute(transponders, existing.Name, satellite.Name, !oldNameIsShared, () => SaveUpdatedSatellite(satellite));
                }
            }

            return SaveUpdatedSatellite(satellite);
        }

        private Satellite SaveUpdatedSatellite(Satellite satellite)
        {
            var updatedInstance = satellite.ToUpdatedInstance();
            var updatedDomInstance = DomHelper.DomInstances.Update(updatedInstance.ToInstance());
            return Satellite.FromInstance(new SatellitesInstance(updatedDomInstance));
        }

        public IReadOnlyCollection<Satellite> Update(IEnumerable<Satellite> oToUpdate)
        {
            return oToUpdate.Select(Update).ToList();
        }

        public Satellite Update(Satellite oToUpdate)
        {
            var existing = oToUpdate.Id != Guid.Empty ? Read(oToUpdate.Id) : null;
            if (existing == null)
                throw new InvalidOperationException(ExceptionMessages.CannotUpdateNonExistingSatellite);

            return UpdateInternal(oToUpdate, existing);
        }

        public long Count(FilterElement<Satellite> filter)
        {
            if (filter.isEmpty())
            {
                return 0;
            }

            var domFilter = filterTranslator.Translate(filter);
            return SatOpsApi.SlcSatelliteManagementHelper.CountSatelliteManagementInstances(domFilter);
        }

        public long Count(IQuery<Satellite> query)
        {
            if (query == null)
                throw new ArgumentNullException(nameof(query));

            return Count(query.Filter);
        }

        public IEnumerable<IPagedResult<Satellite>> ReadPaged()
        {
            return ReadPaged(new TRUEFilterElement<Satellite>());
        }

        public IEnumerable<IPagedResult<Satellite>> ReadPaged(int pageSize)
        {
            return ReadPaged(new TRUEFilterElement<Satellite>(), pageSize);
        }

        public IEnumerable<IPagedResult<Satellite>> ReadPaged(FilterElement<Satellite> filter)
        {
            return ReadPaged(filter, 100);
        }

        public IEnumerable<IPagedResult<Satellite>> ReadPaged(IQuery<Satellite> query)
        {
            if (query == null)
                throw new ArgumentNullException(nameof(query));

            return ReadPaged(query, 100);
        }

        public IEnumerable<IPagedResult<Satellite>> ReadPaged(FilterElement<Satellite> filter, int pageSize)
        {
            if (filter == null)
                throw new ArgumentNullException(nameof(filter));

            return ReadPagedIterator(filter.ToQuery(), pageSize);
        }

        public IEnumerable<IPagedResult<Satellite>> ReadPaged(IQuery<Satellite> query, int pageSize)
        {
            if (query == null)
                throw new ArgumentNullException(nameof(query));

            return ReadPagedIterator(query, pageSize);
        }

        private IEnumerable<IPagedResult<Satellite>> ReadPagedIterator(IQuery<Satellite> query, int pageSize)
        {
            var pageNumber = 0;
            var domFilter = filterTranslator.TranslateQuery(query);
            var items = SatOpsApi.SlcSatelliteManagementHelper.GetSatellitesPaged(domFilter, pageSize);

            var enumerator = items.GetEnumerator();
            var hasNext = enumerator.MoveNext();

            while (hasNext)
            {
                var page = enumerator.Current;
                hasNext = enumerator.MoveNext();
                yield return new PagedResult<Satellite>(Satellite.InstantiateSatellites(page), pageNumber++, pageSize, hasNext);
            }
        }
    }
}
