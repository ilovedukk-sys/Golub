using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Golub.App
{
    // Прямой доступ к микрофону и динамику (WASAPI). Готовые средства телефона держат в запасе секунды звука, а разговору
    // нужны десятки миллисекунд. Порядок методов в интерфейсах важен: по нему система находит их в таблице.

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        void Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, IntPtr format, IntPtr session);
        uint GetBufferSize();
        long GetStreamLatency();
        uint GetCurrentPadding();

        [PreserveSig]
        int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);

        IntPtr GetMixFormat();
        void GetDevicePeriod(out long normal, out long minimum);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr handle);

        [return: MarshalAs(UnmanagedType.IUnknown)]
        object GetService([In] ref Guid id);
    }

    /// <summary>То же и ещё три метода. Нужен один — SetClientProperties, а остальные перечислены, чтобы он оказался на своём месте.</summary>
    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient2
    {
        void Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, IntPtr format, IntPtr session);
        uint GetBufferSize();
        long GetStreamLatency();
        uint GetCurrentPadding();

        [PreserveSig]
        int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);

        IntPtr GetMixFormat();
        void GetDevicePeriod(out long normal, out long minimum);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr handle);

        [return: MarshalAs(UnmanagedType.IUnknown)]
        object GetService([In] ref Guid id);

        int IsOffloadCapable(int category);

        [PreserveSig]
        int SetClientProperties([In] ref AudioClientProperties properties);

        void GetBufferSizeLimits(IntPtr format, int isEventDriven, out long minimum, out long maximum);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AudioClientProperties
    {
        public uint Size;
        public int IsOffload;
        public int Category;
        public int Options;
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioRenderClient
    {
        IntPtr GetBuffer(uint frames);
        void ReleaseBuffer(uint frames, uint flags);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        void GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong position, out ulong time);
        void ReleaseBuffer(uint frames);
        uint GetNextPacketSize();
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(out int result, out IntPtr activated);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    /// <summary>Пометка для системы: ответ можно вернуть в любом потоке.</summary>
    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAgileObject
    {
    }

    internal static class Wasapi
    {
        public const int Shared = 0;
        public const uint SilentFlag = 2;
        private const int CommunicationsCategory = 3;

        /// <summary>Не запоминать громкость между запусками.</summary>
        private const uint NoPersist = 0x00080000;

        private const ushort FloatFormat = 3;
        private const ushort ExtensibleFormat = 0xFFFE;

        [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
        private static extern void ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string device, [In] ref Guid id, IntPtr parameters,
            IActivateAudioInterfaceCompletionHandler handler, out IntPtr operation);

        /// <summary>
        /// Просит у системы микрофон или динамик. Вызывать в потоке интерфейса: система может спросить разрешение.
        /// </summary>
        /// <param name="device">Из MediaDevice.GetDefaultAudio…Id.</param>
        /// <returns>
        /// Голый указатель: сам объект нужно создать и использовать в одном и том же фоновом потоке. Объект, созданный здесь,
        /// в другом потоке отвечал бы «такого интерфейса нет».
        /// </returns>
        public static async Task<IntPtr> RequestAsync(string device)
        {
            var handler = new CompletionHandler();
            var id = typeof(IAudioClient2).GetTypeInfoGuid();
            IntPtr operation;
            ActivateAudioInterfaceAsync(device, ref id, IntPtr.Zero, handler, out operation);
            if (operation != IntPtr.Zero)
                Marshal.Release(operation);
            return await handler.Task.ConfigureAwait(false);
        }

        /// <summary>Готовит микрофон или динамик к разговору. Вызывать в фоновом потоке, где они и будут работать.</summary>
        /// <param name="pointer">Из <see cref="RequestAsync"/>; освобождается здесь же.</param>
        /// <param name="milliseconds">Размер буфера.</param>
        public static AudioStream Open(IntPtr pointer, int milliseconds)
        {
            object source;
            try
            {
                source = Marshal.GetObjectForIUnknown(pointer);
            }
            finally
            {
                Marshal.Release(pointer);
            }
            var client = (IAudioClient)source;

            // Разговор, а не музыка: звук идёт в трубку, а телефон убирает эхо. В Windows 8.0 структура была короче на одно поле.
            // Если система этого не умеет, поговорить можно и так.
            var client2 = source as IAudioClient2;
            var properties = new AudioClientProperties { Size = 16, Category = CommunicationsCategory };
            if (client2 != null && client2.SetClientProperties(ref properties) < 0)
            {
                properties.Size = 12;
                client2.SetClientProperties(ref properties);
            }
            var format = client.GetMixFormat();
            try
            {
                client.Initialize(Shared, NoPersist, milliseconds * 10000L, 0, format, IntPtr.Zero);
                var tag = (ushort)Marshal.ReadInt16(format, 0);
                var bits = Marshal.ReadInt16(format, 14);
                // В расширенном виде настоящий формат лежит дальше, первым числом его длинного имени.
                var isFloat = tag == FloatFormat || tag == ExtensibleFormat && Marshal.ReadInt32(format, 24) == FloatFormat;
                if (!isFloat && bits != 16)
                    throw new NotSupportedException("Звук " + bits + " бит");
                return new AudioStream(client, Marshal.ReadInt32(format, 4), Marshal.ReadInt16(format, 2), isFloat);
            }
            finally
            {
                Marshal.FreeCoTaskMem(format);
            }
        }

        private static Guid GetTypeInfoGuid(this Type type)
        {
            return System.Reflection.IntrospectionExtensions.GetTypeInfo(type).GUID;
        }

        private sealed class CompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
        {
            private readonly TaskCompletionSource<IntPtr> _result = new TaskCompletionSource<IntPtr>();

            public Task<IntPtr> Task
            {
                get { return _result.Task; }
            }

            public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
            {
                try
                {
                    int code;
                    IntPtr activated;
                    operation.GetActivateResult(out code, out activated);
                    Marshal.ThrowExceptionForHR(code);
                    _result.TrySetResult(activated);
                }
                catch (Exception e)
                {
                    _result.TrySetException(e);
                }
            }
        }
    }

    /// <summary>Открытый микрофон или динамик, живёт в одном потоке. Переводит звук между одним каналом в 16 бит и тем, что понимает плата.</summary>
    internal sealed class AudioStream
    {
        private readonly int _channels;
        private readonly bool _isFloat;
        private short[] _shorts = new short[0];
        private float[] _floats = new float[0];

        public AudioStream(IAudioClient client, int rate, int channels, bool isFloat)
        {
            Client = client;
            Rate = rate;
            _channels = channels;
            _isFloat = isFloat;
        }

        public IAudioClient Client { get; }
        public int Rate { get; }

        public T GetService<T>()
        {
            var id = System.Reflection.IntrospectionExtensions.GetTypeInfo(typeof(T)).GUID;
            return (T)Client.GetService(ref id);
        }

        /// <summary>Отдаёт устройство системе, не дожидаясь сборки мусора: иначе микрофон ещё долго считался бы занятым.</summary>
        public void Close()
        {
            Marshal.ReleaseComObject(Client);
        }

        /// <summary>Берёт из буфера платы первый канал.</summary>
        public void Read(IntPtr from, short[] to, int frames)
        {
            var count = frames * _channels;
            Reserve(count);
            if (_isFloat)
                Marshal.Copy(from, _floats, 0, count);
            else
                Marshal.Copy(from, _shorts, 0, count);
            for (var i = 0; i < frames; i++)
                to[i] = _isFloat ? (short)(Math.Max(-1, Math.Min(1, _floats[i * _channels])) * short.MaxValue) : _shorts[i * _channels];
        }

        /// <summary>Кладёт звук во все каналы.</summary>
        public void Write(short[] from, IntPtr to, int frames)
        {
            var count = frames * _channels;
            Reserve(count);
            for (var i = 0; i < count; i++)
                if (_isFloat)
                    _floats[i] = from[i / _channels] / 32768f;
                else
                    _shorts[i] = from[i / _channels];
            if (_isFloat)
                Marshal.Copy(_floats, 0, to, count);
            else
                Marshal.Copy(_shorts, 0, to, count);
        }

        private void Reserve(int count)
        {
            if (_isFloat && _floats.Length < count)
                _floats = new float[count];
            else if (!_isFloat && _shorts.Length < count)
                _shorts = new short[count];
        }
    }
}
