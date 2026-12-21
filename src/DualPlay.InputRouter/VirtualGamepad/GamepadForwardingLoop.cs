using System.Runtime.InteropServices;
using DualPlay.Core.Abstractions;
using DualPlay.Core.Models;

namespace DualPlay.InputRouter.VirtualGamepad;

/// <summary>
/// Loop dedicado de baixa latência (~1000Hz com timeBeginPeriod(1)) que encaminha estados do gamepad físico
/// para o virtual por mudança real de entrada, reseta estado neutro em falhas e aplica rumble sem bloquear.
/// </summary>
public sealed class GamepadForwardingLoop : IDisposable
{
    private readonly IPhysicalGamepadReader _reader;
    private readonly int _physicalUserIndex;
    private readonly Action<GamepadStateSnapshot> _submitState;
    private readonly TimeSpan _pollInterval;
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;
    private int _pendingRumble = -1;
    private int _rumbleWorkerRunning;
    private bool _disposed;

    public int PhysicalUserIndex => _physicalUserIndex;

    public GamepadForwardingLoop(
        IPhysicalGamepadReader reader,
        int physicalUserIndex,
        Action<GamepadStateSnapshot> submitState,
        TimeSpan? pollInterval = null)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _physicalUserIndex = physicalUserIndex;
        _submitState = submitState ?? throw new ArgumentNullException(nameof(submitState));
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(1);

        _thread = new Thread(RunLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.Highest,
            Name = $"DualPlay-GamepadLoop-{physicalUserIndex}"
        };
        _thread.Start();
    }

    public static bool HasInputChanged(GamepadStateSnapshot a, GamepadStateSnapshot b) =>
        a.Buttons != b.Buttons ||
        a.LeftTrigger != b.LeftTrigger ||
        a.RightTrigger != b.RightTrigger ||
        a.LeftThumbX != b.LeftThumbX ||
        a.LeftThumbY != b.LeftThumbY ||
        a.RightThumbX != b.RightThumbX ||
        a.RightThumbY != b.RightThumbY;

    public void ApplyRumble(GamepadRumbleState rumble)
    {
        if (_disposed)
        {
            return;
        }

        var packed = (rumble.LargeMotor << 8) | rumble.SmallMotor;
        Interlocked.Exchange(ref _pendingRumble, packed);

        if (Interlocked.CompareExchange(ref _rumbleWorkerRunning, 1, 0) == 0)
        {
            _ = Task.Run(FlushRumbleLoop);
        }
    }

    public void Stop()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();
        _thread.Join(TimeSpan.FromSeconds(1));

        var pending = Interlocked.Exchange(ref _pendingRumble, -1);
        if (pending >= 0)
        {
            _reader.SetVibration(_physicalUserIndex, new GamepadRumbleState((byte)(pending >> 8), (byte)(pending & 0xFF)));
        }

        _reader.SetVibration(_physicalUserIndex, new GamepadRumbleState(0, 0));
        _cts.Dispose();
    }

    private void FlushRumbleLoop()
    {
        try
        {
            while (!_disposed)
            {
                var packed = Interlocked.Exchange(ref _pendingRumble, -1);
                if (packed < 0)
                {
                    break;
                }

                _reader.SetVibration(
                    _physicalUserIndex,
                    new GamepadRumbleState((byte)(packed >> 8), (byte)(packed & 0xFF)));
            }
        }
        finally
        {
            Interlocked.Exchange(ref _rumbleWorkerRunning, 0);
            if (!_disposed && Volatile.Read(ref _pendingRumble) >= 0 &&
                Interlocked.CompareExchange(ref _rumbleWorkerRunning, 1, 0) == 0)
            {
                FlushRumbleLoop();
            }
        }
    }

    private void RunLoop()
    {
        var timerPeriodEnabled = false;
        try
        {
            timerPeriodEnabled = timeBeginPeriod(1) == 0;
        }
        catch (DllNotFoundException)
        {
            timerPeriodEnabled = false;
        }

        try
        {
            var hasSubmittedInitial = false;
            GamepadStateSnapshot lastState = default;
            var consecutiveReadFailures = 0;
            var token = _cts.Token;

            while (!token.IsCancellationRequested)
            {
                if (_reader.TryReadState(_physicalUserIndex, out var state))
                {
                    consecutiveReadFailures = 0;
                    if (!hasSubmittedInitial || HasInputChanged(lastState, state))
                    {
                        hasSubmittedInitial = true;
                        lastState = state;
                        _submitState(state);
                    }
                }
                else
                {
                    consecutiveReadFailures++;
                    if (consecutiveReadFailures == 5 &&
                        hasSubmittedInitial &&
                        HasInputChanged(lastState, default))
                    {
                        lastState = default;
                        _submitState(default);
                    }
                }

                if (_pollInterval > TimeSpan.Zero)
                {
                    Thread.Sleep(_pollInterval);
                }
            }
        }
        finally
        {
            if (timerPeriodEnabled)
            {
                try
                {
                    timeEndPeriod(1);
                }
                catch (DllNotFoundException)
                {
                    // Ignora se indisponível
                }
            }
        }
    }

    public void Dispose() => Stop();

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);
}
