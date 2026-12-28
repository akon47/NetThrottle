using System.Diagnostics;

namespace NetThrottle.Engine;

/// <summary>
/// Holds packets until they are due and hands them over on a single thread, in the order of
/// their due time and, for equal times, in the order they arrived. Sending each packet from
/// its own timer would shuffle them, which TCP takes for packet loss.
/// </summary>
internal sealed class DelayedSender<T> : IDisposable
{
    private readonly Action<T> _send;
    private readonly object _gate = new();
    private readonly PriorityQueue<T, (long Due, long Order)> _queue = new();
    private readonly Thread _thread;
    private long _order;
    private bool _closing;

    public DelayedSender(Action<T> send, string name)
    {
        _send = send;
        _thread = new Thread(Run) { IsBackground = true, Name = name, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Enqueue(T item, TimeSpan delay)
    {
        long due = Stopwatch.GetTimestamp() + (long)(delay.TotalSeconds * Stopwatch.Frequency);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            _queue.Enqueue(item, (due, _order++));
            // Only a packet that is due before all others changes how long the thread sleeps.
            if (_queue.TryPeek(out _, out var first) && first.Order == _order - 1)
                Monitor.Pulse(_gate);
        }
    }

    private void Run()
    {
        while (true)
        {
            T item;
            lock (_gate)
            {
                while (true)
                {
                    if (!_queue.TryPeek(out _, out var first))
                    {
                        if (_closing) return;
                        Monitor.Wait(_gate);
                        continue;
                    }

                    double wait = (first.Due - Stopwatch.GetTimestamp()) * 1000d / Stopwatch.Frequency;
                    if (wait <= 0 || _closing) break;
                    Monitor.Wait(_gate, (int)Math.Clamp(Math.Ceiling(wait), 1, int.MaxValue));
                }
                item = _queue.Dequeue();
            }
            _send(item);
        }
    }

    /// <summary>Sends everything that is still waiting, without its delay, and ends the thread.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_closing) return;
            _closing = true;
            Monitor.PulseAll(_gate);
        }
        _thread.Join(TimeSpan.FromSeconds(5));
    }
}
