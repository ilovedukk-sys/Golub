using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.Tls
{
    /// <summary>Свободные соединения. Они ждут следующего запроса к тому же серверу недолго: радио телефона тратит заряд.</summary>
    internal sealed class ConnectionPool : IDisposable
    {
        private const int MaxPerServer = 4;

        private readonly Dictionary<string, LinkedList<Entry>> _servers = new Dictionary<string, LinkedList<Entry>>();
        private readonly TimeSpan _time;
        private bool _isDisposed;

        public ConnectionPool(TimeSpan time)
        {
            _time = time;
        }

        /// <returns>Живое соединение или null.</returns>
        public HttpConnection Take(string server)
        {
            lock (_servers)
            {
                LinkedList<Entry> entries;
                while (_servers.TryGetValue(server, out entries))
                {
                    // Последнее освободившееся — самое надёжное.
                    var connection = entries.Last.Value.Connection;
                    Remove(server, entries, entries.Last);
                    if (connection.IsAlive)
                        return connection;
                    connection.Dispose();
                }
                return null;
            }
        }

        public void Return(string server, HttpConnection connection)
        {
            HttpConnection extra = null;
            LinkedListNode<Entry> node = null;
            lock (_servers)
            {
                if (_isDisposed || _time <= TimeSpan.Zero)
                    extra = connection;
                else
                {
                    connection.Listen();
                    LinkedList<Entry> entries;
                    if (!_servers.TryGetValue(server, out entries))
                        _servers.Add(server, entries = new LinkedList<Entry>());
                    node = entries.AddLast(new Entry { Connection = connection });
                    if (entries.Count > MaxPerServer)
                    {
                        extra = entries.First.Value.Connection;
                        Remove(server, entries, entries.First);
                    }
                }
            }
            extra?.Dispose();
            if (node != null)
                CloseLater(server, node);
        }

        private async void CloseLater(string server, LinkedListNode<Entry> node)
        {
            using (var stop = new CancellationTokenSource())
            {
                lock (_servers)
                {
                    if (node.List == null)
                        return; // его уже забрали
                    node.Value.Stop = stop;
                }
                try
                {
                    await Task.Delay(_time, stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                lock (_servers)
                {
                    if (node.List == null)
                        return;
                    node.Value.Stop = null;
                    Remove(server, node.List, node);
                }
            }
            node.Value.Connection.Dispose();
        }

        // Вызывается под блокировкой.
        private void Remove(string server, LinkedList<Entry> entries, LinkedListNode<Entry> node)
        {
            entries.Remove(node);
            if (entries.Count == 0)
                _servers.Remove(server);
            node.Value.Stop?.Cancel();
            node.Value.Stop = null;
        }

        public void Dispose()
        {
            var all = new List<HttpConnection>();
            lock (_servers)
            {
                _isDisposed = true;
                foreach (var entries in _servers.Values)
                    foreach (var entry in entries)
                    {
                        all.Add(entry.Connection);
                        entry.Stop?.Cancel();
                        entry.Stop = null;
                    }
                _servers.Clear();
            }
            foreach (var connection in all)
                connection.Dispose();
        }

        private sealed class Entry
        {
            public HttpConnection Connection;
            public CancellationTokenSource Stop;
        }
    }
}
