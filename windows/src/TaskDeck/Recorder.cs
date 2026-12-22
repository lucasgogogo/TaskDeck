using System.Runtime.InteropServices;
using System.Text;

namespace TaskDeck;

// 录音（REQ-14~16），照苹果版 Recorder（main.swift 387~470）：
//   点一下开始录，再点一下停。程序打开后默认不录，必须有人点才开始。
//   每到整点换一个新文件：recordings\2026-11-22\14-00-00.wav（文件名是这一段开始的本机时间）。只存在本机，不上传。
//   麦克风断开（5 秒没有声音送来）就停下并说明，已录的部分保留，不自动重连。
// Windows 版用系统自带的 waveIn 录 16kHz 单声道 16 位 WAV（苹果版是 AAC m4a），后面转文字不用再转码。
// 边录边把文件头里的长度写对，程序被强行关掉时已录的部分也是完整能播放的 WAV。
sealed class Recorder : IDisposable
{
    public const int SampleRate = 16000;
    const int BufferMs = 500, BufferCount = 4;
    const int BufferBytes = SampleRate * 2 * BufferMs / 1000;

    // 放在 %LOCALAPPDATA%\TaskDeck\recordings（一小时约 110MB，不放会随漫游配置同步的 %APPDATA%）；测试时在临时数据文件夹里。
    public static string Folder => Paths.IsTestDir ? Path.Combine(Paths.SupportDir, "recordings") : Path.Combine(Paths.RealLocalDir, "recordings");

