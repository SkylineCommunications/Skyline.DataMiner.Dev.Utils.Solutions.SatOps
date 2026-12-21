namespace Skyline.DataMiner.Solutions.SatOps.GQI.Updates
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using Skyline.DataMiner.Analytics.GenericInterface;
    using Skyline.DataMiner.Net;
    using Skyline.DataMiner.Net.Apps.DataMinerObjectModel;
    using Skyline.DataMiner.Net.Apps.DataMinerObjectModel.EventMessages;
    using Skyline.DataMiner.Net.Messages;
    using Skyline.DataMiner.Net.Messages.SLDataGateway;
    using Skyline.DataMiner.Net.SubscriptionFilters;

    /// <summary>
    /// Maintains a GQI row snapshot and publishes incremental updates when subscribed DOM instances change.
    /// </summary>
    /// <remarks>
    /// The reader must return the complete filtered result with unique, stable row keys.
    /// Instance changes are filtered by definition; status changes are watched for the entire module.
    /// Reads are serialized and run outside the SLNet event-dispatch thread.
    /// </remarks>
    public sealed class DomQueryUpdates
    {
        private readonly object _refreshGate = new object();
        private readonly object _scheduleGate = new object();
        private readonly IConnection _connection;
        private readonly IGQILogger _logger;
        private readonly Func<GQIRow[]> _readRows;
        private readonly List<(string SetId, SubscriptionFilter[] Filters)> _subscriptions = new List<(string, SubscriptionFilter[])>();
        private readonly List<string> _activeSets = new List<string>();
        private Dictionary<string, GQIRow> _rows = new Dictionary<string, GQIRow>(StringComparer.Ordinal);
        private IGQIUpdater _updater;
        private Timer _timer;
        private bool _initialRead;
        private bool _dirty;

        /// <summary>
        /// Initializes a new instance of the <see cref="DomQueryUpdates"/> class.
        /// </summary>
        /// <param name="connection">The connection used to subscribe to DOM events.</param>
        /// <param name="logger">The GQI logger used to report subscription and refresh failures.</param>
        /// <param name="readRows">Reads the complete filtered result.</param>
        /// <param name="definitions">The DOM definitions that can affect the result.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="ArgumentException">No definitions are provided or a definition has an invalid identity.</exception>
        public DomQueryUpdates(IConnection connection, IGQILogger logger, Func<GQIRow[]> readRows, params DomDefinitionId[] definitions)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _readRows = readRows ?? throw new ArgumentNullException(nameof(readRows));

            if (definitions == null)
            {
                throw new ArgumentNullException(nameof(definitions));
            }

            if (definitions.Length == 0 || definitions.Any(definition =>
                definition == null || definition.Id == Guid.Empty || string.IsNullOrWhiteSpace(definition.ModuleId)))
            {
                throw new ArgumentException("At least one DOM definition with a nonempty ID and module ID is required.", nameof(definitions));
            }

            foreach (var module in definitions.GroupBy(definition => definition.ModuleId))
            {
                var filter = module.Select(definition => (FilterElement<DomInstance>)DomInstanceExposers.DomDefinitionId.Equal(definition.Id))
                    .Aggregate((left, right) => left.OR(right));
                _subscriptions.Add((Guid.NewGuid().ToString(), new SubscriptionFilter[]
                {
                    new ModuleEventSubscriptionFilter<DomInstancesChangedEventMessage>(module.Key),
                    new SubscriptionFilter<DomInstancesChangedEventMessage, DomInstance>(filter),
                }));

                // Status events have no definition ID, so the module must be watched.
                _subscriptions.Add((Guid.NewGuid().ToString(), new SubscriptionFilter[]
                {
                    new ModuleEventSubscriptionFilter<DomInstanceStatusChangedEventMessage>(module.Key),
                }));
            }
        }

        /// <summary>
        /// Reads and records the initial full-page result.
        /// </summary>
        /// <returns>The rows to return from the data source's initial page.</returns>
        public GQIRow[] ReadInitial()
        {
            lock (_refreshGate)
            {
                lock (_scheduleGate)
                {
                    _dirty = false;
                }

                var rows = _readRows();
                _rows = IndexRows(rows);
                _initialRead = true;
                return rows;
            }
        }

        /// <summary>
        /// Starts DOM subscriptions for the supplied GQI updater.
        /// </summary>
        /// <param name="updater">The updater supplied to <see cref="IGQIUpdateable.OnStartUpdates"/>.</param>
        /// <remarks>Call this before the initial page is read when query updates are enabled.</remarks>
        /// <exception cref="ArgumentNullException">The updater is null.</exception>
        /// <exception cref="InvalidOperationException">Updates have already started.</exception>
        public void Start(IGQIUpdater updater)
        {
            if (updater == null)
            {
                throw new ArgumentNullException(nameof(updater));
            }

            lock (_refreshGate)
            {
                if (_updater != null)
                {
                    _initialRead = false;
                    throw new InvalidOperationException("Updates have already started.");
                }

                _updater = updater;
                lock (_scheduleGate)
                {
                    _timer = new Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);
                }

                _connection.OnNewMessage += OnNewMessage;
                try
                {
                    foreach (var subscription in _subscriptions)
                    {
                        _activeSets.Add(subscription.SetId);
                        _connection.AddSubscription(subscription.SetId, subscription.Filters);
                    }
                }
                catch (Exception exception)
                {
                    _logger.Error(exception, "Could not start DOM query subscriptions.");
                    Stop();
                    throw;
                }
            }
        }

        /// <summary>
        /// Stops updates and removes the DOM subscriptions.
        /// </summary>
        /// <remarks>
        /// Call this when updates stop and when the data source is destroyed.
        /// Repeated calls are safe; subscriptions whose cleanup failed are retried.
        /// </remarks>
        /// <exception cref="AggregateException">One or more subscriptions could not be removed.</exception>
        public void Stop()
        {
            lock (_refreshGate)
            {
                _updater = null;
                lock (_scheduleGate)
                {
                    _timer?.Dispose();
                    _timer = null;
                    _dirty = false;
                }

                _connection.OnNewMessage -= OnNewMessage;
                var errors = new List<Exception>();
                foreach (var setId in _activeSets.ToArray())
                {
                    try
                    {
                        _connection.ClearSubscriptions(setId);
                        _activeSets.Remove(setId);
                    }
                    catch (Exception exception)
                    {
                        _logger.Error(exception, "Could not remove DOM query subscription " + setId);
                        errors.Add(exception);
                    }
                }

                if (errors.Count > 0)
                {
                    throw new AggregateException("Could not remove all DOM query subscriptions.", errors);
                }
            }
        }

        internal void Refresh()
        {
            lock (_refreshGate)
            {
                if (_updater == null || !_initialRead)
                {
                    return;
                }

                lock (_scheduleGate)
                {
                    if (!_dirty)
                    {
                        return;
                    }

                    _dirty = false;
                }

                var next = IndexRows(_readRows());
                foreach (var key in _rows.Keys.Except(next.Keys).ToArray())
                {
                    _updater.RemoveRow(key);
                    _rows.Remove(key);
                }

                foreach (var row in next.Values)
                {
                    if (!_rows.TryGetValue(row.Key, out var previous))
                    {
                        _updater.AddRow(row);
                    }
                    else if (!SameCells(previous, row))
                    {
                        _updater.UpdateRow(row);
                    }

                    _rows[row.Key] = row;
                }
            }
        }

        private static Dictionary<string, GQIRow> IndexRows(GQIRow[] rows)
        {
            return rows.ToDictionary(row => row.Key, StringComparer.Ordinal);
        }

        private static bool SameCells(GQIRow previous, GQIRow current)
        {
            return previous.Cells.Length == current.Cells.Length &&
                previous.Cells.Zip(current.Cells, (left, right) =>
                    Equals(left.Value, right.Value) && string.Equals(left.DisplayValue, right.DisplayValue, StringComparison.Ordinal)).All(equal => equal);
        }

        private void OnNewMessage(object sender, NewMessageEventArgs args)
        {
            if (!_subscriptions.Any(subscription => args.FromSet(subscription.SetId)))
            {
                return;
            }

            if (args.Message is DomCrudEvent<DomInstance> || args.Message is DomInstanceStatusChangedEventMessage)
            {
                ScheduleRefresh(100);
            }
        }

        private void OnTimer(object state)
        {
            try
            {
                Refresh();
            }
            catch (Exception exception)
            {
                _logger.Error(exception, "Could not refresh DOM query rows. Retrying in one second.");
                ScheduleRefresh(1000);
            }
        }

        private void ScheduleRefresh(int delay)
        {
            lock (_scheduleGate)
            {
                if (_timer == null || _dirty)
                {
                    return;
                }

                _dirty = true;
                _timer.Change(delay, Timeout.Infinite);
            }
        }
    }
}
