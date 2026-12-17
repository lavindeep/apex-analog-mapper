using ApexMapper.Core.Keys;
using ApexMapper.Windows.Input;
using Xunit;

namespace ApexMapper.Windows.Tests.Input;

/// <summary>Every rule of the design's blocking section, B1 to B7 in the requirements.</summary>
public class HookPolicyTests
{
    private const int W = 0x11;
    private const int S = 0x1F;
    private const int Q = 0x10;
    private const int LeftCtrl = 0x1D;
    private const int RightCtrl = 256 + 0x1D;
    private const int LeftAlt = 0x38;
    private const int RightAlt = 256 + 0x38;
    private const int LeftWin = 256 + 0x5B;
    private const int RightWin = 256 + 0x5C;
    private const int F12 = 0x58;

    private static HookPolicy Policy()
    {
        var policy = new HookPolicy();
        policy.SetMapped([new ScanCode(W), new ScanCode(S)]);
        return policy;
    }

    [Fact]
    public void B1_a_mapped_key_is_swallowed_only_while_the_game_is_foreground()
    {
        var policy = Policy();

        Assert.True(policy.Decide(W, true, false, true));
        Assert.True(policy.Decide(W, false, false, true));
        Assert.False(policy.Decide(W, true, false, false));
        Assert.False(policy.Decide(W, false, false, false));
        Assert.Equal(2, policy.SwallowedCount);
    }

    [Fact]
    public void An_unmapped_key_is_never_swallowed()
    {
        var policy = Policy();

        Assert.False(policy.Decide(Q, true, false, true));
        Assert.False(policy.Decide(Q, true, false, true), "nor its auto-repeat while the game has focus");
        Assert.False(policy.Decide(Q, false, false, true));
    }

    [Fact]
    public void B2_injected_events_pass_unless_test_mode_is_on()
    {
        var policy = Policy();

        Assert.False(policy.Decide(W, true, true, true));
        Assert.False(policy.Decide(W, false, true, true));
        Assert.False(policy.IsSwallowedDown(W));

        policy.SwallowInjected = true;
        Assert.True(policy.Decide(W, true, true, true));
        Assert.True(policy.Decide(W, false, true, true));
    }

    [Fact]
    public void B3_a_key_up_is_swallowed_only_if_its_down_was()
    {
        var policy = Policy();

        Assert.False(policy.Decide(W, true, false, false));
        Assert.False(policy.Decide(W, false, false, true));

        Assert.True(policy.Decide(W, true, false, true));
        Assert.True(policy.Decide(W, false, false, true));
    }

    [Fact]
    public void Auto_repeat_follows_the_first_down()
    {
        var policy = Policy();

        Assert.True(policy.Decide(W, true, false, true));
        Assert.True(policy.Decide(W, true, false, true));
        Assert.False(policy.Decide(W, true, false, false));
        Assert.False(policy.IsSwallowedDown(W));
        Assert.False(policy.Decide(W, false, false, true));
        Assert.Equal(2, policy.SwallowedCount);

        // Pressed on the desktop, still repeating when the game takes focus: the repeats
        // are swallowed so the game never sees a key it did not get the down of.
        Assert.False(policy.Decide(S, true, false, false));
        Assert.True(policy.Decide(S, true, false, true));
        Assert.False(policy.Decide(S, false, false, true));
    }

    [Fact]
    public void B4_a_key_down_at_install_passes_until_released()
    {
        var policy = Policy();
        policy.MarkDown(W);

        // Its repeats are swallowed while the game has focus and pass while it has not;
        // its key-up passes to wherever the down went.
        Assert.True(policy.Decide(W, true, false, true));
        Assert.False(policy.Decide(W, true, false, false));
        Assert.False(policy.Decide(W, false, false, true));
        Assert.True(policy.Decide(W, true, false, true));
    }

    [Fact]
    public void B5_a_modifier_chord_passes_through_and_releases_held_mapped_keys()
    {
        var policy = Policy();
        Assert.True(policy.Decide(W, true, false, true));

        Assert.False(policy.Decide(LeftAlt, true, false, true));
        Assert.True(policy.AltDown);
        Assert.False(policy.IsSwallowedDown(W));
        Assert.False(policy.Decide(W, false, false, true));

        Assert.False(policy.Decide(S, true, false, true));
        Assert.False(policy.Decide(S, false, false, true));

        Assert.False(policy.Decide(LeftAlt, false, false, true));
        Assert.False(policy.AltDown);
        Assert.True(policy.Decide(S, true, false, true));
    }

    [Theory]
    [InlineData(LeftCtrl)]
    [InlineData(RightCtrl)]
    [InlineData(LeftAlt)]
    [InlineData(RightAlt)]
    [InlineData(LeftWin)]
    [InlineData(RightWin)]
    public void Every_reserved_modifier_counts(int modifier)
    {
        var policy = Policy();

        Assert.False(policy.Decide(modifier, true, false, true));
        Assert.False(policy.Decide(W, true, false, true));
        Assert.False(policy.Decide(modifier, false, false, true));
        Assert.False(policy.Decide(W, false, false, true));
        Assert.True(policy.Decide(W, true, false, true));
    }