    public bool IsRecording { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public string? CurrentFile { get; private set; }
    public event Action<string?>? Changed;   // 状态变了；带文字是出了状况（比如麦克风断了）

    // 测试用：模拟麦克风不再送声音（TASKDECK_REC_SELFTEST=disconnect）。
    public bool SimulateStall;

    SynchronizationContext? ui;   // 开始录音时记下界面线程，出状况时回到界面线程处理
    IntPtr device;
    readonly IntPtr[] headers = new IntPtr[BufferCount];
    readonly IntPtr[] buffers = new IntPtr[BufferCount];
    AutoResetEvent? ready;
    Thread? worker;
    volatile bool stopping;
    FileStream? file;
    long dataBytes;
    DateTime nextHour;
    long lastDataTicks;
    readonly object fileLock = new();
    System.Windows.Forms.Timer? watchdog;

    // MARK: 麦克风列表

    public static List<string> Microphones()
    {
        var list = new List<string>();
        int count = (int)waveInGetNumDevs();
        for (int i = 0; i < count; i++)
            if (waveInGetDevCapsW((IntPtr)i, out var caps, Marshal.SizeOf<WAVEINCAPSW>()) == 0) list.Add(caps.szPname);
        return list;
    }

    // 按名字找麦克风的编号；没有指定或找不到就用系统默认（WAVE_MAPPER）。
    static IntPtr DeviceId(string? name, out bool found)
    {
        found = true;
        if (string.IsNullOrEmpty(name)) return WAVE_MAPPER;
        var list = Microphones();
        int index = list.IndexOf(name);
        if (index >= 0) return (IntPtr)index;
        found = false;
        return WAVE_MAPPER;
    }

    // MARK: 开始 / 停止

    // 返回 null 是开始了；否则是给人看的原因。notice 收“选的麦克风不在，改用系统默认”这类提醒。
    public string? Start(string? microphone, Action<string>? notice = null)
    {
        if (IsRecording) return null;
        ui = SynchronizationContext.Current;
        if (ui == null) return "录音只能从工卡界面开始。";   // 出状况时要回到界面线程处理
        // 窄条自检只喂合成声音，不打开任何音频设备。文件写入、停止和状态通知沿用正常流程。
        if (Environment.GetEnvironmentVariable("TASKDECK_COMPACT_SELFTEST") != null)
        {
            if (!Paths.IsTestDir) return "模拟音源只允许在临时数据目录使用。";
            OpenSegment(DateTime.Now);
            nextHour = DateTime.MaxValue; // 模拟源只测同一段是否连续，避免整点切段影响断言
            var tone = new byte[SampleRate * 2 / 10];
            for (int i = 0; i < tone.Length / 2; i++)
                BitConverter.TryWriteBytes(tone.AsSpan(i * 2), (short)(1000 * Math.Sin(2 * Math.PI * 440 * i / SampleRate)));
            IsRecording = true;
            StartedAt = DateTimeOffset.Now;
            watchdog = new System.Windows.Forms.Timer { Interval = 100 };
            watchdog.Tick += (_, _) => Write(tone);
            watchdog.Start();
            Changed?.Invoke(null);
            return null;
        }
        if (waveInGetNumDevs() == 0) return "这台电脑现在没有麦克风（蓝牙耳机没连上也算），没开始录。";
        var id = DeviceId(microphone, out bool found);
        if (!found) notice?.Invoke($"选的麦克风（{microphone}）现在不在，这次改用系统默认的麦克风录。");
        var format = new WAVEFORMATEX { wFormatTag = 1, nChannels = 1, nSamplesPerSec = SampleRate, wBitsPerSample = 16, nBlockAlign = 2, nAvgBytesPerSec = SampleRate * 2, cbSize = 0 };
        ready = new AutoResetEvent(false);
        int result = waveInOpen(out device, id, ref format, ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
        if (result != 0)
        {
            device = IntPtr.Zero;
            ready.Dispose(); ready = null;
            const string privacy = "如果是系统不许用麦克风，到“设置 → 隐私和安全性 → 麦克风”里打开“允许桌面应用访问麦克风”，再点一次。";
            return result == 4 /* MMSYSERR_ALLOCATED */ ? "麦克风正被别的程序占着，或者系统不许用，没开始录。" + privacy : $"麦克风没有响应，没开始录（错误 {result}）。" + privacy;
        }
        try { OpenSegment(DateTime.Now); }
        catch (Exception ex) { waveInClose(device); device = IntPtr.Zero; ready.Dispose(); ready = null; return "录音文件建不出来：" + ex.Message; }
        int hdrSize = Marshal.SizeOf<WAVEHDR>();
        for (int i = 0; i < BufferCount; i++)
        {
            buffers[i] = Marshal.AllocHGlobal(BufferBytes);
            headers[i] = Marshal.AllocHGlobal(hdrSize);
            Marshal.StructureToPtr(new WAVEHDR { lpData = buffers[i], dwBufferLength = BufferBytes }, headers[i], false);
            if (waveInPrepareHeader(device, headers[i], hdrSize) != 0 || waveInAddBuffer(device, headers[i], hdrSize) != 0) { Cleanup(); return "麦克风没有响应，没开始录。"; }
        }
        stopping = false;
        nextIndex = 0;
        Interlocked.Exchange(ref lastDataTicks, DateTime.UtcNow.Ticks);
        if (waveInStart(device) != 0) { Cleanup(); return "麦克风没有响应，没开始录。"; }
        IsRecording = true;
        StartedAt = DateTimeOffset.Now;
        worker = new Thread(Loop) { IsBackground = true, Name = "TaskDeck recorder" };
        worker.Start();
        // 看门狗：每 5 秒看一次，5 秒没有声音送来就当麦克风断了。电脑睡眠醒来时重新计时，不误报。
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
        watchdog = new System.Windows.Forms.Timer { Interval = 5000 };
        watchdog.Tick += (_, _) =>
        {
            if (IsRecording && DateTime.UtcNow.Ticks - Interlocked.Read(ref lastDataTicks) > TimeSpan.FromSeconds(5).Ticks)
                Finish("录音中断了：麦克风可能断开了（比如蓝牙耳机走远或关机）。已经录下的部分都保存了。");
        };
        watchdog.Start();
        Changed?.Invoke(null);
        return null;
    }

    void OnPower(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume) Interlocked.Exchange(ref lastDataTicks, DateTime.UtcNow.Ticks);
    }

    public void Stop() => Finish(null);

    void Finish(string? reason)
    {
        if (!IsRecording) return;
        IsRecording = false;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower;
        watchdog?.Stop(); watchdog?.Dispose(); watchdog = null;
        stopping = true;
        lock (deviceLock) { if (device != IntPtr.Zero) waveInReset(device); }   // 把没录满的缓冲还回来
        ready?.Set();
        // 等写文件的线程停下。它卡在磁盘上超过 10 秒时，不去动它还在用的内存（宁可漏一点内存，也不让程序崩）。
        bool joined = worker?.Join(10_000) ?? true;
        worker = null;
        if (joined) { Drain(); Cleanup(); }
        else { lock (deviceLock) { if (device != IntPtr.Zero) { waveInReset(device); waveInClose(device); device = IntPtr.Zero; } } CurrentFile = null; }
        StartedAt = null;
        Changed?.Invoke(reason);
    }

    void Cleanup()
    {
        int hdrSize = Marshal.SizeOf<WAVEHDR>();
        bool released = true;
        lock (deviceLock)
        {
            if (device != IntPtr.Zero)
            {
                waveInReset(device);   // 再收一次，确保没有缓冲还挂在设备上
                for (int i = 0; i < BufferCount; i++)
                    if (headers[i] != IntPtr.Zero && waveInUnprepareHeader(device, headers[i], hdrSize) != 0) released = false;
                if (waveInClose(device) != 0) released = false;
                device = IntPtr.Zero;
            }
        }
        // 设备没放手（驱动出错）时不释放缓冲，免得设备往已经释放的内存里写。
        if (released)
            for (int i = 0; i < BufferCount; i++)
            {
                if (headers[i] != IntPtr.Zero) { Marshal.FreeHGlobal(headers[i]); }
                if (buffers[i] != IntPtr.Zero) { Marshal.FreeHGlobal(buffers[i]); }
            }
        for (int i = 0; i < BufferCount; i++) { headers[i] = IntPtr.Zero; buffers[i] = IntPtr.Zero; }
        lock (fileLock) { file?.Dispose(); file = null; }
        CurrentFile = null;
        if (released) { ready?.Dispose(); }
        ready = null;
    }

    // MARK: 写文件

    void Loop()
    {
        try
        {
            while (!stopping)
            {
                ready?.WaitOne(250);
                if (stopping) break;
                Drain(requeue: true);
            }
        }
        catch (Exception ex) { if (!stopping) Post(() => Finish("录音出错停了：" + ex.Message + "。已经录下的部分都保存了。")); }
    }

    int nextIndex;   // 下一个该收的缓冲：麦克风按 0、1、2、3、0… 的顺序录满，按同样的顺序收，声音才不会错位
    readonly object deviceLock = new();

    // 收下录满的缓冲：从 nextIndex 开始按顺序收，碰到还没录满的就停；写进文件，再还给麦克风接着录。
    void Drain(bool requeue = false)
    {
        int hdrSize = Marshal.SizeOf<WAVEHDR>();
        for (int n = 0; n < BufferCount; n++)
        {
            int i = nextIndex;
            if (headers[i] == IntPtr.Zero) return;
            var h = Marshal.PtrToStructure<WAVEHDR>(headers[i]);
            if ((h.dwFlags & WHDR_DONE) == 0) return;
            nextIndex = (nextIndex + 1) % BufferCount;
            if (h.dwBytesRecorded > 0 && !SimulateStall)
            {
                Interlocked.Exchange(ref lastDataTicks, DateTime.UtcNow.Ticks);   // 先记“有声音来了”，写盘慢不算麦克风断
                var data = new byte[h.dwBytesRecorded];
                Marshal.Copy(h.lpData, data, 0, data.Length);
                Write(data);
            }
            lock (deviceLock)
            {
                if (requeue && !stopping && device != IntPtr.Zero)
                {
                    h.dwFlags &= ~WHDR_DONE; h.dwBytesRecorded = 0;
                    Marshal.StructureToPtr(h, headers[i], false);
                    int r = waveInAddBuffer(device, headers[i], hdrSize);
                    if (r != 0) { Post(() => Finish("录音中断了：麦克风可能断开了（比如蓝牙耳机走远或关机）。已经录下的部分都保存了。")); return; }
                }
            }
        }
    }
    void Write(byte[] data)
    {
        lock (fileLock)
        {
            // 到整点了：收好这一段，开下一段。
            if (DateTime.Now >= nextHour)
            {
                try { OpenSegment(DateTime.Now); }
                catch (Exception ex) { file = null; Post(() => Finish("录音文件建不出来：" + ex.Message + "。已经录下的部分都保存了。")); return; }
            }
            if (file == null) return;
            try
            {
                file.Write(data, 0, data.Length);
                dataBytes += data.Length;
                WriteSizes();
                file.Flush();
            }
            catch (Exception ex) { Post(() => Finish("录音出错停了：" + ex.Message + "。已经录下的部分都保存了。")); }
        }
    }

    void Post(Action action) { if (ui != null) ui.Post(_ => action(), null); else action(); }

    void OpenSegment(DateTime now)
    {
        lock (fileLock)
        {
            file?.Dispose();
            var dir = Path.Combine(Folder, now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, now.ToString("HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture) + ".wav");
            // 同一秒里停了又开会重名：后面加 -2、-3。
            for (int k = 2; File.Exists(path); k++) path = Path.Combine(dir, now.ToString("HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture) + "-" + k + ".wav");
            file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            dataBytes = 0;
            file.Write(Header(0));
            file.Flush();
            CurrentFile = path;
            nextHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0).AddHours(1);
            // 自检 TASKDECK_REC_SELFTEST=rollover：不等整点，每 2 秒换一个文件，测换文件这一步（自检只用麦克风几秒钟）。
            if (Environment.GetEnvironmentVariable("TASKDECK_REC_SELFTEST") == "rollover") nextHour = now.AddSeconds(2);
        }
    }

    // 文件头里的两个长度：每写一块就改一次，随时都是完整的 WAV。
    void WriteSizes()
    {
        var pos = file!.Position;
        file.Position = 4; file.Write(BitConverter.GetBytes((uint)(36 + dataBytes)));
        file.Position = 40; file.Write(BitConverter.GetBytes((uint)dataBytes));
        file.Position = pos;
    }

    public static byte[] Header(long dataLength)
    {
        var h = new byte[44];
        void Put(int at, string s) => Encoding.ASCII.GetBytes(s).CopyTo(h, at);
        void U32(int at, uint v) => BitConverter.GetBytes(v).CopyTo(h, at);
        void U16(int at, ushort v) => BitConverter.GetBytes(v).CopyTo(h, at);
        Put(0, "RIFF"); U32(4, (uint)(36 + dataLength)); Put(8, "WAVE");
        Put(12, "fmt "); U32(16, 16); U16(20, 1); U16(22, 1); U32(24, SampleRate); U32(28, SampleRate * 2); U16(32, 2); U16(34, 16);
        Put(36, "data"); U32(40, (uint)dataLength);
        return h;
    }

    public void Dispose() { if (IsRecording) Finish(null); }

    // MARK: Windows 录音接口

    static readonly IntPtr WAVE_MAPPER = new(-1);
    const int CALLBACK_EVENT = 0x50000;
    const int WHDR_DONE = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct WAVEFORMATEX { public ushort wFormatTag; public ushort nChannels; public int nSamplesPerSec; public int nAvgBytesPerSec; public ushort nBlockAlign; public ushort wBitsPerSample; public ushort cbSize; }

    [StructLayout(LayoutKind.Sequential)]
    struct WAVEHDR { public IntPtr lpData; public int dwBufferLength; public int dwBytesRecorded; public IntPtr dwUser; public int dwFlags; public int dwLoops; public IntPtr lpNext; public IntPtr reserved; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WAVEINCAPSW { public ushort wMid; public ushort wPid; public uint vDriverVersion; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname; public uint dwFormats; public ushort wChannels; public ushort wReserved1; }

    [DllImport("winmm.dll")] static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveInGetDevCapsW(IntPtr id, out WAVEINCAPSW caps, int size);
    [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr handle, IntPtr id, ref WAVEFORMATEX format, IntPtr callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveInStart(IntPtr handle);
    [DllImport("winmm.dll")] static extern int waveInReset(IntPtr handle);
    [DllImport("winmm.dll")] static extern int waveInClose(IntPtr handle);
}
