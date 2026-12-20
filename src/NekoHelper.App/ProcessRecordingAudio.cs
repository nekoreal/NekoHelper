using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace NekoHelper.App;

internal sealed class ProcessRecordingAudio : IDisposable
{
    internal const int SampleRate = 44100;
    internal const int Channels = 2;
    private static readonly WaveFormat Format = new(SampleRate, 16, Channels);
    private readonly NamedPipeServerStream pipe;
    private readonly CancellationTokenSource stop = new();
    public string Path { get; }
    public Task Completion { get; }

    public ProcessRecordingAudio(int[] processIds)
    {
        string name = $"NekoHelper-Recording-{Guid.NewGuid():N}";
        Path = $@"\\.\pipe\{name}";
        pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Completion = Task.Run(() => CaptureAsync(processIds, stop.Token));
    }

    private async Task CaptureAsync(int[] processIds, CancellationToken token)
    {
        var inputs = new List<Input>();
        try
        {
            await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
            foreach (int processId in processIds)
                inputs.Add(await Input.OpenAsync(processId, token).ConfigureAwait(false));

            var mixer = new MixingSampleProvider(inputs.Select(input => input.Buffer.ToSampleProvider()))
                { ReadFully = true };
            var output = new SampleToWaveProvider16(mixer);
            byte[] packet = new byte[Format.AverageBytesPerSecond / 50];
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                foreach (var input in inputs)
                    input.Read();
                output.Read(packet, 0, packet.Length);
                await pipe.WriteAsync(packet, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (IOException) when (token.IsCancellationRequested || !pipe.IsConnected) { }
        finally
        {
            foreach (var input in inputs)
                input.Dispose();
            pipe.Dispose();
        }
    }

    public void Stop() => stop.Cancel();
    public void Dispose() => stop.Dispose();

    private sealed class Input(AudioClient client) : IDisposable
    {
        private byte[] packet = [];
        private AudioCaptureClient Capture => client.AudioCaptureClient;
        public BufferedWaveProvider Buffer { get; } = new(Format)
        {
            BufferDuration = TimeSpan.FromMilliseconds(250),
            DiscardOnBufferOverflow = true
        };

        public static async Task<Input> OpenAsync(int processId, CancellationToken token)
        {
            var handler = new Activation();
            Guid iid = typeof(IAudioClient).GUID;
            nint parameters = Marshal.AllocHGlobal(12);
            try
            {
                Marshal.WriteInt32(parameters, 0, 1); // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
                Marshal.WriteInt32(parameters, 4, processId);
                Marshal.WriteInt32(parameters, 8, 0); // Include the target process tree
                var value = new BlobVariant { Type = 65, Size = 12, Data = parameters }; // VT_BLOB
                Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", in iid, in value,
                    handler, out var operation));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
                AudioClient client;
                try { client = new AudioClient(await handler.Result.Task.WaitAsync(cancellation.Token).ConfigureAwait(false)); }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    throw new TimeoutException("Windows не запустила захват звука приложения.");
                }
                finally { GC.KeepAlive(operation); }
                try
                {
                    client.Initialize(AudioClientShareMode.Shared,
                        AudioClientStreamFlags.Loopback | AudioClientStreamFlags.AutoConvertPcm, 0, 0, Format, Guid.Empty);
                    client.Start();
                    return new Input(client);
                }
                catch
                {
                    client.Dispose();
                    throw;
                }
            }
            finally { Marshal.FreeHGlobal(parameters); }
        }

        public void Read()
        {
            var capture = Capture;
            while (capture.GetNextPacketSize() > 0)
            {
                nint data = capture.GetBuffer(out int frames, out var flags);
                try
                {
                    int size = frames * Format.BlockAlign;
                    if (packet.Length < size)
                        packet = new byte[size];
                    if ((flags & AudioClientBufferFlags.Silent) != 0)
                        Array.Clear(packet, 0, size);
                    else
                        Marshal.Copy(data, packet, 0, size);
                    Buffer.AddSamples(packet, 0, size);
                }
                finally { capture.ReleaseBuffer(frames); }
            }
        }

        public void Dispose() => client.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlobVariant
    {
        public ushort Type;
        private ushort reserved1, reserved2, reserved3;
        public int Size;
        public nint Data;
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivationOperation
    {
        void GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object audioClient);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivation
    {
        void ActivateCompleted(IActivationOperation operation);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Activation : IActivation
    {
        public readonly TaskCompletionSource<IAudioClient> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ActivateCompleted(IActivationOperation operation)
        {
            try
            {
                operation.GetActivateResult(out int result, out object client);
                Marshal.ThrowExceptionForHR(result);
                Result.TrySetResult((IAudioClient)client);
            }
            catch (Exception error) { Result.TrySetException(error); }
        }
    }

    [DllImport("Mmdevapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync(string path, in Guid iid, in BlobVariant parameters,
        IActivation callback, out IActivationOperation operation);
}
