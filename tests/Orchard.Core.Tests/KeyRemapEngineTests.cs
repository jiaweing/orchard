using Orchard.Core.Input;
using Orchard.Core.Settings;
using static Orchard.Core.Input.VirtualKeys;

namespace Orchard.Core.Tests;

/// <summary>Drives the remap engine with fake low-level hook events and checks what it injects.</summary>
public class KeyRemapEngineTests
{
    private static KeyRemapEngine Engine(Action<KeyboardSettings>? configure = null)
    {
        var s = new KeyboardSettings();
        configure?.Invoke(s);
        return new KeyRemapEngine(s);
    }

    private static string Press(KeyRemapEngine e, ushort vk, KeySource src = KeySource.Apple) => e.Process(KeyInput.Down(vk), src).ToString();

    private static string Release(KeyRemapEngine e, ushort vk, KeySource src = KeySource.Apple) => e.Process(KeyInput.Up(vk), src).ToString();

    [Fact]
    public void CommandBecomesControl_ByDefault()
    {
        var e = Engine();
        Assert.Equal("suppress [LCtrl↓]", Press(e, LWin));
        Assert.Equal("pass", Press(e, 'C'));
        Assert.Equal("pass", Release(e, 'C'));
        Assert.Equal("suppress [LCtrl↑]", Release(e, LWin));
    }

    [Fact]
    public void ControlBecomesWindowsKey_AndALoneTapStillOpensStart()
    {
        var e = Engine();
        Assert.Equal("suppress [LWin↓]", Press(e, LControl));
        Assert.Equal("suppress [LWin↑]", Release(e, LControl));
    }

    [Fact]
    public void RightCommandBecomesRightControl()
    {
        var e = Engine();
        Assert.Equal("suppress [RCtrl↓]", Press(e, RWin));
        Assert.Equal("suppress [RCtrl↑]", Release(e, RWin));
    }

    [Fact]
    public void OptionStaysAlt()
    {
        var e = Engine();
        Assert.Equal("pass", Press(e, LMenu));
        Assert.Equal("pass", Release(e, LMenu));
    }

    [Fact]
    public void OtherKeyboardsAreNotRemapped()
    {
        var e = Engine();
        Assert.Equal("pass", Press(e, LWin, KeySource.Other));
        Assert.Equal("pass", Press(e, 'C', KeySource.Other));
        Assert.Equal("pass", Release(e, 'C', KeySource.Other));
        Assert.Equal("pass", Release(e, LWin, KeySource.Other));
        Assert.Equal("pass", Press(e, F11, KeySource.Other));
    }

    [Fact]
    public void NativeLayoutLeavesModifiersAlone()
    {
        var e = Engine(s => s.ModifierLayout = ModifierLayout.Native);
        Assert.Equal("pass", Press(e, LWin));
        Assert.Equal("pass", Release(e, LWin));
        Assert.Equal("pass", Press(e, LControl));
    }

    [Fact]
    public void SwapCommandOptionLayout()
    {
        Assert.Equal(LMenu, KeyRemapEngine.MapModifier(LWin, ModifierLayout.SwapCommandOption));
        Assert.Equal(LWin, KeyRemapEngine.MapModifier(LMenu, ModifierLayout.SwapCommandOption));
        Assert.Equal(RWin, KeyRemapEngine.MapModifier(RMenu, ModifierLayout.SwapCommandOption));
        Assert.Equal(LControl, KeyRemapEngine.MapModifier(LControl, ModifierLayout.SwapCommandOption));
        Assert.Equal(LShift, KeyRemapEngine.MapModifier(LShift, ModifierLayout.SwapCommandControl));
    }

    /// <summary>
    /// Jia Wei's settings file (6 December 2026): Command = Alt, Option = Windows key, Right Option = Fn, the Mac
    /// shortcuts off, globe = Left Ctrl from the driver. Command + Tab is Alt + Tab, Left Option is the Windows key,
    /// globe's Left Ctrl passes through.
    /// </summary>
    [Fact]
    public void SwapCommandOption_WithShortcutsOff_CommandTabIsAltTab_AndOptionIsWindows()
    {
        var e = Engine(s =>
        {
            s.ModifierLayout = ModifierLayout.SwapCommandOption;
            s.FnSubstitute = FnSubstitute.RightOption;
            s.ShortcutAppSwitcher = s.ShortcutQuit = s.ShortcutSearch = s.ShortcutScreenshot = false;
            s.ShortcutLineNavigation = s.ShortcutWordNavigation = false;
        });

        Assert.Equal("suppress [LAlt↓]", Press(e, LWin));
        Assert.Equal("pass", Press(e, Tab));
        Assert.Equal("pass", Release(e, Tab));
        Assert.Equal("suppress [LAlt↑]", Release(e, LWin));

        Assert.Equal("suppress [LWin↓]", Press(e, LMenu));
        Assert.Equal("suppress [LWin↑]", Release(e, LMenu));

        Assert.Equal("pass", Press(e, LControl));
        Assert.Equal("pass", Release(e, LControl));
    }

