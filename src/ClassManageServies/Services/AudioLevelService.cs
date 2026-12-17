using System.Runtime.InteropServices;
using NAudio.Wave;

namespace ClassManageServies.Services;

/// <summary>
/// 实时麦克风分贝监测（用于最大化预览窗口旁边的实时分贝显示）。
/// 使用 NAudio WaveInEvent 共享模式采集默认输入设备，计算 RMS 转 dBFS，
/// 仅在预览窗口打开期间运行，关闭即释放设备；设备不可用时不影响录制。
/// </summary>
public sealed class AudioLevelService : IDisposable
{
    private const double FloorDb = -90;
    private WaveInEvent? _wave;
    private double _currentDb = FloorDb;
    private double _peakDb = FloorDb;
    private string _status = "未启动";

    public double CurrentDb => Volatile.Read(ref _currentDb);
    public double PeakDb => Volatile.Read(ref _peakDb);
    public bool IsRunning => _wave is not null;
    public string Status => _status;

    public void ResetPeak() => Volatile.Write(ref _peakDb, FloorDb);

    public void Start()
    {
        if (_wave is not null) return;
        try
        {
            var wave = new WaveInEvent
            {
                DeviceNumber = 0,
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 100,
                NumberOfBuffers = 2
            };
            wave.DataAvailable += OnData;
            wave.RecordingStopped += (_, _) => { /* 设备断开等，状态由采集异常兜底 */ };
            wave.StartRecording();
            _wave = wave;
            _status = "正常";
        }
        catch (Exception ex)
        {
            SafeDispose();
            _status = "不可用：" + ex.Message;
        }
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        try
        {
            var bytes = e.BytesRecorded;
            if (bytes < 2) return;
            var samples = MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, bytes - (bytes % 2)));
            if (samples.Length == 0) return;
            double sum = 0;
            for (var i = 0; i < samples.Length; i++)
            {
                double s = samples[i];
                sum += s * s;
            }
            var rms = Math.Sqrt(sum / samples.Length);
            var db = rms <= 0.5 ? FloorDb : 20 * Math.Log10(rms / 32768.0);
            if (db < FloorDb) db = FloorDb;
            if (db > 0) db = 0;
            Volatile.Write(ref _currentDb, db);

            // 峰值缓慢回落，便于观察瞬间峰值
            var prevPeak = Volatile.Read(ref _peakDb);
            var decayed = prevPeak - 0.4;
            Volatile.Write(ref _peakDb, Math.Max(db, Math.Max(decayed, FloorDb)));
        }
        catch { /* 单帧计算失败忽略 */ }
    }

    private void SafeDispose()
    {
        var wave = _wave;
        _wave = null;
        if (wave is null) return;
        try { wave.DataAvailable -= OnData; } catch { }
        try { wave.StopRecording(); } catch { }
        try { wave.Dispose(); } catch { }
        Volatile.Write(ref _currentDb, FloorDb);
    }

    public void Dispose()
    {
        SafeDispose();
        _status = "未启动";
    }
}
