namespace Skyline.DataMiner.Solutions.SatOps.GQI.Tests.Updates
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.VisualStudio.TestTools.UnitTesting;
    using Moq;
    using Skyline.DataMiner.Analytics.GenericInterface;
    using Skyline.DataMiner.Net;
    using Skyline.DataMiner.Net.Apps.DataMinerObjectModel;
    using Skyline.DataMiner.Net.Apps.DataMinerObjectModel.EventMessages;
    using Skyline.DataMiner.Net.Messages;
    using Skyline.DataMiner.Net.SubscriptionFilters;
    using Skyline.DataMiner.Solutions.SatOps.GQI.Updates;

    [TestClass]
    public class DomQueryUpdatesTests
    {
        [TestMethod]
        public void SnapshotDiff_PublishesOnlyAddedChangedAndRemovedRows()
        {
            using var harness = new UpdateHarness();
            var rows = new[]
            {
                Row("removed", 1),
                Row("display", 2),
                Row("value", 3),
                Row("same", 4),
            };
            var updates = harness.CreateUpdates(() => rows);
            harness.Start(updates);

            rows = new[]
            {
                Row("display", 2, "New display"),
                Row("value", 30),
                Row("same", 4),
                Row("added", 5),
            };
            harness.Notify();
            updates.Refresh();

            harness.Updater.Verify(u => u.RemoveRow("removed"), Times.Once);
            harness.Updater.Verify(u => u.UpdateRow(It.Is<GQIRow>(r => r.Key == "display")), Times.Once);
            harness.Updater.Verify(u => u.UpdateRow(It.Is<GQIRow>(r => r.Key == "value")), Times.Once);
            harness.Updater.Verify(u => u.AddRow(It.Is<GQIRow>(r => r.Key == "added")), Times.Once);
            harness.Updater.Verify(u => u.UpdateRow(It.Is<GQIRow>(r => r.Key == "same")), Times.Never);

            harness.Notify();
            updates.Refresh();
            harness.Updater.Verify(u => u.AddRow(It.IsAny<GQIRow>()), Times.Once);
            harness.Updater.Verify(u => u.UpdateRow(It.IsAny<GQIRow>()), Times.Exactly(2));
        }

        [TestMethod]
        public void InitialRead_QueuesConcurrentEventsWithoutPublishingBeforeInitialRows()
        {
            using var harness = new UpdateHarness();
            var reads = 0;
            var updates = harness.CreateUpdates(() =>
            {
                if (Interlocked.Increment(ref reads) == 1)
                {
                    harness.Notify();
                    return new[] { Row("booking", 1) };
                }

                return new[] { Row("booking", 2) };
            });
            updates.Start(harness.Updater.Object);
            harness.Notify();
            updates.Refresh();
            Assert.AreEqual(0, reads);
            Assert.AreEqual(0, harness.Updater.Invocations.Count);

            Assert.AreEqual(1, updates.ReadInitial()[0].Cells[0].Value);
            updates.Refresh();
            harness.Updater.Verify(u => u.UpdateRow(It.Is<GQIRow>(r => (int)r.Cells[0].Value == 2)), Times.Once);
        }

        [TestMethod]
        public void Stop_DetachesSubscriptionsAndIgnoresUnrelatedSets()
        {
            using var harness = new UpdateHarness();
            var reads = 0;
            var updates = harness.CreateUpdates(() =>
            {
                Interlocked.Increment(ref reads);
                return Array.Empty<GQIRow>();
            });
            harness.Start(updates);
            harness.Notify(setIds: new[] { "another-query" });
            updates.Refresh();
            Assert.AreEqual(1, reads);
            harness.Notify(status: true);
            updates.Refresh();
            Assert.AreEqual(2, reads);
            var setIds = harness.Subscriptions.Keys.ToArray();

            updates.Stop();
            updates.Stop();
            harness.Notify(setIds: setIds);
            updates.Refresh();

            Assert.AreEqual(2, reads);
            Assert.AreEqual(0, harness.Subscriptions.Count);
            harness.Connection.Verify(c => c.ClearSubscriptions(It.IsAny<string>()), Times.Exactly(2));
            harness.Connection.VerifyRemove(c => c.OnNewMessage -= It.IsAny<NewMessageEventHandler>(), Times.Exactly(2));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void FailedRefresh_LogsAndRetriesWithoutDeletingTheLastGoodSnapshot(bool duplicateKeys)
        {
            using var harness = new UpdateHarness();
            var reads = 0;
            var updates = harness.CreateUpdates(() =>
            {
                var count = Interlocked.Increment(ref reads);
                if (count == 2)
                {
                    if (duplicateKeys)
                    {
                        return new[] { Row("duplicate", 1), Row("duplicate", 2) };
                    }

                    throw new InvalidOperationException("Temporary read failure");
                }

                return new[] { Row("booking", count == 1 ? 1 : 2) };
            });
            harness.Start(updates);
            harness.Notify();

            WaitUntil(() => harness.Rows.TryGetValue("booking", out var row) && (int)row.Cells[0].Value == 2);
            harness.Logger.Verify(l => l.Error(It.IsAny<Exception>(), It.Is<string>(s => s.Contains("Retrying"))), Times.Once);
            harness.Updater.Verify(u => u.RemoveRow(It.IsAny<string>()), Times.Never);
            harness.Updater.Verify(u => u.AddRow(It.IsAny<GQIRow>()), Times.Never);
        }

        [TestMethod]
        [DataRow(1)]
        [DataRow(2)]
        public void PartialSubscriptionFailure_CleansUpAndCanBeDestroyedAgain(int failingCall)
        {
            using var harness = new UpdateHarness();
            var calls = 0;
            harness.Connection.Setup(c => c.AddSubscription(It.IsAny<string>(), It.IsAny<SubscriptionFilter[]>()))
                .Callback<string, SubscriptionFilter[]>((id, filters) =>
                {
                    harness.Subscriptions.Add(id, filters);
                    if (++calls == failingCall)
                    {
                        throw new InvalidOperationException("Subscription failed");
                    }
                });
            var updates = harness.CreateUpdates(() => Array.Empty<GQIRow>());

            Assert.ThrowsException<InvalidOperationException>(() => updates.Start(harness.Updater.Object));
            updates.Stop();

            Assert.AreEqual(0, harness.Subscriptions.Count);
            harness.Connection.Verify(c => c.ClearSubscriptions(It.IsAny<string>()), Times.Exactly(failingCall));
            harness.Logger.Verify(l => l.Error(It.IsAny<Exception>(), It.Is<string>(s => s.Contains("start"))), Times.Once);
        }

        [TestMethod]
        public void Subscriptions_GroupDefinitionsByModuleAndRestrictCrudEvents()
        {
            using var harness = new UpdateHarness();
            var job = SatOpsDomDefinitions.Jobs;
            var plan = SatOpsDomDefinitions.TransponderPlans;
            var slot = SatOpsDomDefinitions.TransponderSlots;
            var updates = harness.CreateUpdates(() => Array.Empty<GQIRow>(), job, plan, slot);
            harness.Start(updates);

            Assert.AreEqual(4, harness.Subscriptions.Count);
            var crudSubscriptions = harness.Subscriptions.Values
                .Where(filters => filters.OfType<ModuleEventSubscriptionFilter<DomInstancesChangedEventMessage>>().Any())
                .ToArray();
            Assert.AreEqual(2, crudSubscriptions.Length);
            foreach (var filters in crudSubscriptions)
            {
                var module = filters.OfType<ModuleEventSubscriptionFilter<DomInstancesChangedEventMessage>>().Single().ModuleId;
                var predicate = filters.OfType<SubscriptionFilter<DomInstancesChangedEventMessage, DomInstance>>().Single().Filter.getLambda();
                Assert.AreEqual(module == job.ModuleId, predicate(new DomInstance { DomDefinitionId = job }));
                Assert.AreEqual(module == plan.ModuleId, predicate(new DomInstance { DomDefinitionId = plan }));
                Assert.AreEqual(module == slot.ModuleId, predicate(new DomInstance { DomDefinitionId = slot }));
                Assert.IsFalse(predicate(new DomInstance { DomDefinitionId = new DomDefinitionId(Guid.NewGuid()) }));
            }

            var statusModules = harness.Subscriptions.Values.SelectMany(filters => filters)
                .OfType<ModuleEventSubscriptionFilter<DomInstanceStatusChangedEventMessage>>()
                .Select(filter => filter.ModuleId).ToArray();
            CollectionAssert.AreEquivalent(new[] { job.ModuleId, plan.ModuleId }, statusModules);
        }

        [TestMethod]
        [DataRow("(slc)workflow", false)]
        [DataRow("(slc)workflow", true)]
        [DataRow("(slc)satellite_management", false)]
        [DataRow("(slc)satellite_management", true)]
        public void ModuleEvents_RefreshRowsThroughTheTimer(string module, bool status)
        {
            using var harness = new UpdateHarness();
            var reads = 0;
            var updates = harness.CreateUpdates(() => new[] { Row("booking", Interlocked.Increment(ref reads)) },
                SatOpsDomDefinitions.Jobs, SatOpsDomDefinitions.Transponders);
            harness.Start(updates);

            harness.Notify(status, module);

            WaitUntil(() => harness.Rows.TryGetValue("booking", out var row) && (int)row.Cells[0].Value == 2);
            harness.Updater.Verify(u => u.UpdateRow(It.IsAny<GQIRow>()), Times.Once);
        }

        [TestMethod]
        public async Task Refresh_QueuesEventsArrivingDuringARead()
        {
            using var harness = new UpdateHarness();
            using var readEntered = new ManualResetEventSlim();
            using var releaseRead = new ManualResetEventSlim();
            var reads = 0;
            var value = 1;
            var updates = harness.CreateUpdates(() =>
            {
                var count = Interlocked.Increment(ref reads);
                var snapshot = Volatile.Read(ref value);
                if (count == 2)
                {
                    readEntered.Set();
                    Assert.IsTrue(releaseRead.Wait(TimeSpan.FromSeconds(5)), "The blocked read was not released.");
                }

                return new[] { Row("booking", snapshot) };
            });
            harness.Start(updates);
            Volatile.Write(ref value, 2);
            harness.Notify();
            var refresh = Task.Run(updates.Refresh);
            try
            {
                Assert.IsTrue(readEntered.Wait(TimeSpan.FromSeconds(5)), "The refresh did not start.");
                Volatile.Write(ref value, 3);
                harness.Notify();
            }
            finally
            {
                releaseRead.Set();
                await refresh;
            }

            WaitUntil(() => harness.Rows.TryGetValue("booking", out var row) && (int)row.Cells[0].Value == 3);
            Assert.AreEqual(3, reads);
            harness.Updater.Verify(u => u.UpdateRow(It.Is<GQIRow>(r => (int)r.Cells[0].Value == 2)), Times.Once);
            harness.Updater.Verify(u => u.UpdateRow(It.Is<GQIRow>(r => (int)r.Cells[0].Value == 3)), Times.Once);
        }

        [TestMethod]
        public void Stop_CancelsARefreshScheduledDuringTheInitialRead()
        {
            using var harness = new UpdateHarness();
            var reads = 0;
            DomQueryUpdates updates = null;
            updates = harness.CreateUpdates(() =>
            {
                Interlocked.Increment(ref reads);
                harness.Notify();
                updates.Stop();
                return new[] { Row("booking", 1) };
            });
            harness.Start(updates);

            updates.Refresh();

            Assert.AreEqual(1, reads);
            Assert.AreEqual(0, harness.Subscriptions.Count);
            Assert.AreEqual(0, harness.Updater.Invocations.Count);
        }

        [TestMethod]
        public void FailedCleanup_LogsErrorsAndRetriesOnlyTheRemainingSubscriptions()
        {
            using var harness = new UpdateHarness();
            var updates = harness.CreateUpdates(() => Array.Empty<GQIRow>());
            harness.Start(updates);
            var failingSet = harness.Subscriptions.Keys.First();
            var failed = false;
            harness.Connection.Setup(c => c.ClearSubscriptions(It.IsAny<string>()))
                .Callback<string>(id =>
                {
                    if (id == failingSet && !failed)
                    {
                        failed = true;
                        throw new InvalidOperationException("Temporary cleanup failure");
                    }

                    harness.Subscriptions.Remove(id);
                });

            var exception = Assert.ThrowsException<AggregateException>(updates.Stop);
            Assert.AreEqual(1, exception.InnerExceptions.Count);
            Assert.AreEqual(1, harness.Subscriptions.Count);
            harness.Logger.Verify(l => l.Error(It.IsAny<Exception>(), It.Is<string>(s => s.Contains(failingSet))), Times.Once);

            updates.Stop();

            Assert.AreEqual(0, harness.Subscriptions.Count);
            harness.Connection.Verify(c => c.ClearSubscriptions(failingSet), Times.Exactly(2));
            harness.Connection.Verify(c => c.ClearSubscriptions(It.IsAny<string>()), Times.Exactly(3));
        }

        private static GQIRow Row(string key, int value, string display = null)
        {
            return new GQIRow(key, new[] { new GQICell { Value = value, DisplayValue = display } });
        }

        private static void WaitUntil(Func<bool> condition)
        {
            Assert.IsTrue(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5)), "Expected live update was not published.");
        }

        private sealed class UpdateHarness : IDisposable
        {
            private DomQueryUpdates _updates;

            public UpdateHarness()
            {
                Connection.Setup(c => c.AddSubscription(It.IsAny<string>(), It.IsAny<SubscriptionFilter[]>()))
                    .Callback<string, SubscriptionFilter[]>((id, filters) => Subscriptions.Add(id, filters));
                Connection.Setup(c => c.ClearSubscriptions(It.IsAny<string>())).Callback<string>(id => Subscriptions.Remove(id));
                Updater.Setup(u => u.AddRow(It.IsAny<GQIRow>())).Callback<GQIRow>(row => Rows[row.Key] = row);
                Updater.Setup(u => u.UpdateRow(It.IsAny<GQIRow>())).Callback<GQIRow>(row => Rows[row.Key] = row);
                Updater.Setup(u => u.RemoveRow(It.IsAny<string>())).Callback<string>(key => Rows.TryRemove(key, out _));
            }

            public Mock<IConnection> Connection { get; } = new Mock<IConnection>();

            public Mock<IGQILogger> Logger { get; } = new Mock<IGQILogger>();

            public Mock<IGQIUpdater> Updater { get; } = new Mock<IGQIUpdater>();

            public ConcurrentDictionary<string, GQIRow> Rows { get; } = new ConcurrentDictionary<string, GQIRow>();

            public Dictionary<string, SubscriptionFilter[]> Subscriptions { get; } = new Dictionary<string, SubscriptionFilter[]>();

            public DomQueryUpdates CreateUpdates(Func<GQIRow[]> reader, params DomDefinitionId[] definitions)
            {
                _updates = new DomQueryUpdates(Connection.Object, Logger.Object, reader,
                    definitions.Length == 0 ? new[] { SatOpsDomDefinitions.Transponders } : definitions);
                return _updates;
            }

            public void Start(DomQueryUpdates updates)
            {
                updates.Start(Updater.Object);
                foreach (var row in updates.ReadInitial())
                {
                    Assert.IsTrue(Rows.TryAdd(row.Key, row), "Initial row keys must be unique.");
                }
            }

            public void Notify(bool status = false, string module = "(slc)satellite_management", string[] setIds = null)
            {
                var matchingSets = Subscriptions.Where(subscription => status
                    ? subscription.Value.OfType<ModuleEventSubscriptionFilter<DomInstanceStatusChangedEventMessage>>().Any(filter => filter.ModuleId == module)
                    : subscription.Value.OfType<ModuleEventSubscriptionFilter<DomInstancesChangedEventMessage>>().Any(filter => filter.ModuleId == module));
                DMSMessage message = status
                    ? new DomInstanceStatusChangedEventMessage(module)
                    : new DomInstancesChangedEventMessage(1, module);
                Connection.Raise(c => c.OnNewMessage += null, Connection.Object, new NewMessageEventArgs(new EventWithSetIDs
                {
                    WrappedMessage = message,
                    SetIDs = setIds ?? matchingSets.Select(subscription => subscription.Key).ToArray(),
                }));
            }

            public void Dispose() => _updates?.Stop();
        }
    }
}
