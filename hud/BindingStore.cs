using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Ufc4Hud
{
    public sealed class AssignResult
    {
        public bool Success { get; internal set; }
        public bool Changed { get; internal set; }
        public bool Swapped { get; internal set; }
        public List<string> ChangedIds { get; internal set; }
        public string Message { get; internal set; }
        public string Summary { get { return Message; } }

        internal AssignResult()
        {
            ChangedIds = new List<string>();
            Message = String.Empty;
        }
    }

    // No keyboard hooks or game-memory access. Only the known key.<input> entries
    // in the explicitly supplied bbport.ini are changed, and only on Save().
    public sealed class BindingStore
    {
        public const string CommonBodyModifierId = "body_hook_modifier";
        public static readonly string[] InputIds = new string[] {
            "cross", "circle", "square", "triangle", "l1", "r1", "l2", "r2", "l3", "r3",
            "options", "touchpad", "touchpad_right", "up", "down", "left", "right",
            "move_up", "move_down", "move_left", "move_right", "look_up", "look_down", "look_left", "look_right"
        };

        private static readonly string[] DefaultNames = new string[] {
            "Space", "Left Shift", "E", "Q", "1", "3", "R", "F", "Z", "C", "Return", "Tab", "Backspace",
            "I", "K", "J", "L", "W", "S", "A", "D", "Up", "Down", "Left", "Right"
        };

        private readonly string configPath;
        private readonly string backupDir;
        private Dictionary<string, List<string>> saved;
        private Dictionary<string, List<string>> runtimeSnapshot;
        private static readonly Regex KeyLine = new Regex(@"^key\.([a-zA-Z0-9_]+)=(.*)$", RegexOptions.Compiled);
        private static readonly Regex Lines = new Regex(@"([^\r\n]*)(\r\n|\n|\r|$)", RegexOptions.Compiled);

        public Dictionary<string, List<string>> Keys { get; private set; }
        public string ConfigPath { get { return configPath; } }
        public string LastBackupPath { get; private set; }
        public bool SavedNeedsRestart { get; private set; }
        public bool Dirty { get { return !SameMap(Keys, saved); } }

        public static Dictionary<string, List<string>> Defaults
        {
            get
            {
                Dictionary<string, List<string>> d = NewMap();
                for (int i = 0; i < InputIds.Length; i++) d[InputIds[i]] = new List<string>(new string[] { DefaultNames[i] });
                return d;
            }
        }

        public BindingStore(string configPath, string backupDir)
        {
            if (String.IsNullOrWhiteSpace(configPath)) throw new ArgumentException("Не указан файл назначений.", "configPath");
            if (String.IsNullOrWhiteSpace(backupDir)) throw new ArgumentException("Не указана папка резервных копий.", "backupDir");
            this.configPath = Path.GetFullPath(configPath);
            this.backupDir = Path.GetFullPath(backupDir);
            Reload();
        }

        private static Dictionary<string, List<string>> NewMap()
        {
            return new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        }

        private static Dictionary<string, List<string>> CopyMap(Dictionary<string, List<string>> source)
        {
            Dictionary<string, List<string>> copy = NewMap();
            foreach (string id in InputIds)
            {
                List<string> value;
                copy[id] = source != null && source.TryGetValue(id, out value) && value != null ? new List<string>(value) : new List<string>();
            }
            return copy;
        }

        private static bool SameList(List<string> a, List<string> b)
        {
            if (a == null || b == null) return a == b;
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (!String.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static bool SameMap(Dictionary<string, List<string>> a, Dictionary<string, List<string>> b)
        {
            if (a == null || b == null) return a == b;
            foreach (string id in InputIds)
            {
                List<string> av, bv;
                if (!a.TryGetValue(id, out av) || !b.TryGetValue(id, out bv) || !SameList(av, bv)) return false;
            }
            return true;
        }

        private static List<string> ParseNames(string value)
        {
            List<string> names = new List<string>();
            foreach (string part in value.Split(','))
            {
                string name = part.Trim();
                if (name.Length == 0 || Contains(names, name)) continue;
                names.Add(name);
                if (names.Count == 4) break;
            }
            return names;
        }

        private static Dictionary<string, List<string>> Parse(string text)
        {
            Dictionary<string, List<string>> d = Defaults;
            foreach (Match line in Lines.Matches(text))
            {
                Match m = KeyLine.Match(line.Groups[1].Value);
                if (m.Success && d.ContainsKey(m.Groups[1].Value)) d[m.Groups[1].Value] = ParseNames(m.Groups[2].Value);
            }
            return d;
        }

        public void Reload()
        {
            string text = File.Exists(configPath) ? File.ReadAllText(configPath) : String.Empty;
            Keys = Parse(text);
            saved = CopyMap(Keys);
            if (runtimeSnapshot == null) runtimeSnapshot = CopyMap(Keys);
            SavedNeedsRestart = HasRuntimeChanges();
        }

        public bool HasRuntimeChanges()
        {
            return !SameMap(Keys, runtimeSnapshot);
        }

        // Call only when the companion has observed a NEW game process start.
        public void MarkGameStarted()
        {
            // A new process reads the FILE, never an unsaved UI draft.
            runtimeSnapshot = Parse(File.Exists(configPath) ? File.ReadAllText(configPath) : String.Empty);
            SavedNeedsRestart = !SameMap(saved, runtimeSnapshot);
        }

        public string Primary(string id)
        {
            List<string> names;
            return id != null && Keys.TryGetValue(id, out names) && names != null && names.Count > 0 ? names[0] : "—";
        }

        public string DisplayKey(string sdl)
        {
            if (String.IsNullOrEmpty(sdl) || sdl == "—") return "—";
            switch (sdl.ToLowerInvariant())
            {
                case "return": return "Enter";
                case "space": return "Space";
                case "left shift": return "LShift";
                case "right shift": return "RShift";
                case "left ctrl": return "LCtrl";
                case "right ctrl": return "RCtrl";
                case "left alt": return "LAlt";
                case "right alt": return "RAlt";
                case "left gui": return "LWin";
                case "right gui": return "RWin";
                case "up": return "↑";
                case "down": return "↓";
                case "left": return "←";
                case "right": return "→";
                case "backspace": return "Backspace";
                case "pageup": return "PgUp";
                case "pagedown": return "PgDn";
                case "capslock": return "CapsLock";
                case "numlockclear":
                case "numlock": return "NumLock";
                case "scrolllock": return "ScrollLock";
                case "printscreen": return "PrtSc";
            }
            if (sdl.StartsWith("Keypad ", StringComparison.OrdinalIgnoreCase)) return "Num " + sdl.Substring(7);
            return sdl.Length == 1 ? sdl.ToUpperInvariant() : sdl;
        }

        public string LabelFor(string id)
        {
            switch ((id ?? String.Empty).ToLowerInvariant())
            {
                case "cross": return "Нога 1";
                case "circle": return "Нога 2";
                case "square": return "Рука 1";
                case "triangle": return "Рука 2";
                case "l1": return "Модификатор 1";
                case "r1": return "Модификатор 2";
                case "l2": return "Корпус / низ";
                case "r2": return "Блок";
                case "l3": return "Нажатие левого стика";
                case "r3": return "Смена стойки";
                case "options": return "Пауза";
                case "touchpad": return "Тачпад: слева";
                case "touchpad_right": return "Тачпад: справа";
                case "up": return "Жест: вверх";
                case "down": return "Жест: вниз";
                case "left": return "Жест: влево";
                case "right": return "Жест: вправо";
                case "move_up": return "Движение: вверх";
                case "move_down": return "Движение: вниз";
                case "move_left": return "Движение: влево";
                case "move_right": return "Движение: вправо";
                case "look_up": return "Правый стик: вверх";
                case "look_down": return "Правый стик: вниз";
                case "look_left": return "Правый стик: влево";
                case "look_right": return "Правый стик: вправо";
                default: return id ?? String.Empty;
            }
        }

        private static bool Contains(List<string> values, string value)
        {
            foreach (string s in values) if (String.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static int IndexOf(List<string> values, string value)
        {
            for (int i = 0; i < values.Count; i++) if (String.Equals(values[i], value, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static void RemoveAll(List<string> values, string value)
        {
            for (int i = values.Count - 1; i >= 0; i--) if (String.Equals(values[i], value, StringComparison.OrdinalIgnoreCase)) values.RemoveAt(i);
        }

        private List<string> CommonBodyAliases()
        {
            var result = new List<string>();
            List<string> first = Keys["l1"], second = Keys["l2"];
            if (first == null || second == null || first.Count == 0 || second.Count == 0) return result;
            for (int index = 1; index < first.Count; index++)
            {
                string key = first[index];
                if (IndexOf(second, key) < 1 || Contains(result, key) || String.Equals(key, first[0], StringComparison.OrdinalIgnoreCase) || String.Equals(key, second[0], StringComparison.OrdinalIgnoreCase)) continue;
                if (String.Equals(key, "F1", StringComparison.OrdinalIgnoreCase) || String.Equals(key, "Insert", StringComparison.OrdinalIgnoreCase)) continue;
                bool other = false;
                foreach (string id in InputIds) if (id != "l1" && id != "l2" && Contains(Keys[id], key)) other = true;
                if (!other) result.Add(key);
            }
            return result;
        }

        // Recognize only intentional secondary aliases shared by L1/L2 and
        // no other input. Primaries still describe each individual modifier.
        public string CommonBodyModifier { get { var names = CommonBodyAliases(); return names.Count == 0 ? "—" : names[0]; } }

        public AssignResult SetCommonBodyModifier(string sdl)
        {
            var result = new AssignResult(); sdl = (sdl ?? String.Empty).Trim();
            if (sdl == "—") sdl = String.Empty;
            if (sdl.IndexOfAny(new char[] { ',', '\r', '\n' }) >= 0 || String.Equals(sdl, "F1", StringComparison.OrdinalIgnoreCase) || String.Equals(sdl, "Insert", StringComparison.OrdinalIgnoreCase))
            { result.Message = "Нужна свободная клавиша; F1 и Insert зарезервированы."; return result; }
            List<string> owned = CommonBodyAliases();
            if (sdl.Length > 0)
            {
                if (Keys["l1"].Count == 0 || Keys["l2"].Count == 0) { result.Message = "Сначала назначь отдельные модификаторы головы и корпуса."; return result; }
                foreach (string id in InputIds) if (Contains(Keys[id], sdl) && !((id == "l1" || id == "l2") && Contains(owned, sdl)))
                { result.Message = "Эта клавиша уже назначена. Выбери свободную."; return result; }
                if (owned.Count == 1 && String.Equals(owned[0], sdl, StringComparison.OrdinalIgnoreCase)) { result.Success = true; result.Message = "Модификатор уже назначен."; return result; }
            }
            var before = CopyMap(Keys); var next = CopyMap(Keys);
            foreach (string id in new[] { "l1", "l2" })
            {
                foreach (string key in owned) RemoveAll(next[id], key);
                if (sdl.Length > 0)
                {
                    if (next[id].Count >= 4) { result.Message = "У модификатора уже четыре клавиши. Освободи дополнительное назначение."; return result; }
                    next[id].Insert(1, sdl);
                }
            }
            Keys = next;
            foreach (string id in new[] { "l1", "l2" }) if (!SameList(before[id], next[id])) result.ChangedIds.Add(id);
            result.Success = true; result.Changed = result.ChangedIds.Count > 0;
            result.Message = sdl.Length == 0 ? "Быстрый модификатор убран. Отдельные клавиши сохранены." : "Хуки в корпус: держи [" + DisplayKey(sdl) + "] и коротко нажми удар. Сохрани и перезапусти игру.";
            return result;
        }

        public string[] ModifierKeyNames(IEnumerable<string> ids)
        {
            var inputs = new List<string>(); foreach (string id in ids) if (!Contains(inputs, id)) inputs.Add(id);
            string combined = CommonBodyModifier;
            bool collapse = inputs.Contains("l1") && inputs.Contains("l2") && combined != "—";
            var result = new List<string>();
            foreach (string id in inputs)
            {
                if (!Keys.ContainsKey(id)) throw new ArgumentException("Неизвестный модификатор: " + id);
                string key = "—";
                if (collapse && (id == "l1" || id == "l2")) key = combined;
                else foreach (string candidate in Keys[id])
                {
                    bool shared = false;
                    foreach (string other in InputIds) if (other != id && Contains(Keys[other], candidate)) shared = true;
                    if (!shared) { key = candidate; break; }
                }
                if (!Contains(result, key)) result.Add(key);
            }
            return result.ToArray();
        }

        public AssignResult Assign(string id, string sdl)
        {
            AssignResult result = new AssignResult();
            if (id == null || !Keys.ContainsKey(id)) { result.Message = "Неизвестное действие."; return result; }
            sdl = (sdl ?? String.Empty).Trim();
            if (sdl.Length == 0 || sdl.IndexOfAny(new char[] { ',', '\r', '\n' }) >= 0)
            {
                result.Message = "Нужна одна корректная клавиша SDL.";
                return result;
            }
            if (String.Equals(sdl, CommonBodyModifier, StringComparison.OrdinalIgnoreCase))
            { result.Message = "Эта клавиша — общий модификатор. Измени её в строке «Хуки в корпус»."; return result; }

            Dictionary<string, List<string>> before = CopyMap(Keys);
            List<string> original = Keys[id] ?? new List<string>();
            string oldPrimary = original.Count > 0 ? original[0] : null;
            bool alreadyHere = Contains(original, sdl);
            List<string> replacement = new List<string>();
            replacement.Add(sdl);
            // Promoting an existing alias preserves all aliases. Assigning a NEW
            // primary frees the old primary for a conflict swap, preserving slots 2..4.
            for (int i = alreadyHere ? 0 : 1; i < original.Count; i++)
                if (!Contains(replacement, original[i]) && replacement.Count < 4) replacement.Add(original[i]);
            Keys[id] = replacement;

            bool primaryAvailable = !alreadyHere && oldPrimary != null && !String.Equals(oldPrimary, sdl, StringComparison.OrdinalIgnoreCase);
            string swapId = null;
            foreach (string otherId in InputIds)
            {
                if (String.Equals(otherId, id, StringComparison.OrdinalIgnoreCase)) continue;
                List<string> list = Keys[otherId];
                int position = IndexOf(list, sdl);
                if (position < 0) continue;
                RemoveAll(list, sdl);
                if (primaryAvailable)
                {
                    bool usedElsewhere = false;
                    foreach (string candidate in InputIds)
                        if (!String.Equals(candidate, id, StringComparison.OrdinalIgnoreCase) && !String.Equals(candidate, otherId, StringComparison.OrdinalIgnoreCase) && Contains(Keys[candidate], oldPrimary)) usedElsewhere = true;
                    if (!usedElsewhere && !Contains(list, oldPrimary))
                    {
                        list.Insert(Math.Min(position, list.Count), oldPrimary);
                        result.Swapped = true;
                        swapId = otherId;
                        primaryAvailable = false;
                    }
                }
            }

            foreach (string input in InputIds) if (!SameList(before[input], Keys[input])) result.ChangedIds.Add(input);
            result.Success = true;
            result.Changed = result.ChangedIds.Count > 0;
            if (!result.Changed) result.Message = "Эта клавиша уже назначена.";
            else if (result.Swapped) result.Message = LabelFor(id) + " → " + DisplayKey(sdl) + "; " + LabelFor(swapId) + " → " + DisplayKey(oldPrimary) + ".";
            else result.Message = LabelFor(id) + " → " + DisplayKey(sdl) + ".";
            return result;
        }

        public void ResetDefaults()
        {
            Keys = Defaults;
        }

        private static string Serialize(string text, Dictionary<string, List<string>> map)
        {
            StringBuilder output = new StringBuilder(text.Length + 700);
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string newline = text.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";
            foreach (Match line in Lines.Matches(text))
            {
                if (line.Length == 0) continue;
                string body = line.Groups[1].Value;
                string ending = line.Groups[2].Value;
                Match m = KeyLine.Match(body);
                if (m.Success && map.ContainsKey(m.Groups[1].Value))
                {
                    string id = m.Groups[1].Value;
                    output.Append("key.").Append(id).Append('=').Append(String.Join(",", map[id].ToArray()));
                    seen.Add(id);
                }
                else output.Append(body);
                output.Append(ending);
            }
            foreach (string id in InputIds)
            {
                if (seen.Contains(id)) continue;
                if (output.Length > 0 && output[output.Length - 1] != '\n' && output[output.Length - 1] != '\r') output.Append(newline);
                output.Append("key.").Append(id).Append('=').Append(String.Join(",", map[id].ToArray())).Append(newline);
            }
            return output.ToString();
        }

        public void Save()
        {
            string intendedBodyModifier = CommonBodyModifier;
            var pendingMap = CopyMap(Keys);
            byte[] priorBytes = File.Exists(configPath) ? File.ReadAllBytes(configPath) : new byte[0];
            bool bom = priorBytes.Length >= 3 && priorBytes[0] == 0xef && priorBytes[1] == 0xbb && priorBytes[2] == 0xbf;
            string freshText = File.Exists(configPath) ? File.ReadAllText(configPath) : String.Empty;
            Dictionary<string, List<string>> fresh = Parse(freshText);
            // If another program changed an untouched key since Reload, preserve
            // that change instead of restoring the companion's older snapshot.
            foreach (string id in InputIds) if (SameList(Keys[id], saved[id])) Keys[id] = new List<string>(fresh[id]);
            if (intendedBodyModifier != "—" && !String.Equals(CommonBodyModifier, intendedBodyModifier, StringComparison.OrdinalIgnoreCase))
            { Keys = pendingMap; throw new InvalidOperationException("Клавишу общего модификатора назначили другому действию. Выбери свободную клавишу или перечитай файл."); }
            string nextText = Serialize(freshText, Keys);
            string parent = Path.GetDirectoryName(configPath);
            Directory.CreateDirectory(parent);
            Directory.CreateDirectory(backupDir);
            string temporary = Path.Combine(parent, "." + Path.GetFileName(configPath) + ".hud-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temporary, nextText, new UTF8Encoding(bom));
                if (File.Exists(configPath))
                {
                    LastBackupPath = Path.Combine(backupDir, Path.GetFileName(configPath) + "." + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".bak");
                    // A separate backup copy supports backup directories on
                    // another volume. The final replacement stays atomic.
                    File.Copy(configPath, LastBackupPath, false);
                    File.Replace(temporary, configPath, null, true);
                }
                else File.Move(temporary, configPath);
                saved = CopyMap(Keys);
                SavedNeedsRestart = HasRuntimeChanges();
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        // Converts the PHYSICAL Windows scan code first, so Cyrillic layout and
        // NumLock do not change which physical key is bound. No SendInput/hook.
        public static string FromWindowsKey(int vk, int scan, bool extended)
        {
            scan = scan & 0xff;
            if (scan >= 0x02 && scan <= 0x0b) return scan == 0x0b ? "0" : (scan - 1).ToString(CultureInfo.InvariantCulture);
            if (scan >= 0x3b && scan <= 0x44) return "F" + (scan - 0x3a).ToString(CultureInfo.InvariantCulture);
            switch (scan)
            {
                case 0x01: return "Escape";
                case 0x0c: return "-";
                case 0x0d: return "=";
                case 0x0e: return "Backspace";
                case 0x0f: return "Tab";
                case 0x10: return "Q";
                case 0x11: return "W";
                case 0x12: return "E";
                case 0x13: return "R";
                case 0x14: return "T";
                case 0x15: return "Y";
                case 0x16: return "U";
                case 0x17: return "I";
                case 0x18: return "O";
                case 0x19: return "P";
                case 0x1a: return "[";
                case 0x1b: return "]";
                case 0x1c: return extended ? "Keypad Enter" : "Return";
                case 0x1d: return extended ? "Right Ctrl" : "Left Ctrl";
                case 0x1e: return "A";
                case 0x1f: return "S";
                case 0x20: return "D";
                case 0x21: return "F";
                case 0x22: return "G";
                case 0x23: return "H";
                case 0x24: return "J";
                case 0x25: return "K";
                case 0x26: return "L";
                case 0x27: return ";";
                case 0x28: return "'";
                case 0x29: return "`";
                case 0x2a: return "Left Shift";
                case 0x2b: return "\\";
                case 0x2c: return "Z";
                case 0x2d: return "X";
                case 0x2e: return "C";
                case 0x2f: return "V";
                case 0x30: return "B";
                case 0x31: return "N";
                case 0x32: return "M";
                case 0x33: return ",";
                case 0x34: return ".";
                case 0x35: return extended ? "Keypad /" : "/";
                case 0x36: return "Right Shift";
                case 0x37: return extended ? "PrintScreen" : "Keypad *";
                case 0x38: return extended ? "Right Alt" : "Left Alt";
                case 0x39: return "Space";
                case 0x3a: return "CapsLock";
                case 0x45: return vk == 0x13 ? "Pause" : "Numlock";
                case 0x46: return "ScrollLock";
                case 0x47: return extended ? "Home" : "Keypad 7";
                case 0x48: return extended ? "Up" : "Keypad 8";
                case 0x49: return extended ? "PageUp" : "Keypad 9";
                case 0x4a: return "Keypad -";
                case 0x4b: return extended ? "Left" : "Keypad 4";
                case 0x4c: return "Keypad 5";
                case 0x4d: return extended ? "Right" : "Keypad 6";
                case 0x4e: return "Keypad +";
                case 0x4f: return extended ? "End" : "Keypad 1";
                case 0x50: return extended ? "Down" : "Keypad 2";
                case 0x51: return extended ? "PageDown" : "Keypad 3";
                case 0x52: return extended ? "Insert" : "Keypad 0";
                case 0x53: return extended ? "Delete" : "Keypad .";
                case 0x56: return "NonUSBackslash";
                case 0x57: return "F11";
                case 0x58: return "F12";
            }
            if (vk >= 0x41 && vk <= 0x5a) return ((char)vk).ToString();
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x60 && vk <= 0x69) return "Keypad " + (vk - 0x60).ToString(CultureInfo.InvariantCulture);
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6f).ToString(CultureInfo.InvariantCulture);
            switch (vk)
            {
                case 0x08: return "Backspace";
                case 0x09: return "Tab";
                case 0x0d: return "Return";
                case 0x10: case 0xa0: return "Left Shift";
                case 0xa1: return "Right Shift";
                case 0x11: case 0xa2: return "Left Ctrl";
                case 0xa3: return "Right Ctrl";
                case 0x12: case 0xa4: return "Left Alt";
                case 0xa5: return "Right Alt";
                case 0x13: return "Pause";
                case 0x14: return "CapsLock";
                case 0x1b: return "Escape";
                case 0x20: return "Space";
                case 0x21: return "PageUp";
                case 0x22: return "PageDown";
                case 0x23: return "End";
                case 0x24: return "Home";
                case 0x25: return "Left";
                case 0x26: return "Up";
                case 0x27: return "Right";
                case 0x28: return "Down";
                case 0x2c: return "PrintScreen";
                case 0x2d: return "Insert";
                case 0x2e: return "Delete";
                case 0x6a: return "Keypad *";
                case 0x6b: return "Keypad +";
                case 0x6d: return "Keypad -";
                case 0x6e: return "Keypad .";
                case 0x6f: return "Keypad /";
                case 0x90: return "Numlock";
                case 0x91: return "ScrollLock";
                case 0xba: return ";";
                case 0xbb: return "=";
                case 0xbc: return ",";
                case 0xbd: return "-";
                case 0xbe: return ".";
                case 0xbf: return "/";
                case 0xc0: return "`";
                case 0xdb: return "[";
                case 0xdc: return "\\";
                case 0xdd: return "]";
                case 0xde: return "'";
            }
            return null;
        }

        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException("BindingStore self-test failed: " + description);
        }

        public static string SelfTest(string scratchDir)
        {
            string folder = Path.Combine(Path.GetFullPath(scratchDir), "bindingstore-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string fake = Path.Combine(folder, "fake-bbport.ini");
            string backups = Path.Combine(folder, "backups");
            const string text = "# Keep this comment exactly\r\nshow_fps=1\r\nunknown_setting=Привет\r\nkey.unrecognized=NeverChange\r\nkey.square=E,Keypad 1\r\nkey.r2=F\r\nkey.look_right=\r\n";
            File.WriteAllText(fake, text, new UTF8Encoding(true));
            BindingStore store = new BindingStore(fake, backups);
            Check(Defaults.Count == 25 && store.Keys.Count == 25, "25 inputs");
            Check(!store.Dirty && !store.HasRuntimeChanges(), "initial state");
            Check(store.Keys["square"].Count == 2, "aliases loaded");
            Check(store.Keys["look_right"].Count == 0, "explicit empty stays unbound");
            AssignResult change = store.Assign("square", "F");
            Check(change.Success && change.Changed && change.Swapped, "conflict swapped");
            Check(store.Primary("square") == "F" && store.Primary("r2") == "E", "primary swap values");
            Check(Contains(store.Keys["square"], "Keypad 1"), "alias preserved");
            Check(store.Dirty && store.HasRuntimeChanges(), "dirty runtime distinction");
            File.AppendAllText(fake, "fps_limit=123\r\nkey.l3=V\r\n", new UTF8Encoding(false));
            store.Save();
            string after = File.ReadAllText(fake);
            Check(after.Contains("# Keep this comment exactly\r\nshow_fps=1\r\nunknown_setting=Привет\r\nkey.unrecognized=NeverChange\r\n"), "unowned lines preserved");
            Check(after.Contains("fps_limit=123\r\n"), "latest non-key setting retained");
            Check(store.Primary("l3") == "V", "external untouched key retained");
            Check(!store.Dirty && store.SavedNeedsRestart, "saved but restart required");
            Check(File.Exists(store.LastBackupPath) && File.ReadAllText(store.LastBackupPath).Contains("fps_limit=123"), "timestamp backup of latest file");
            Check(Directory.GetFiles(folder, "*.tmp").Length == 0, "atomic temp cleaned");
            byte[] bytes = File.ReadAllBytes(fake);
            Check(bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf, "UTF8 BOM preserved");
            store.MarkGameStarted();
            Check(!store.HasRuntimeChanges() && !store.SavedNeedsRestart, "new runtime snapshot");
            store.ResetDefaults();
            Check(store.Dirty && store.Primary("square") == "E", "reset defaults marks dirty");
            Check(FromWindowsKey(0x41, 0x10, false) == "Q", "physical scancode wins over layout");
            Check(FromWindowsKey(0x0d, 0x1c, true) == "Keypad Enter", "numpad enter distinguished");
            Check(FromWindowsKey(0x11, 0x1d, true) == "Right Ctrl", "right modifier distinguished");
            Check(FromWindowsKey(0x24, 0x47, false) == "Keypad 7", "NumLock-independent key");
            return "PASS: 25 inputs; aliases; conflict swap; empty bindings; external changes; unknown settings/comments; UTF8 BOM; atomic replacement + timestamp backup; restart state; physical scan codes. Scratch: " + folder;
        }
    }
}
