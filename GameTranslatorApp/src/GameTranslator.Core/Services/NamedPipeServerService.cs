using System.IO.Pipes;
using System.Text;

namespace GameTranslator.Core.Services;

public sealed class NamedPipeServerService : IDisposable
{
    public const string DefaultPipeName = "GameTranslatorPipe";

    private readonly TranslationDatabaseService _db;
    private readonly string _pipeName;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;

    public event Action<TranslationLookupResult>? SubtitleTranslated;
    public event Action<string>? StatusChanged;

    public bool IsRunning { get; private set; }

    public NamedPipeServerService(TranslationDatabaseService db, string pipeName = DefaultPipeName)
    {
        _db = db;
        _pipeName = pipeName;
    }

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        IsRunning = true;
        StatusChanged?.Invoke($"Named Pipe listening on \\\\.\\pipe\\{_pipeName}");
        _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (!IsRunning) return;
        IsRunning = false;
        _cts?.Cancel();
        if (_listenTask is not null)
        {
            try { await _listenTask; } catch (OperationCanceledException) { }
        }
        _cts?.Dispose();
        _cts = null;
        StatusChanged?.Invoke("Named Pipe stopped");
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipeServer = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await pipeServer.WaitForConnectionAsync(ct);
                StatusChanged?.Invoke("Game hook connected via Named Pipe");

                using var reader = new StreamReader(pipeServer, Encoding.UTF8);
                while (!ct.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(ct);
                    if (line is null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var result = _db.Translate(line);
                    SubtitleTranslated?.Invoke(result);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke($"Pipe error: {ex.Message}");
                await Task.Delay(500, ct);
            }
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
