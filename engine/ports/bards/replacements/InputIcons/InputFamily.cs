using System;
using System.Collections.Generic;
using Kettle.InputSystem;

namespace Kettle
{
    // Kettle-Games/core's com.kettle.inputicons (InputFamily, InputFamilies), on Kettle's input: which kind of device
    // the player is using, which picks the button prompts' glyphs. Kettle has one keyboard, one mouse and one pad,
    // and the pad says who made it (Gamepad.make, from SDL), so no layout names are needed.
    // Stored as ints in InputGlyphsSO assets: append only.
    public enum InputFamily { Keyboard, Xbox, PlayStation, Switch, SteamDeck, Quest, Mouse }

    // Which family a device belongs to, and which one the player used last (Current). Current follows Used(device),
    // called for the performed actions of every asset handed to Track and by anything that sees input those actions
    // don't (Bards' InputMode reports the pad), so prompts switch the moment the player picks up a pad, presses a key
    // or touches the mouse.
    public static class InputFamilies
    {
        // SteamOS sets this for every game it launches. Above Current: Current's starting value reads it.
        static readonly bool OnSteamDeck = Environment.GetEnvironmentVariable("SteamDeck") == "1";

        public static InputFamily Current { get; private set; } = Starting();
        public static event Action Changed;

        static readonly List<InputActionAsset> tracked = new();
        static readonly List<bool> trackMouse = new();
        static bool hooked;

        // a game pad of any make (not the keyboard, mouse or a headset)
        public static bool IsGamepad(InputFamily family) =>
            family is InputFamily.Xbox or InputFamily.PlayStation or InputFamily.Switch or InputFamily.SteamDeck;

        public static bool IsKeyboardOrMouse(InputFamily family) =>
            family is InputFamily.Keyboard or InputFamily.Mouse;

        // the family of the pad in use, for showing pad glyphs while the keyboard was used last; Xbox (Steam Deck on
        // one) with no pad connected
        public static InputFamily CurrentGamepad =>
            Gamepad.current != null ? Of(Gamepad.current) : OnSteamDeck ? InputFamily.SteamDeck : InputFamily.Xbox;

        // the player just used this device
        public static void Used(InputDevice device)
        {
            if (device != null)
                Set(Of(device));
        }

        public static void Set(InputFamily family)
        {
            if (family == Current)
                return;
            Current = family;
            Changed?.Invoke();
        }

        public static InputFamily Of(InputDevice device)
        {
            if (device is Mouse)
                return InputFamily.Mouse;
            if (device is Keyboard)
                return InputFamily.Keyboard;
            if (device is Gamepad pad)
                switch (pad.make)
                {
                    case GamepadMake.PlayStation: return InputFamily.PlayStation;
                    case GamepadMake.Switch: return InputFamily.Switch;
                    case GamepadMake.Steam: return InputFamily.SteamDeck;
                }
            // the Deck's own controls can arrive through Steam Input as an Xbox pad: only the variable tells
            return OnSteamDeck ? InputFamily.SteamDeck : InputFamily.Xbox;
        }

        // every performed action of this asset now reports its device to Used (includeMouse false: mouse input is
        // left to whoever reports it). Tracking the same asset again just updates includeMouse.
        public static void Track(InputActionAsset asset, bool includeMouse = true)
        {
            if (asset == null)
                return;
            int index = tracked.IndexOf(asset);
            if (index >= 0)
                trackMouse[index] = includeMouse;
            else
            {
                tracked.Add(asset);
                trackMouse.Add(includeMouse);
            }
            if (hooked == false)
            {
                hooked = true;
                InputSystem.InputSystem.onActionChange += ActionChanged;
            }
        }

        public static void Untrack(InputActionAsset asset)
        {
            int index = tracked.IndexOf(asset);
            if (index < 0)
                return;
            tracked.RemoveAt(index);
            trackMouse.RemoveAt(index);
        }

        static InputFamily Starting()
        {
            if (OnSteamDeck)
                return InputFamily.SteamDeck;
            if (OperatingSystem.IsAndroid())
                return InputFamily.Quest;
            return InputFamily.Mouse;
        }

        static void ActionChanged(object changed, InputActionChange change)
        {
            if (change != InputActionChange.ActionPerformed || changed is not InputAction action || action.activeControl == null)
                return;
            InputActionAsset asset = action.actionMap?.asset;
            int index = asset != null ? tracked.IndexOf(asset) : -1;
            if (index < 0)
                return;
            InputDevice device = action.activeControl.device;
            if (device is Mouse && trackMouse[index] == false)
                return;
            Used(device);
        }
    }
}