    [Fact]
    public void CommandTab_OpensAppSwitcher_AndKeepsItOpenUntilCommandReleased()
    {
        var e = Engine();
        Press(e, LWin);
        Assert.Equal("suppress [LCtrl↑ LAlt↓ Tab↓]", Press(e, Tab));
        Assert.Equal("pass", Release(e, Tab));
        Assert.Equal("pass", Press(e, Tab)); // Alt still held: second Tab moves the selection
        Assert.Equal("pass", Release(e, Tab));
        Assert.Equal("suppress [LAlt↑]", Release(e, LWin));
    }

    [Fact]
    public void CommandShiftTab_GoesBackwards()
    {
        var e = Engine();
        Press(e, LWin);
        Assert.Equal("pass", Press(e, LShift));
        Assert.Equal("suppress [LCtrl↑ LAlt↓ Tab↓]", Press(e, Tab));
        Release(e, Tab);
        Assert.Equal("pass", Release(e, LShift));
        Assert.Equal("suppress [LAlt↑]", Release(e, LWin));
    }

    [Fact]
    public void EscapeCancelsAppSwitcherWithoutCommitting()
    {
        var e = Engine();
        Press(e, LWin);
        Press(e, Tab);
        Release(e, Tab);
        Assert.Equal("pass", Press(e, Escape));
        Assert.Equal("pass", Release(e, Escape));
        Assert.Equal("suppress [LAlt↑]", Release(e, LWin));
    }

    [Fact]
    public void CommandQ_ClosesTheWindow()
    {
        var e = Engine();
        Press(e, LWin);
        Assert.Equal("suppress [LCtrl↑ LAlt↓ F4↓]", Press(e, Q));
        Assert.Equal("suppress [F4↑ LAlt↑ LCtrl↓]", Release(e, Q));
        Assert.Equal("suppress [LCtrl↑]", Release(e, LWin));
    }

    [Fact]
    public void CommandShiftQ_IsNotQuit()
    {
        var e = Engine();
        Press(e, LWin);
        Press(e, LShift);
        Assert.Equal("pass", Press(e, Q)); // Ctrl+Shift+Q
    }

    [Fact]
    public void CommandSpace_OpensSearch()
    {
        var e = Engine();
        Press(e, LWin);
        Assert.Equal("suppress [LCtrl↑ LWin↓ S↓]", Press(e, Space));
        Assert.Equal("suppress [S↑ LWin↑ LCtrl↓]", Release(e, Space));
    }

    [Theory]
    [InlineData(D3)]
    [InlineData(D4)]
    [InlineData(D5)]
    public void CommandShiftNumber_OpensSnippingTool(ushort digit)
    {
        var e = Engine();
        Press(e, LWin);
        Press(e, LShift);
        Assert.Equal("suppress [LCtrl↑ LWin↓ S↓]", Press(e, digit));
        Assert.Equal("suppress [S↑ LWin↑ LCtrl↓]", Release(e, digit));
    }

    [Fact]
    public void CommandArrows_MoveToLineAndDocumentEnds()
    {
        var e = Engine();
        Press(e, LWin);
        Assert.Equal("suppress [LCtrl↑ Home↓]", Press(e, Left));
        Assert.Equal("suppress [Home↓]", Press(e, Left)); // auto-repeat
        Assert.Equal("suppress [Home↑ LCtrl↓]", Release(e, Left));
        Assert.Equal("suppress [LCtrl↑ End↓]", Press(e, Right));
        Assert.Equal("suppress [End↑ LCtrl↓]", Release(e, Right));
        Assert.Equal("suppress [Home↓]", Press(e, Up));
    }

    [Fact]
    public void CommandUp_GoesToDocumentStartWithControlHome()
    {
        var e = Engine();
        Press(e, LWin);
        // Ctrl is already down for Command, so only Home is needed.
        Assert.Equal("suppress [Home↓]", Press(e, Up));
        Assert.Equal("suppress [Home↑]", Release(e, Up));
    }

    [Fact]
    public void ShiftCommandRight_SelectsToLineEnd()
    {
        var e = Engine();
        Press(e, LWin);
        Press(e, LShift);
        Assert.Equal("suppress [LCtrl↑ End↓]", Press(e, Right));
        Assert.Equal("suppress [End↑ LCtrl↓]", Release(e, Right));
    }

