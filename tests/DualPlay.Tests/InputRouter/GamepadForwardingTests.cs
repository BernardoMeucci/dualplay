using DualPlay.Core.Models;
using DualPlay.InputRouter.VirtualGamepad;
using DualPlay.Tests.Fakes;
using Nefarius.ViGEm.Client.Targets.DualShock4;
using Xunit;

namespace DualPlay.Tests.InputRouter;

public sealed class GamepadForwardingTests
{
    [Fact]
    public void MapDPadToDualShock4_MapsAllEightDirectionsAndNeutral()
    {
        Assert.Equal(DualShock4DPadDirection.None, GamepadStateMapper.MapDPadToDualShock4(0x0000));
        Assert.Equal(DualShock4DPadDirection.North, GamepadStateMapper.MapDPadToDualShock4(0x0001));
        Assert.Equal(DualShock4DPadDirection.South, GamepadStateMapper.MapDPadToDualShock4(0x0002));
        Assert.Equal(DualShock4DPadDirection.West, GamepadStateMapper.MapDPadToDualShock4(0x0004));
        Assert.Equal(DualShock4DPadDirection.East, GamepadStateMapper.MapDPadToDualShock4(0x0008));
        Assert.Equal(DualShock4DPadDirection.Northeast, GamepadStateMapper.MapDPadToDualShock4(0x0001 | 0x0008));
        Assert.Equal(DualShock4DPadDirection.Northwest, GamepadStateMapper.MapDPadToDualShock4(0x0001 | 0x0004));
        Assert.Equal(DualShock4DPadDirection.Southeast, GamepadStateMapper.MapDPadToDualShock4(0x0002 | 0x0008));
        Assert.Equal(DualShock4DPadDirection.Southwest, GamepadStateMapper.MapDPadToDualShock4(0x0002 | 0x0004));
    }

    [Fact]
    public void ShortAxisToByte_ScalesAndInvertsCorrectly()
    {
        Assert.Equal((byte)0, GamepadStateMapper.ShortAxisToByte(short.MinValue, invert: false));
        Assert.Equal((byte)127, GamepadStateMapper.ShortAxisToByte(0, invert: false));
        Assert.Equal((byte)255, GamepadStateMapper.ShortAxisToByte(short.MaxValue, invert: false));

        Assert.Equal((byte)255, GamepadStateMapper.ShortAxisToByte(short.MinValue, invert: true));
        Assert.Equal((byte)0, GamepadStateMapper.ShortAxisToByte(short.MaxValue, invert: true));
    }

    [Fact]
    public void HasInputChanged_DetectsButtonAndDpadChanges_EvenWithSamePacketNumber()
    {
        var s1 = new GamepadStateSnapshot(42, 0x0000, 0, 0, 0, 0, 0, 0);
        var s2 = new GamepadStateSnapshot(42, 0x2000, 0, 0, 0, 0, 0, 0);
        var s3 = new GamepadStateSnapshot(99, 0x0000, 0, 0, 0, 0, 0, 0);

        Assert.True(GamepadForwardingLoop.HasInputChanged(s1, s2));
        Assert.False(GamepadForwardingLoop.HasInputChanged(s1, s3));
    }

    [Fact]
    public void GamepadForwardingLoop_ForwardsPacketChanges_AndZeroesRumbleOnDispose()
    {
        var reader = new FakePhysicalGamepadReader
        {
            CurrentState = new GamepadStateSnapshot(1, 0x1000, 128, 0, 1000, -1000, 0, 0)
        };

        var submitted = new List<GamepadStateSnapshot>();
        var submittedGate = new ManualResetEventSlim(false);

        using (var loop = new GamepadForwardingLoop(
            reader,
            0,
            s =>
            {
                submitted.Add(s);
                if (submitted.Count >= 2)
                {
                    submittedGate.Set();
                }
            },
            TimeSpan.FromMilliseconds(1)))
        {
            Thread.Sleep(25);
            reader.CurrentState = new GamepadStateSnapshot(2, 0x2000, 0, 255, 0, 0, 500, 500);
            Assert.True(submittedGate.Wait(TimeSpan.FromSeconds(2)));

            loop.ApplyRumble(new GamepadRumbleState(200, 100));
            Thread.Sleep(15);
        }

        Assert.True(submitted.Count >= 2);
        Assert.Equal(1u, submitted[0].PacketNumber);
        Assert.Equal(2u, submitted[^1].PacketNumber);

        Assert.Contains(reader.VibrationCalls, c => c.Rumble == new GamepadRumbleState(200, 100));
        Assert.Equal(new GamepadRumbleState(0, 0), reader.VibrationCalls[^1].Rumble);
    }

    [Fact]
    public void GamepadForwardingLoop_ForwardsButtonChange_WhenPacketNumberDoesNotIncrement()
    {
        var reader = new FakePhysicalGamepadReader
        {
            CurrentState = new GamepadStateSnapshot(10, 0x0000, 0, 0, 0, 0, 0, 0)
        };

        var submitted = new List<GamepadStateSnapshot>();
        var pressedGate = new ManualResetEventSlim(false);
        var releasedGate = new ManualResetEventSlim(false);

        using (var loop = new GamepadForwardingLoop(
            reader,
            0,
            s =>
            {
                lock (submitted)
                {
                    submitted.Add(s);
                    if (s.Buttons == 0x2000) pressedGate.Set();
                    if (submitted.Count >= 3 && s.Buttons == 0x0000) releasedGate.Set();
                }
            },
            TimeSpan.FromMilliseconds(1)))
        {
            Thread.Sleep(15);
            reader.CurrentState = new GamepadStateSnapshot(10, 0x2000, 0, 0, 0, 0, 0, 0);
            Assert.True(pressedGate.Wait(TimeSpan.FromSeconds(2)));

            reader.CurrentState = new GamepadStateSnapshot(10, 0x0000, 0, 0, 0, 0, 0, 0);
            Assert.True(releasedGate.Wait(TimeSpan.FromSeconds(2)));
        }

        Assert.Contains(submitted, s => s.Buttons == 0x2000);
        Assert.Equal((ushort)0x0000, submitted[^1].Buttons);
    }

    [Fact]
    public void GamepadForwardingLoop_ResetsToNeutral_WhenPhysicalControllerDropsOut()
    {
        var reader = new FakePhysicalGamepadReader
        {
            CurrentState = new GamepadStateSnapshot(1, 0x0004, 0, 0, 0, 0, 0, 0)
        };

        var submitted = new List<GamepadStateSnapshot>();
        var neutralResetGate = new ManualResetEventSlim(false);

        using (var loop = new GamepadForwardingLoop(
            reader,
            0,
            s =>
            {
                lock (submitted)
                {
                    submitted.Add(s);
                    if (submitted.Count >= 2 && s.Buttons == 0)
                    {
                        neutralResetGate.Set();
                    }
                }
            },
            TimeSpan.FromMilliseconds(1)))
        {
            Thread.Sleep(20);
            reader.ConnectedIndices.Clear();
            Assert.True(neutralResetGate.Wait(TimeSpan.FromSeconds(2)));
        }

        Assert.Equal((ushort)0x0004, submitted[0].Buttons);
        Assert.Equal((ushort)0x0000, submitted[^1].Buttons);
    }
}
