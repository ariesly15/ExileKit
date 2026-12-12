using System;
using System.Text;
using System.Windows.Input;
using ExileKit.Core;

namespace ExileKit.Utils
{
    /// <summary>全局快捷键：文本 ↔ 修饰键位 + 虚拟键码的解析与格式化（无状态纯函数）。</summary>
    public static class HotkeyUtil
    {
        /// <summary>主键按下且修饰键状态与快捷键完全一致（避免 Ctrl+Insert 被 Ctrl+Shift+Insert 误触发）。</summary>
        public static bool HotkeyDown(int mod, int vk)
        {
            if (vk == 0) return false;
            int cur = (GameInput.IsKeyDown(GameInput.VkControl) ? 1 : 0)
                    | (GameInput.IsKeyDown(GameInput.VkAlt) ? 2 : 0)
                    | (GameInput.IsKeyDown(GameInput.VkShift) ? 4 : 0);
            return cur == mod && GameInput.IsKeyDown(vk);
        }

        /// <summary>把 "Ctrl+Insert" 解析成 修饰键位 + 虚拟键码；失败返回 false。</summary>
        public static bool TryParseHotkey(string text, out int mod, out int vk)
        {
            mod = 0;
            vk = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            foreach (var raw in text.Split('+'))
            {
                var part = raw.Trim();
                if (part.Length == 0) return false;
                switch (part.ToLowerInvariant())
                {
                    case "ctrl":
                    case "control": mod |= 1; continue;
                    case "alt": mod |= 2; continue;
                    case "shift": mod |= 4; continue;
                }
                if (vk != 0) return false; // 只允许一个主键
                vk = VkFromPart(part);
                if (vk == 0) return false;
            }
            return mod != 0 && vk != 0;
        }

        /// <summary>主键名 → 虚拟键码（支持 A-Z / 0-9 / Insert / Delete / F1 等 Key 枚举名）。</summary>
        public static int VkFromPart(string part)
        {
            if (part.Length == 1)
            {
                char c = char.ToUpperInvariant(part[0]);
                if (c >= 'A' && c <= 'Z') return c;
                if (c >= '0' && c <= '9') return 0x30 + (c - '0');
                return 0;
            }
            if (Enum.TryParse<Key>(part, true, out var key))
                return KeyInterop.VirtualKeyFromKey(key);
            return 0;
        }

        public static string KeyName(Key key)
        {
            if (key >= Key.D0 && key <= Key.D9) return ((int)(key - Key.D0)).ToString();
            return key.ToString();
        }

        /// <summary>修饰键位 + 虚拟键码 → "Ctrl+Insert" 形式的文本。</summary>
        public static string HotkeyText(int mod, int vk)
        {
            var sb = new StringBuilder();
            if ((mod & 1) != 0) sb.Append("Ctrl+");
            if ((mod & 2) != 0) sb.Append("Alt+");
            if ((mod & 4) != 0) sb.Append("Shift+");
            sb.Append(KeyName(KeyInterop.KeyFromVirtualKey(vk)));
            return sb.ToString();
        }
    }
}