    [Fact]
    public void OptionArrows_JumpWords_WithoutOpeningTheMenuBar()
    {
        var e = Engine();
        Assert.Equal("pass", Press(e, LMenu));
        Assert.Equal("suppress [Mask↓ Mask↑ LAlt↑ LCtrl↓ Left↓]", Press(e, Left));
        Assert.Equal("suppress [Left↑ LCtrl↑ LAlt↓]", Release(e, Left));
        // Alt was re-pressed by Orchard with nothing after it, so its release is masked too.
        Assert.Equal("suppress [Mask↓ Mask↑ LAlt↑]", Release(e, LMenu));
    }

    [Fact]
    public void OptionBackspace_DeletesWord()
    {
        var e = Engine();
        Press(e, LMenu);
        Assert.Equal("suppress [Mask↓ Mask↑ LAlt↑ LCtrl↓ Backspace↓]", Press(e, Back));
    }

    [Fact]
    public void ShortcutsCanBeTurnedOff()
    {
        var e = Engine(s =>
        {
            s.ShortcutAppSwitcher = false;
            s.ShortcutWordNavigation = false;
        });
        Press(e, LWin);
        Assert.Equal("pass", Press(e, Tab)); // plain Ctrl+Tab
        Release(e, Tab);
        Release(e, LWin);
        Press(e, LMenu);
        Assert.Equal("pass", Press(e, Left)); // plain Alt+Left
    }

    [Fact]
    public void OrdinaryKeyAfterShortcut_RestoresMappedModifiers()
    {
        var e = Engine();
        Press(e, LWin);
        Press(e, Tab);
        Release(e, Tab);
        // Still holding Command, press C: the app switcher commits and Ctrl+C is sent.
        Assert.Equal("suppress [LAlt↑ LCtrl↓ C↓]", Press(e, 'C'));
        Assert.Equal("pass", Release(e, 'C'));
        Assert.Equal("suppress [LCtrl↑]", Release(e, LWin));
    }

    [Fact]
    public void TopRow_DefaultsToMediaKeys()
    {
        var e = Engine();
        Assert.Equal("suppress [VolumeDown↓]", Press(e, F11));
        Assert.Equal("suppress [VolumeDown↓]", Press(e, F11)); // auto-repeat
        Assert.Equal("suppress [VolumeDown↑]", Release(e, F11));
        Assert.Equal("suppress [PlayPause↓]", Press(e, F8));
        Assert.Equal("suppress [PlayPause↑]", Release(e, F8));
        Assert.Equal("suppress [VolumeMute↓]", Press(e, F10));
    }

    [Fact]
    public void TopRow_BrightnessIsANativeAction_ThatRepeats()
    {
        var e = Engine();
        Assert.Equal("suppress {BrightnessDown}", Press(e, F1));
        Assert.Equal("suppress {BrightnessDown}", Press(e, F1));
        Assert.Equal("suppress", Release(e, F1));
        Assert.Equal("suppress {BrightnessUp}", Press(e, F2));
    }

    [Fact]
    public void TopRow_MissionControlOpensTaskView()
    {
        var e = Engine();
        Assert.Equal("suppress [LWin↓ Tab↓ Tab↑ LWin↑]", Press(e, F3));
        Assert.Equal("suppress", Release(e, F3));
    }

    [Fact]
    public void TopRow_MissionControlWhileHoldingCommand_RestoresControl()
    {
        var e = Engine();
        Press(e, LWin);
        Assert.Equal("suppress [LCtrl↑ LWin↓ Tab↓ Tab↑ LWin↑ LCtrl↓]", Press(e, F3));
    }

    [Fact]
    public void TopRow_ClassicF4IsLaunchpad_ModernF4IsSpotlight()
    {
        var classic = Engine();
        classic.ActiveProductId = 0x0267; // Magic Keyboard 2015
        Assert.Equal("suppress [LWin↓ LWin↑]", Press(classic, F4));

        var modern = Engine();
        modern.ActiveProductId = 0x029C; // Magic Keyboard 2021
        Assert.Equal("suppress [LWin↓ S↓ S↑ LWin↑]", Press(modern, F4));
        Assert.Equal("suppress [LWin↓ H↓ H↑ LWin↑]", Press(modern, F5));
        Assert.Equal("suppress [LWin↓ N↓ N↑ LWin↑]", Press(modern, F6));
    }

