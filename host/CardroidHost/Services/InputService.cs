using System.Runtime.InteropServices;

namespace CardroidHost.Services;

/// <summary>
/// Hardware-level Win32 SendInput injector for Apple TV Clickpad mouse movement,
/// clicks, scrolling, D-Pad navigation, and real keyboard/Unicode typing.
/// Uses genuine virtual-key + hardware scancode for ASCII digits/letters (required by
/// strict React/Netflix PIN & OTP inputs!) and KEYEVENTF_UNICODE for accents/symbols.
/// </summary>
public sealed class InputService
{
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;

    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const ushort VK_SHIFT = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern short VkKeyScanW(char ch);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    public void MoveMouse(int dx, int dy)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = MOUSEEVENTF_MOVE } }
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    public void LeftClick()
    {
        var inputs = new[]
        {
            new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTDOWN } } },
            new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTUP } } }
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public void RightClick()
    {
        var inputs = new[]
        {
            new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_RIGHTDOWN } } },
            new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_RIGHTUP } } }
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public void Scroll(int delta)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            u = new InputUnion { mi = new MOUSEINPUT { mouseData = unchecked((uint)delta), dwFlags = MOUSEEVENTF_WHEEL } }
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    public void PressVirtualKey(ushort vk)
    {
        ushort scan = (ushort)MapVirtualKeyW(vk, 0);
        var inputs = new[]
        {
            new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan } } },
            new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = KEYEVENTF_KEYUP } } }
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public void SendNamedKey(string keyName)
    {
        ushort vk = keyName.ToLowerInvariant() switch
        {
            "up" => 0x26,
            "down" => 0x28,
            "left" => 0x25,
            "right" => 0x27,
            "enter" => 0x0D,
            "back" or "escape" => 0x1B,
            "backspace" => 0x08,
            "space" => 0x20,
            "tab" => 0x09,
            "f" => 0x46,
            "m" => 0x4D,
            "c" => 0x43,
            "playpause" => 0xB3,
            "nexttrack" => 0xB0,
            "prevtrack" => 0xB1,
            _ => 0
        };
        if (vk != 0) PressVirtualKey(vk);
    }

    public void TypeUnicodeText(string text, bool pressEnter = false)
    {
        if (!string.IsNullOrEmpty(text))
        {
            var inputs = new List<INPUT>(text.Length * 4);
            foreach (char ch in text)
            {
                if (ch == '\r') continue;
                if (ch == '\n')
                {
                    AddVkPress(inputs, 0x0D, shift: false);
                    continue;
                }

                // Prefer real hardware VK + scancode for ASCII digits/letters/standard keys
                // so Netflix OTP code boxes & React inputs always receive real keyCode/key events!
                short vkScan = ch <= 127 ? VkKeyScanW(ch) : (short)-1;
                if (vkScan != -1)
                {
                    byte vk = (byte)(vkScan & 0xFF);
                    byte mods = (byte)((vkScan >> 8) & 0xFF);
                    bool needShift = (mods & 1) != 0;
                    bool needCtrlOrAlt = (mods & 6) != 0;

                    if (!needCtrlOrAlt && vk != 0)
                    {
                        AddVkPress(inputs, vk, needShift);
                        continue;
                    }
                }

                // Accented Portuguese characters (ã, ç, é, ó) & special symbols via Unicode
                inputs.Add(new INPUT
                {
                    type = INPUT_KEYBOARD,
                    u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE } }
                });
                inputs.Add(new INPUT
                {
                    type = INPUT_KEYBOARD,
                    u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } }
                });
            }

            if (inputs.Count > 0)
            {
                SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
            }
        }

        if (pressEnter)
        {
            PressVirtualKey(0x0D);
        }
    }

    private static void AddVkPress(List<INPUT> list, ushort vk, bool shift)
    {
        ushort scan = (ushort)MapVirtualKeyW(vk, 0);
        ushort shiftScan = (ushort)MapVirtualKeyW(VK_SHIFT, 0);

        if (shift)
        {
            list.Add(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = VK_SHIFT, wScan = shiftScan } } });
        }
        list.Add(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan } } });
        list.Add(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = KEYEVENTF_KEYUP } } });
        if (shift)
        {
            list.Add(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = VK_SHIFT, wScan = shiftScan, dwFlags = KEYEVENTF_KEYUP } } });
        }
    }
}
