using System.IO;
using System.IO.Pipes;
using System.Diagnostics;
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
    internal const int TrackCount = 3;
    internal readonly record struct Source(string Name, float Gain, int Track);
    private readonly HashSet<string> affectedApplications = new(StringComparer.OrdinalIgnoreCase);
    internal string? Warning => affectedApplications.Count == 0 ? null :
        $"Звук мог пропасть в части записи: {string.Join(", ", affectedApplications.Order())}.";
    private static readonly WaveFormat Format = new(SampleRate, 16, Channels);
    private readonly NamedPipeServerStream pipe;
    private readonly CancellationTokenSource stop = new();
    public string Path { get; }
    public Task Completion { get; }

    public ProcessRecordingAudio(Func<Dictionary<int, Source>> findProcesses)
    {
        string name = $"NekoHelper-Recording-{Guid.NewGuid():N}";
        Path = $@"\\.\pipe\{name}";
        pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Completion = Task.Run(() => CaptureAsync(findProcesses, stop.Token));
    }

    private async Task CaptureAsync(Func<Dictionary<int, Source>> findProcesses, CancellationToken token)
    {
        var inputs = new Dictionary<int, Input>();
        var pending = new Dictionary<int, Task<Input>>();
        var retryAfter = new Dictionary<int, long>();
        var desired = new Dictionary<int, Source>();
        Task<Dictionary<int, Source>>? scan = null;
        long nextScan = 0;
        try
        {
            await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
            var mixers = Enumerable.Range(0, TrackCount)
                .Select(_ => new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels))
                {
                    ReadFully = true
                }).ToArray();
            int samplesPerPacket = SampleRate * Channels / 50;
            var samples = new float[samplesPerPacket];
            var interleaved = new float[samplesPerPacket * TrackCount];
            var packet = new byte[interleaved.Length * sizeof(float)];
            var inputTracks = new Dictionary<int, int>();
            var failedInputs = new List<int>();
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                long now = Environment.TickCount64;
                if (scan is { IsCompleted: true })
                {
                    try { desired = await scan.ConfigureAwait(false); }
                    catch (Exception error) when (error is COMException or InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        Debug.WriteLine(error);
                    }
                    scan = null;
                    foreach (int id in inputs.Keys.Where(id => !desired.ContainsKey(id)).ToArray())
                        RemoveInput(id);
                    foreach (int id in retryAfter.Keys.Where(id => !desired.ContainsKey(id)).ToArray())
                        retryAfter.Remove(id);
                    foreach (int id in desired.Keys)
                        if (!inputs.ContainsKey(id) && !pending.ContainsKey(id) && retryAfter.GetValueOrDefault(id) <= now)
                            pending.Add(id, Task.Run(() => Input.OpenAsync(id, token), token));
                }
                if (scan is null && now >= nextScan)
                {
                    scan = Task.Run(findProcesses, token);
                    nextScan = now + 750;
                }

                foreach (var (id, opening) in pending.Where(entry => entry.Value.IsCompleted).ToArray())
                {
                    pending.Remove(id);
                    try
                    {
                        var input = await opening.ConfigureAwait(false);
                        if (desired.TryGetValue(id, out Source source))
                        {
                            input.Samples.Volume = source.Gain;
                            inputs.Add(id, input);
                            inputTracks.Add(id, source.Track);
                            mixers[source.Track].AddMixerInput(input.Samples);
                        }
                        else
                            input.Dispose();
                    }
                    catch (Exception error) when (error is COMException or TimeoutException)
                    {
                        Debug.WriteLine(error);
                        if (desired.TryGetValue(id, out Source source))
                            affectedApplications.Add(source.Name);
                        retryAfter[id] = now + 4000;
                    }
                }
                foreach (var (id, input) in inputs)
                {
                    try { input.Read(); }
                    catch (COMException error)
                    {
                        Debug.WriteLine(error);
                        if (desired.TryGetValue(id, out Source source))
                            affectedApplications.Add(source.Name);
                        failedInputs.Add(id);
                        retryAfter[id] = now + 4000;
                    }
                }
                foreach (int id in failedInputs)
                    RemoveInput(id);
                failedInputs.Clear();
                for (int track = 0; track < TrackCount; track++)
                {
                    mixers[track].Read(samples, 0, samples.Length);
                    for (int sample = 0; sample < samples.Length; sample += Channels)
                    {
                        int index = sample * TrackCount + track * Channels;
                        interleaved[index] = samples[sample];
                        interleaved[index + 1] = samples[sample + 1];
                    }
                }
                Buffer.BlockCopy(interleaved, 0, packet, 0, packet.Length);
                await pipe.WriteAsync(packet, token).ConfigureAwait(false);
            }

            void RemoveInput(int id)
            {
                var input = inputs[id];
                mixers[inputTracks[id]].RemoveMixerInput(input.Samples);
                inputTracks.Remove(id);
                inputs.Remove(id);
                input.Dispose();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (IOException) when (token.IsCancellationRequested || !pipe.IsConnected) { }
        finally
        {
            pipe.Dispose();
            foreach (var input in inputs.Values)
                input.Dispose();
            if (scan is not null)
            {
                try { await scan.ConfigureAwait(false); }
                catch (Exception error) { Debug.WriteLine(error); }
            }
            foreach (var opening in pending.Values)
            {
                try { (await opening.ConfigureAwait(false)).Dispose(); }
                catch (Exception error) { Debug.WriteLine(error); }
            }
        }
    }

    public void Stop() => stop.Cancel();
    public void Dispose() => stop.Dispose();

    private sealed class Input : IDisposable
    {
        private readonly AudioClient client;
        private byte[] packet = [];
        private AudioCaptureClient Capture => client.AudioCaptureClient;
        private readonly BufferedWaveProvider buffer = new(Format)
        {
            BufferDuration = TimeSpan.FromMilliseconds(250),
            DiscardOnBufferOverflow = true
        };
        public VolumeSampleProvider Samples { get; }

        private Input(AudioClient client)
        {
            this.client = client;
            Samples = new VolumeSampleProvider(buffer.ToSampleProvider());
        }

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
                    buffer.AddSamples(packet, 0, size);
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