    // Issue #48: pressing F5 again quickly started voice typing (Win+H) although standard function keys were on.
    // F5 only becomes Win+H when Fn reads as held, so these pin that a fast second F5 never does that by itself.
    [Fact]
    public void StandardFunctionKeys_FastRepeatedF5_NeverStartsVoiceTyping()
    {
        var e = Engine(s => s.UseStandardFunctionKeys = true);
        e.ActiveProductId = 0x029C; // Magic Keyboard 2021, where F5 is the dictation key
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal("pass", Press(e, F5));
            Assert.Equal("pass", Press(e, F5)); // auto-repeat
            Assert.Equal("pass", Release(e, F5));
        }
    }

    [Fact]
    public void MediaKeys_F5StartsVoiceTypingOncePerPress_NotOnAutoRepeat()
    {
        var e = Engine();
        e.ActiveProductId = 0x029C;
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal("suppress [LWin↓ H↓ H↑ LWin↑]", Press(e, F5));
            Assert.Equal("suppress", Press(e, F5)); // auto-repeat
            Assert.Equal("suppress", Release(e, F5));
        }
    }

    [Fact]
    public void StandardFunctionKeys_FnStandInWithMissedRelease_IsClearedSoTheNextF5StaysF5()
    {
        var e = Engine(s => s.UseStandardFunctionKeys = true);
        e.ActiveProductId = 0x029C;
        Press(e, F24); // Fn stand-in down, its key-up never reaches the hook
        Assert.True(e.FnDown);
        e.ReleaseMissed(e.HeldPhysicalKeys);
        Assert.False(e.FnDown);
        Assert.Equal("pass", Press(e, F5));
        Assert.Equal("pass", Release(e, F5));
    }

    [Fact]
    public void StandardFunctionKeys_HidFnReleased_NextF5StaysF5()
    {
        var e = Engine(s => s.UseStandardFunctionKeys = true);
        e.ActiveProductId = 0x029C;
        e.SetFn(true);
        Assert.Equal("suppress [LWin↓ H↓ H↑ LWin↑]", Press(e, F5)); // Fn+F5 is the media key on purpose
        Release(e, F5);
        e.SetFn(false);
        Assert.Equal("pass", Press(e, F5));
        Assert.Equal("pass", Release(e, F5));
    }

    [Fact]
    public void TopRow_UserCanForceLayout()
    {
        var e = Engine(s => s.TopRow = Core.Devices.TopRowLayout.Modern);
        e.ActiveProductId = 0x0267;
        Assert.Equal("suppress [LWin↓ S↓ S↑ LWin↑]", Press(e, F4));
    }

    [Fact]
    public void TopRow_ClassicF5AndF6HaveNoFunction_SoTheyStayFKeys()
    {
        var e = Engine();
        e.ActiveProductId = 0x0267;
        Assert.Equal("pass", Press(e, F5));
        Assert.Equal("pass", Release(e, F5));
    }

    [Fact]
    public void Fn_GivesStandardFunctionKeys()
    {
        var e = Engine();
        e.SetFn(true);
        Assert.Equal("pass", Press(e, F11));
        Assert.Equal("pass", Release(e, F11));
        e.SetFn(false);
        Assert.Equal("suppress [VolumeDown↓]", Press(e, F11));
    }

    [Fact]
    public void StandardFunctionKeysSetting_InvertsFn()
    {
        var e = Engine(s => s.UseStandardFunctionKeys = true);
        Assert.Equal("pass", Press(e, F11));
        Release(e, F11);
        e.SetFn(true);
        Assert.Equal("suppress [VolumeDown↓]", Press(e, F11));
    }

    [Fact]
    public void FnNavigationLayer()
    {
        var e = Engine();
        e.SetFn(true);
        Assert.Equal("suppress [Delete↓]", Press(e, Back));
        Assert.Equal("suppress [Delete↑]", Release(e, Back));
        Assert.Equal("suppress [Home↓]", Press(e, Left));
        Assert.Equal("suppress [Home↑]", Release(e, Left));
        Assert.Equal("suppress [End↓]", Press(e, Right));
        Release(e, Right);
        Assert.Equal("suppress [PageUp↓]", Press(e, Up));
        Release(e, Up);
        Assert.Equal("suppress [PageDown↓]", Press(e, Down));
    }

    [Fact]
    public void FnReleasedBeforeKey_StillReleasesTheSubstitutedKey()
    {
        var e = Engine();
        e.SetFn(true);
        Press(e, Back);
        e.SetFn(false);
        Assert.Equal("suppress [Delete↑]", Release(e, Back));
    }

    [Fact]
    public void FnShiftLeft_SelectsToLineStart()
    {
        var e = Engine();
        Press(e, LShift);
        e.SetFn(true);
        Assert.Equal("suppress [Home↓]", Press(e, Left)); // LShift is already down
    }

    [Fact]
    public void F24FromAppleKeyboard_ActsAsFn()
    {
        var e = Engine();
        Assert.Equal("suppress", Press(e, F24));
        Assert.True(e.FnDown);
        Assert.Equal("pass", Press(e, F1));
        Release(e, F1);
        Assert.Equal("suppress", Release(e, F24));
        Assert.False(e.FnDown);
    }

    [Fact]
    public void F24FromOtherKeyboard_IsLeftAlone()
    {
        var e = Engine();
        Assert.Equal("pass", Press(e, F24, KeySource.Other));
        Assert.False(e.FnDown);
    }

    [Fact]
    public void RightOptionCanStandInForFn()
    {
        var e = Engine(s => s.FnSubstitute = FnSubstitute.RightOption);
        Assert.Equal("suppress", Press(e, RMenu));
        Assert.Equal("suppress [Delete↓]", Press(e, Back));
        Assert.Equal("suppress [Delete↑]", Release(e, Back));
        Assert.Equal("suppress", Release(e, RMenu));
        Assert.False(e.FnDown);
        Assert.Equal("pass", Press(e, LMenu)); // left Option is still Alt
    }

    [Fact]
    public void HidFnAndStandInCombine()
    {
        var e = Engine();
        e.SetFn(true);
        Press(e, F24);
        e.SetFn(false);
        Assert.True(e.FnDown);
        Release(e, F24);
        Assert.False(e.FnDown);
    }

    [Fact]
    public void OrchardInjectedEventsPassThrough_NoLoop()
    {
        var e = Engine();
        var injected = new KeyInput(LWin, 0, false, IsInjected: true, ExtraInfo: KeyInput.OrchardSignature);
        Assert.True(e.Process(injected, KeySource.Apple).IsPassThrough);
        var otherInjected = new KeyInput(LWin, 0, false, IsInjected: true, ExtraInfo: 0);
        Assert.True(e.Process(otherInjected, KeySource.Apple).IsPassThrough);
    }

    [Fact]
    public void AltGrFakeControlIsIgnored()
    {
        var e = Engine();
        var fake = new KeyInput(LControl, KeyInput.AltGrFakeControlScanCode, false);
        Assert.True(e.Process(fake, KeySource.Apple).IsPassThrough);
    }

    [Fact]
    public void KeyReleaseIsMatchedToItsPress_EvenIfAttributedToAnotherKeyboard()
    {
        var e = Engine();
        Press(e, LWin);
        Assert.Equal("suppress [LCtrl↑]", Release(e, LWin, KeySource.Other));
        e.SetFn(true);
        Press(e, Left);
        Assert.Equal("suppress [Home↑]", Release(e, Left, KeySource.Other));
    }

    [Fact]
    public void ModifierAutoRepeatIsSwallowed()
    {
        var e = Engine();
        Press(e, LWin);
        Assert.Equal("suppress", Press(e, LWin));
    }

    [Fact]
    public void DisabledEngineDoesNothing()
    {
        var e = Engine(s => s.Enabled = false);
        Assert.Equal("pass", Press(e, LWin));
        Assert.Equal("pass", Press(e, F11));
    }

    [Fact]
    public void Configure_ChangesBehaviourLive()
    {
        var e = Engine();
        Assert.Equal("suppress [VolumeUp↓]", Press(e, F12));
        Release(e, F12);
        e.Configure(new KeyboardSettings { UseStandardFunctionKeys = true });
        Assert.Equal("pass", Press(e, F12));
    }

    [Fact]
    public void EjectSendsDelete()
    {
        var e = Engine();
        Assert.Equal("pass [Delete↓]", e.Eject(true).ToString());
        Assert.True(e.Eject(true).IsPassThrough); // repeated report while held
        Assert.Equal("pass [Delete↑]", e.Eject(false).ToString());
    }

    [Fact]
    public void EjectCanBeDisabled()
    {
        var e = Engine(s => s.Eject = EjectBehavior.Nothing);
        Assert.True(e.Eject(true).IsPassThrough);
    }

    [Fact]
    public void ReleaseAll_LetsGoOfEverythingOrchardHolds()
    {
        var e = Engine();
        Press(e, LWin);
        e.SetFn(true);
        Press(e, Back);
        Assert.Equal("Delete↑ LCtrl↑", string.Join(" ", e.ReleaseAll()));
        Assert.Equal("pass", Release(e, Back));
        Assert.Equal("pass", Release(e, LWin));
    }
}
