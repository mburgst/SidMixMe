using System.Collections.Concurrent;

namespace SidMixMe.Audio;

/// <summary>One writer (the device thread), observed by the UI. A new
/// configuration gets a fresh controller. Device history stays in the user
/// profile and the main and headphones maps are deliberately independent.</summary>
internal sealed class OutputBuffer
{
    private readonly ConcurrentDictionary<string, int>? _history;
    private readonly int _fallback;
    private IReadOnlyList<AudioEndpoint>? _devices;
    private string _endpoint;
    private int _strikes;
    private long _lastStrike, _stableFrom;
    private volatile int _target;

    internal string Device { get; }
    internal bool Automatic => _history != null;
    internal int Target => _target;

    internal OutputBuffer(string device, int milliseconds, ConcurrentDictionary<string, int>? history = null)
    {
        if (!Player.BufferSizes.Contains(milliseconds))
            throw new ArgumentOutOfRangeException(nameof(milliseconds));
        Device = _endpoint = device;
        _fallback = milliseconds;
        _history = history;
        _target = Recall(device);
    }

    private int Recall(string endpoint) =>
        endpoint.Length > 0 && _history != null && _history.TryGetValue(endpoint, out int ms) &&
        Player.BufferSizes.Contains(ms) ? ms : _fallback;

    internal void Follow(IReadOnlyList<AudioEndpoint>? devices, long now, bool starting)
    {
        if (!Automatic) return;
        if (Device.Length == 0 && devices != _devices)
        {
            _devices = devices;
            var endpoint = devices?.FirstOrDefault(d => d.IsDefault)?.Id ?? "";
            if (_endpoint != endpoint)
            {
                _endpoint = endpoint;
                _target = Recall(endpoint);
                starting = true;
            }
        }
        // Time spent paused or waiting for the output is not evidence that
        // a shorter lead will work.
        if (starting || !_initialised)
        {
            _initialised = true;
            _stableFrom = now;
            _strikes = 0;
        }
    }

    private bool _initialised;

    internal void Observe(int missed, bool low, long now)
    {
        if (_history == null) return;
        if (low || missed > 0) _stableFrom = now;
        if (missed > 0)
        {
            if (now - _lastStrike > 10_000) _strikes = 0;
            _lastStrike = now;
            _strikes += missed;
            if (_strikes < 2) return;
            _strikes = 0;
            Step(1);
        }
        else if (now - _stableFrom >= 120_000)
        {
            _stableFrom = now;
            Step(-1);
        }
    }

    private void Step(int direction)
    {
        // Only adjust the producer's high water mark. Never drop queued
        // samples, reopen the device or move the playback clock.
        for (int i = 0; i < Player.BufferSizes.Count; i++)
        {
            if (Player.BufferSizes[i] != _target) continue;
            int next = i + direction;
            if (next < 0 || next >= Player.BufferSizes.Count) return;
            _target = Player.BufferSizes[next];
            if (_endpoint.Length > 0) _history![_endpoint] = _target;
            break;
        }
    }
}
