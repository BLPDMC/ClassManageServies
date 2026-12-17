using System.IO.Pipes;
using System.Text.Json;

namespace ClassManageServies.Infrastructure;

/// <summary>
/// 单实例守卫：
/// - 首次启动：拿到 Mutex，启动命名管道服务端（静默驻留）。
/// - 重复启动：拿不到 Mutex，通过管道向已有实例发送 "OPEN" 指令，然后自身退出。
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Global\ClassManageServies_SingleInstance_v1";
    private const string MutexNameLocal = @"Local\ClassManageServies_SingleInstance_v1";
    private const string PipeName = "ClassManageServies_IPC_v1";

    private Mutex? _mutex;
    private bool _ownsMutex;
    private CancellationTokenSource? _pipeCts;

    public event Action? OpenRequested;

    /// <summary>
    /// 尝试获取单实例所有权。
    /// 返回 true 表示这是主实例（应继续启动服务）；false 表示已有实例（调用方应退出）。
    /// </summary>
    public bool TryAcquire()
    {
        try
        {
            _mutex = new Mutex(true, MutexName, out var createdNew);
            _ownsMutex = createdNew;
            return createdNew;
        }
        catch
        {
            // 权限受限时回退到当前会话作用域，保证单实例仍生效
            _mutex = new Mutex(true, MutexNameLocal, out var createdNew);
            _ownsMutex = createdNew;
            return createdNew;
        }
    }

    /// <summary>启动 IPC 服务端，监听来自新实例的"打开窗口"请求。</summary>
    public void StartIpcServer()
    {
        _pipeCts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!_pipeCts.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(_pipeCts.Token);
                    using var reader = new StreamReader(server);
                    var line = await reader.ReadLineAsync();
                    if (string.Equals(line, "OPEN", StringComparison.OrdinalIgnoreCase))
                        OpenRequested?.Invoke();
                }
                catch (OperationCanceledException) { break; }
                catch { /* 单次连接失败不影响整体 */ }
            }
        }, _pipeCts.Token);
    }

    /// <summary>通知已有实例打开主窗口。没有实例时返回 false。</summary>
    public static bool NotifyExistingToOpen()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client);
            writer.WriteLine("OPEN");
            writer.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _pipeCts?.Cancel();
        if (_ownsMutex) _mutex?.ReleaseMutex();
        _mutex?.Dispose();
    }
}
