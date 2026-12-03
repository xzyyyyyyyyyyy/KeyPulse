using System;
using System.Collections.Generic;
using System.Text;

namespace KeyPulse.Core
{
    /// <summary>Key labels for keycaps and parsing of typed key names (批量添加).</summary>
    internal static class KeyNames
    {
        public const int ModCtrl = 1, ModShift = 2, ModAlt = 4, ModWin = 8;

        /// <summary>Modifier combinations offered in the row dropdown, index-aligned with the XAML items.</summary>
        public static readonly int[] ModTable =
        {
            0,
            ModCtrl,
            ModShift,
            ModAlt,
            ModWin,
            ModCtrl | ModShift,
            ModCtrl | ModAlt,
            ModShift | ModAlt,
            ModCtrl | ModShift | ModAlt,
        };

        public static int ModsToIndex(int mods)
        {
            for (int i = 0; i < ModTable.Length; i++)
                if (ModTable[i] == mods) return i;
            // Unusual combo (e.g. Ctrl+Win): drop Win and try again.
            mods &= ~ModWin;
            for (int i = 0; i < ModTable.Length; i++)
                if (ModTable[i] == mods) return i;
            return 0;
        }

        public static int IndexToMods(int index) =>
            index >= 0 && index < ModTable.Length ? ModTable[index] : 0;

        public static string ModsText(int mods)
        {
            var sb = new StringBuilder();
            if ((mods & ModCtrl) != 0) sb.Append("Ctrl+");
            if ((mods & ModShift) != 0) sb.Append("Shift+");
            if ((mods & ModAlt) != 0) sb.Append("Alt+");
            if ((mods & ModWin) != 0) sb.Append("Win+");
            return sb.ToString();
        }

        public static bool IsModifierVk(int vk) =>
            vk == 0x10 || vk == 0x11 || vk == 0x12 || (vk >= 0xA0 && vk <= 0xA5) || vk == 0x5B || vk == 0x5C;

        static readonly Dictionary<int, string> Names = new Dictionary<int, string>
        {
            { 0x08, "Backspace" }, { 0x09, "Tab" }, { 0x0C, "Clear" }, { 0x0D, "Enter" },
            { 0x10, "Shift" }, { 0x11, "Ctrl" }, { 0x12, "Alt" }, { 0x13, "Pause" }, { 0x14, "Caps" },
            { 0x1B, "Esc" }, { 0x20, "Space" },
            { 0x21, "PgUp" }, { 0x22, "PgDn" }, { 0x23, "End" }, { 0x24, "Home" },
            { 0x25, "←" }, { 0x26, "↑" }, { 0x27, "→" }, { 0x28, "↓" },
            { 0x2C, "PrtSc" }, { 0x2D, "Ins" }, { 0x2E, "Del" },
            { 0x5B, "Win" }, { 0x5C, "R Win" }, { 0x5D, "Menu" },
            { 0x6A, "Num *" }, { 0x6B, "Num +" }, { 0x6C, "Num ," }, { 0x6D, "Num -" }, { 0x6E, "Num ." }, { 0x6F, "Num /" },
            { 0x90, "NumLk" }, { 0x91, "ScrLk" },
            { 0xA0, "Shift" }, { 0xA1, "R Shift" }, { 0xA2, "Ctrl" }, { 0xA3, "R Ctrl" }, { 0xA4, "Alt" }, { 0xA5, "R Alt" },
            { 0xAD, "静音" }, { 0xAE, "音量-" }, { 0xAF, "音量+" },
            { 0xB0, "下一曲" }, { 0xB1, "上一曲" }, { 0xB2, "停止播放" }, { 0xB3, "播放/暂停" },
            { 0xBA, ";" }, { 0xBB, "=" }, { 0xBC, "," }, { 0xBD, "-" }, { 0xBE, "." }, { 0xBF, "/" }, { 0xC0, "`" },
            { 0xDB, "[" }, { 0xDC, "\\" }, { 0xDD, "]" }, { 0xDE, "'" },
        };

        public static string Label(int vk, int scan, bool ext)
        {
            if (vk == 0) return "";
            if (vk == 0x0D && ext) return "Num Enter";
            if ((vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A)) return ((char)vk).ToString();
            if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60);
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            if (Names.TryGetValue(vk, out var s)) return s;
            try
            {
                if (scan == 0) scan = (int)(Native.MapVirtualKey((uint)vk, 0) & 0xFF);
                var sb = new StringBuilder(64);
                int lp = (scan << 16) | (ext ? 1 << 24 : 0);
                if (Native.GetKeyNameText(lp, sb, sb.Capacity) > 0) return sb.ToString();
            }
            catch { }
            return "0x" + vk.ToString("X2");
        }