    [Fact]
    public void B7_foreground_loss_hands_held_keys_back_without_injecting()
    {
        var policy = Policy();
        Assert.True(policy.Decide(W, true, false, true));

        policy.ForegroundLost();

        Assert.False(policy.IsSwallowedDown(W));
        Assert.False(policy.Decide(W, true, false, false));
        Assert.False(policy.Decide(W, false, false, false));
    }

    [Fact]
    public void A_key_up_after_the_flag_dropped_passes_even_before_the_tracker_edge()
    {
        var policy = Policy();
        Assert.True(policy.Decide(W, true, false, true));

        Assert.False(policy.Decide(W, false, false, false));
        Assert.True(policy.Decide(W, true, false, true));
    }

    [Fact]
    public void The_stop_chord_is_ctrl_alt_f12_from_observed_modifiers()
    {
        var policy = Policy();

        Assert.False(policy.IsStopChord(F12, true, false));
        policy.Decide(LeftCtrl, true, false, true);
        Assert.False(policy.IsStopChord(F12, true, false));
        policy.Decide(LeftAlt, true, false, true);
        Assert.True(policy.IsStopChord(F12, true, false));
        Assert.False(policy.IsStopChord(F12, true, false));
        Assert.True(policy.Decide(F12, false, false, true));
        Assert.True(policy.IsStopChord(F12, true, false));
        Assert.False(policy.IsStopChord(W, true, false));
    }

    [Theory]
    [InlineData(LeftAlt, -1)]
    [InlineData(LeftCtrl, -1)]
    [InlineData(LeftWin, F12)]
    [InlineData(LeftWin, LeftAlt)]
    [InlineData(LeftCtrl, RightAlt)]
    public void Only_ctrl_with_left_alt_makes_f12_the_stop_chord(int first, int second)
    {
        var policy = Policy();
        policy.Decide(first, true, false, true);
        if (second >= 0)
        {
            policy.Decide(second, true, false, true);
        }

        Assert.False(policy.IsStopChord(F12, true, false));
        Assert.False(policy.Decide(F12, true, false, true));
    }

    [Fact]
    public void An_injected_f12_is_not_the_stop_chord_outside_test_mode()
    {
        var policy = Policy();
        policy.Decide(LeftCtrl, true, false, true);
        policy.Decide(LeftAlt, true, false, true);

        Assert.False(policy.IsStopChord(F12, true, true));
        policy.SwallowInjected = true;
        Assert.True(policy.IsStopChord(F12, true, true));
    }

    [Fact]
    public void Synced_modifiers_replace_the_observed_ones()
    {
        var policy = Policy();
        policy.Decide(LeftCtrl, true, false, true);

        policy.SyncModifiers(HookPolicy.LeftAltBit | HookPolicy.RightWinBit);

        Assert.False(policy.CtrlDown);
        Assert.True(policy.AltDown);
        Assert.True(policy.WinDown);
        policy.SyncModifiers(0);
        Assert.Equal(0, policy.Modifiers);
        Assert.True(policy.Decide(W, true, false, true));
    }

    /// <summary>Race each key-up against focus loss, then check the slot before the next press.</summary>
    [Fact]
    public void Decide_and_foreground_loss_race_without_corrupting_the_slot_state()
    {
        const int presses = 256;
        var policy = Policy();
        using var race = new Barrier(2);
        var tracker = new Thread(() =>
        {
            for (var i = 0; i < presses; i++)
            {
                race.SignalAndWait();
                policy.ForegroundLost();
                race.SignalAndWait();
            }
        });
        tracker.Start();

        var cancel = TestContext.Current.CancellationToken;
        var swallowedUps = 0;
        try
        {
            for (var i = 0; i < presses; i++)
            {
                Assert.True(policy.Decide(W, true, false, true));
                race.SignalAndWait(cancel);
                if (policy.Decide(W, false, false, true))
                {
                    swallowedUps++;
                }
                race.SignalAndWait(cancel);
                Assert.False(policy.IsSwallowedDown(W));
            }
        }
        finally
        {
            race.RemoveParticipant();
            tracker.Join();
        }

        Assert.Equal(presses + swallowedUps, policy.SwallowedCount);
        Assert.True(policy.Decide(W, true, false, true));
    }

    [Fact]
    public void Reset_forgets_held_keys_and_modifiers()
    {
        var policy = Policy();
        policy.Decide(LeftCtrl, true, false, true);
        policy.Decide(W, true, false, true);

        policy.Reset();

        Assert.False(policy.CtrlDown);
        Assert.False(policy.IsSwallowedDown(W));
        Assert.True(policy.Decide(W, true, false, true));
    }

    [Fact]
    public void A_repeat_of_a_passed_key_passes_while_a_modifier_is_down()
    {
        var policy = Policy();
        policy.MarkDown(W);
        Assert.False(policy.Decide(LeftCtrl, true, false, true));

        Assert.False(policy.Decide(W, true, false, true));
    }
}
