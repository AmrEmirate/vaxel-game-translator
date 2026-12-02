using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using GameTranslator.Core.Models;

namespace GameTranslator.App.Services;

public sealed class ProcessWatcherService : IDisposable
{
    private readonly DispatcherTimer _timer;
    private IReadOnlyList<GameProfile> _profiles = Array.Empty<GameProfile>();
    private string? _activeGameId;

    public event Action<GameProfile>? GameDetected;
    public event Action<string>? GameExited;

    public ProcessWatcherService(TimeSpan? interval = null)
    {
        _timer = new DispatcherTimer
        {
            Interval = interval ?? TimeSpan.FromSeconds(2)
        };
        _timer.Tick += OnTick;
    }

    public void SetProfiles(IEnumerable<GameProfile> profiles)
    {
        _profiles = profiles.ToList();
    }

    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();

    private void OnTick(object? sender, EventArgs e)
    {
        if (_profiles.Count == 0) return;

        HashSet<string> runningNames;
        try
        {
            runningNames = Process.GetProcesses()
                .Select(p =>
                {
                    try { return p.ProcessName; }
                    catch { return string.Empty; }
                })
                .Where(n => !string.IsNullOrEmpty(n))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return;
        }

        GameProfile? matched = null;
        foreach (var profile in _profiles)
        {
            var targetName = Path.GetFileNameWithoutExtension(profile.ProcessName);
            if (!string.IsNullOrWhiteSpace(targetName) && runningNames.Contains(targetName))
            {
                matched = profile;
                break;
            }
        }

        if (matched is not null)
        {
            if (_activeGameId != matched.GameId)
            {
                _activeGameId = matched.GameId;
                GameDetected?.Invoke(matched);
            }
        }
        else if (_activeGameId is not null)
        {
            var old = _activeGameId;
            _activeGameId = null;
            GameExited?.Invoke(old);
        }
    }

    public void Dispose() => _timer.Stop();
}
