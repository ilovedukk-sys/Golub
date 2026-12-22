using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL;
using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>
    /// Словарь «ключ — байты», который переживает перезапуск. Все значения лежат в памяти, а файл — журнал:
    /// изменения дописываются в конец одним блоком с контрольной суммой. Блок, недописанный из-за сбоя,
    /// при открытии отбрасывается целиком. Поэтому счётчик обновлений и сами сообщения не могут разойтись:
    /// они попадают в один блок.
    ///
    /// Все методы, кроме <see cref="OpenAsync"/> и <see cref="FlushAsync"/>, вызываются под общей блокировкой.
    /// Блокировку нельзя отпускать посреди изменения: запись забирает всё, что накопилось.
    /// </summary>
    internal sealed class Database
    {
        internal const string FileName = "cache";

        private const int Magic = 0x31424c47; // GLB1
        private const int HashSize = 8;
        private const int MinSizeToCompact = 1 << 20;

        private readonly object _sync;
        private readonly IStorage _storage;
        private readonly ICrypto _crypto;
        private readonly TimeSpan _delay;
        private readonly int _layer;
        private readonly Dictionary<DbKey, byte[]> _values = new Dictionary<DbKey, byte[]>();
        private readonly Dictionary<DbKey, byte[]> _changes = new Dictionary<DbKey, byte[]>(); // null — удалить
        private Task _writing = Task.FromResult(true);
        private bool _isFlushPlanned;
        private bool _mustRewrite;
        private long _liveSize;
        private long _fileSize;

        private Database(object sync, IStorage storage, ICrypto crypto, TimeSpan delay, int layer)
        {
            _sync = sync;
            _storage = storage;
            _crypto = crypto;
            _delay = delay;
            _layer = layer;
        }

        /// <summary>Не удалось записать. Данные остались в памяти, запись повторится.</summary>
        public event Action<Exception> WriteFailed;

        /// <param name="layer">
        /// Версия схемы. Объекты другой версии прочитать нельзя, поэтому после обновления приложения кэш
        /// собирается заново. Остаются только неотправленные сообщения: у них свой формат.
        /// </param>
        /// <param name="delay">Сколько ждать следующих изменений, чтобы записать их вместе.</param>
        public static async Task<Database> OpenAsync(object sync, IStorage storage, ICrypto crypto, TimeSpan delay, int layer = ApiSchema.Layer)
        {
            var database = new Database(sync, storage, crypto, delay, layer);
            var file = await storage.ReadAsync(FileName).ConfigureAwait(false);
            lock (sync)
                database.Load(file ?? new byte[0]);
            return database;
        }

        public byte[] Get(DbKey key)
        {
            byte[] value;
            _values.TryGetValue(key, out value);
            return value;
        }

        public void Put(DbKey key, byte[] value)
        {
            var old = Get(key);
            // Сервер часто присылает то же самое: одних и тех же людей с каждым сообщением.
            if (old != null && Bytes.AreEqual(old, value))
                return;
            Set(key, value);
            Change(key, value);
        }

        public void Put(DbKey key, TLObject value)
        {
            Put(key, value.ToBytes());
        }

        public void Remove(DbKey key)
        {
            if (Get(key) == null)
                return;
            Set(key, null);
            Change(key, null);
        }

        public List<KeyValuePair<DbKey, byte[]>> All(Table table)
        {
            return _values.Where(pair => pair.Key.Table == table).ToList();
        }

        public void Clear()
        {
            _values.Clear();
            _changes.Clear();
            _liveSize = 0;
            _mustRewrite = true;
            PlanFlush();
        }

        /// <summary>Записывает накопленные изменения сейчас и ждёт конца записи.</summary>
        public Task FlushAsync()
        {
            lock (_sync)
            {
                var writing = WriteAsync(_writing);
                _writing = writing.ContinueWith(_ => { }, TaskContinuationOptions.ExecuteSynchronously);
                return writing;
            }
        }

        private void Set(DbKey key, byte[] value)
        {
            var old = Get(key);
            if (old != null)
                _liveSize -= old.Length;
            if (value == null)
            {
                _values.Remove(key);
                return;
            }
            _values[key] = value;
            _liveSize += value.Length;
        }

        private void Change(DbKey key, byte[] value)
        {
            _changes[key] = value;
            PlanFlush();
        }

        private void PlanFlush()
        {
            PlanFlush(_delay);
        }

        private async void PlanFlush(TimeSpan delay)
        {
            if (_isFlushPlanned)
                return;
            _isFlushPlanned = true;
            await Task.Delay(delay).ConfigureAwait(false);
            lock (_sync)
                _isFlushPlanned = false;
            try
            {
                await FlushAsync().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                WriteFailed?.Invoke(e);
                lock (_sync)
                    PlanFlush(TimeSpan.FromTicks(_delay.Ticks * 10));
            }
        }

        private async Task WriteAsync(Task previous)
        {
            await previous.ConfigureAwait(false);
            byte[] data;
            bool isRewrite;
            lock (_sync)
            {
                isRewrite = _mustRewrite || _fileSize > MinSizeToCompact && _fileSize > _liveSize * 2;
                if (_changes.Count == 0 && !isRewrite)
                    return;
                data = isRewrite ? Bytes.Concat(Block(Header()), Block(Encode(_values))) : Block(Encode(_changes));
                _changes.Clear();
                _mustRewrite = false;
            }
            try
            {
                if (isRewrite)
                    await _storage.ReplaceAsync(FileName, data).ConfigureAwait(false);
                else
                    await _storage.AppendAsync(FileName, data).ConfigureAwait(false);
            }
            catch
            {
                // В файле мог остаться обрывок блока. Дописанное после него прочитать было бы нельзя.
                lock (_sync)
                    _mustRewrite = true;
                throw;
            }
            lock (_sync)
                _fileSize = isRewrite ? data.Length : _fileSize + data.Length;
        }

        private void Load(byte[] file)
        {
            var position = 0;
            var header = ReadBlock(file, ref position);
            if (header == null || header.ReadInt32() != Magic)
            {
                _mustRewrite = true;
                return;
            }
            var isSameLayer = header.ReadInt32() == _layer;
            TLReader block;
            while ((block = ReadBlock(file, ref position)) != null)
                foreach (var pair in Decode(block))
                    if (isSameLayer || pair.Key.Table == Table.Outgoing)
                        Set(pair.Key, pair.Value);
            _fileSize = position;
            _mustRewrite = !isSameLayer || position != file.Length;
        }

        private byte[] Header()
        {
            var w = new TLWriter();
            w.WriteInt32(Magic);
            w.WriteInt32(_layer);
            return w.ToArray();
        }

        private static byte[] Encode(Dictionary<DbKey, byte[]> values)
        {
            var w = new TLWriter(values.Sum(pair => 32 + (pair.Value?.Length ?? 0)));
            w.WriteInt32(values.Count);
            foreach (var pair in values)
            {
                w.WriteInt32((int)pair.Key.Table);
                w.WriteInt64(pair.Key.Id);
                w.WriteInt32(pair.Key.SubId);
                w.WriteBool(pair.Value != null);
                if (pair.Value != null)
                    w.WriteBytes(pair.Value, "value");
            }
            return w.ToArray();
        }

        private static IEnumerable<KeyValuePair<DbKey, byte[]>> Decode(TLReader r)
        {
            for (var count = r.ReadInt32(); count > 0; count--)
            {
                var key = new DbKey((Table)r.ReadInt32(), r.ReadInt64(), r.ReadInt32());
                yield return new KeyValuePair<DbKey, byte[]>(key, r.ReadBool() ? r.ReadBytes() : null);
            }
        }

        private byte[] Block(byte[] payload)
        {
            var block = new byte[4 + HashSize + payload.Length];
            Bytes.WriteInt32(block, 0, payload.Length);
            Buffer.BlockCopy(_crypto.Sha256(payload, 0, payload.Length), 0, block, 4, HashSize);
            Buffer.BlockCopy(payload, 0, block, 4 + HashSize, payload.Length);
            return block;
        }

        // null — конец файла или повреждённый блок.
        private TLReader ReadBlock(byte[] file, ref int position)
        {
            const int prefix = 4 + HashSize;
            if (file.Length - position < prefix)
                return null;
            var length = Bytes.ToInt32(file, position);
            if (length < 0 || length > file.Length - position - prefix)
                return null;
            var hash = Bytes.Slice(_crypto.Sha256(file, position + prefix, length), 0, HashSize);
            if (!Bytes.AreEqual(file, position + 4, hash))
                return null;
            var payload = new TLReader(file, position + prefix, length);
            position += prefix + length;
            return payload;
        }
    }
}