        /// <summary>Scan code + extended flag for a VK using the current keyboard layout.</summary>
        public static void ScanFor(int vk, out int scan, out bool ext)
        {
            uint r = 0;
            try { r = Native.MapVirtualKey((uint)vk, Native.MAPVK_VK_TO_VSC_EX); } catch { }
            scan = (int)(r & 0xFF);
            ext = (r & 0xFF00) == 0xE000;
            // Keys whose dedicated version is always extended.
            switch (vk)
            {
                case 0x21: case 0x22: case 0x23: case 0x24:
                case 0x25: case 0x26: case 0x27: case 0x28:
                case 0x2D: case 0x2E: case 0x6F:
                case 0xA3: case 0xA5: case 0x5B: case 0x5C: case 0x5D:
                    ext = true; break;
            }
        }

        static readonly Dictionary<string, int> Aliases = BuildAliases();

        static Dictionary<string, int> BuildAliases()
        {
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                { "space", 0x20 }, { "空格", 0x20 },
                { "enter", 0x0D }, { "return", 0x0D }, { "回车", 0x0D },
                { "tab", 0x09 },
                { "esc", 0x1B }, { "escape", 0x1B },
                { "backspace", 0x08 }, { "back", 0x08 }, { "bksp", 0x08 }, { "退格", 0x08 },
                { "caps", 0x14 }, { "capslock", 0x14 },
                { "shift", 0xA0 }, { "lshift", 0xA0 }, { "rshift", 0xA1 },
                { "ctrl", 0xA2 }, { "control", 0xA2 }, { "lctrl", 0xA2 }, { "rctrl", 0xA3 },
                { "alt", 0xA4 }, { "lalt", 0xA4 }, { "ralt", 0xA5 },
                { "win", 0x5B }, { "lwin", 0x5B }, { "rwin", 0x5C },
                { "menu", 0x5D }, { "apps", 0x5D },
                { "up", 0x26 }, { "↑", 0x26 }, { "上", 0x26 },
                { "down", 0x28 }, { "↓", 0x28 }, { "下", 0x28 },
                { "left", 0x25 }, { "←", 0x25 }, { "左", 0x25 },
                { "right", 0x27 }, { "→", 0x27 }, { "右", 0x27 },
                { "ins", 0x2D }, { "insert", 0x2D },
                { "del", 0x2E }, { "delete", 0x2E },
                { "home", 0x24 }, { "end", 0x23 },
                { "pgup", 0x21 }, { "pageup", 0x21 }, { "pgdn", 0x22 }, { "pagedown", 0x22 },
                { "prtsc", 0x2C }, { "printscreen", 0x2C },
                { "scrlk", 0x91 }, { "scrolllock", 0x91 },
                { "pause", 0x13 }, { "numlock", 0x90 }, { "numlk", 0x90 },
                { "num*", 0x6A }, { "num+", 0x6B }, { "num-", 0x6D }, { "num.", 0x6E }, { "num/", 0x6F },
                { ";", 0xBA }, { "=", 0xBB }, { ",", 0xBC }, { "-", 0xBD }, { ".", 0xBE }, { "/", 0xBF },
                { "`", 0xC0 }, { "[", 0xDB }, { "\\", 0xDC }, { "]", 0xDD }, { "'", 0xDE },
            };
            for (int i = 0; i <= 9; i++)
            {
                d["num" + i] = 0x60 + i;
                d["numpad" + i] = 0x60 + i;
                d["小键盘" + i] = 0x60 + i;
            }
            for (int i = 1; i <= 24; i++) d["f" + i] = 0x6F + i;
            return d;
        }

        static int ParseKeyName(string s)
        {
            s = s.Trim();
            if (s.Length == 0) return 0;
            if (Aliases.TryGetValue(s, out int vk)) return vk;
            string compact = s.Replace(" ", "");
            if (Aliases.TryGetValue(compact, out vk)) return vk;
            if (s.Length == 1)
            {
                char c = char.ToUpperInvariant(s[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return c;
            }
            return 0;
        }

        static int ParseMod(string s)
        {
            switch (s.Trim().ToLowerInvariant())
            {
                case "ctrl": case "control": return ModCtrl;
                case "shift": return ModShift;
                case "alt": return ModAlt;
                case "win": return ModWin;
                default: return -1;
            }
        }

        /// <summary>Parses "Q", "F1", "Space", "Ctrl+1", "Num+" … into a VK plus modifier flags.</summary>
        public static bool TryParse(string token, out int vk, out int mods)
        {
            vk = 0; mods = 0;
            if (string.IsNullOrWhiteSpace(token)) return false;
            token = token.Trim();

            // Whole-token aliases first, so "Num+" or "+"-containing names are not split.
            vk = ParseKeyName(token);
            if (vk != 0) return true;

            var parts = token.Split('+');
            if (parts.Length < 2) return false;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                int m = ParseMod(parts[i]);
                if (m < 0) return false;
                mods |= m;
            }
            vk = ParseKeyName(parts[parts.Length - 1]);
            return vk != 0;
        }

        /// <summary>Splits batch input on spaces, commas (ASCII or full-width) and 、.</summary>
        public static string[] SplitTokens(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return new string[0];
            return text.Split(new[] { ' ', ',', '，', '、', '\t', '\r', '\n', ';', '；' }, StringSplitOptions.RemoveEmptyEntries);
        }
    }
}
