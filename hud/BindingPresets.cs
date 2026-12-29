using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Ufc4Hud
{
    /// <summary>Applies an editable keyboard draft; never calls Save or sends input.</summary>
    public static class BindingPresets
    {
        public static string[] Ids { get { return new string[] { "numpad", "numpad_x" }; } }

        public static string Title(string presetId)
        {
            RequirePreset(presetId);
            return String.Equals(presetId, "numpad_x", StringComparison.OrdinalIgnoreCase) ? "Левая рука · X" : "NumPad · пальцы";
        }

        public static string Describe(string presetId)
        {
            RequirePreset(presetId);
            string modifiers = String.Equals(presetId, "numpad_x", StringComparison.OrdinalIgnoreCase)
                ? "Левый Ctrl — хуки и удары в голову. C — корпус. X — спецприёмы. Нижний блок: C + Пробел."
                : "Num3 — хуки и удары в голову. Num6 — корпус. NumEnter — спецприёмы. Нижний блок: Num6 + Пробел.";
            return "Для Конора в стойке левши. Включи NumLock.\n\n" +
                "Указательный: Num4 / Num1. Средний: Num5 / Num2.\n\n" + modifiers + "\n\n" +
                "WASD — движение. Пробел — блок головы. Q/E/R/F — направления уклонов. V — смена стойки. Основной Enter — пауза.\n\n" +
                "Сохрани назначения и перезапусти UFC 4. Переднюю и заднюю стороны F1 показывает для выбранной стойки.";
        }

        private static void RequirePreset(string presetId)
        {
            if (!String.Equals(presetId, "numpad", StringComparison.OrdinalIgnoreCase) && !String.Equals(presetId, "numpad_x", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Неизвестная раскладка: " + (presetId ?? "(не указана)"), "presetId");
        }

        public static Dictionary<string, string> GetMap(string presetId)
        {
            RequirePreset(presetId);
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { "move_up", "W" }, { "move_down", "S" }, { "move_left", "A" }, { "move_right", "D" },
                { "triangle", "Keypad 4" }, { "square", "Keypad 5" },
                { "circle", "Keypad 2" }, { "cross", "Keypad 1" },
                { "l1", "Keypad 3" }, { "l2", "Keypad 6" }, { "r1", "Keypad Enter" }, { "r2", "Space" },
                { "r3", "V" },
                { "look_left", "Q" }, { "look_up", "R" },
                { "look_right", "E" }, { "look_down", "F" }
            };
            if (String.Equals(presetId, "numpad_x", StringComparison.OrdinalIgnoreCase))
            { result["l1"] = "Left Ctrl"; result["l2"] = "C"; result["r1"] = "X"; }
            return result;
        }

        private static Dictionary<string, List<string>> Snapshot(BindingStore store)
        {
            Dictionary<string, List<string>> result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, List<string>> pair in store.Keys)
                result[pair.Key] = pair.Value == null ? null : new List<string>(pair.Value);
            return result;
        }

        private static bool Same(List<string> left, List<string> right)
        {
            if (left == null || right == null) return left == right;
            if (left.Count != right.Count) return false;
            for (int i = 0; i < left.Count; i++) if (!String.Equals(left[i], right[i], StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        public static string Apply(BindingStore store, string presetId)
        {
            if (store == null) throw new ArgumentNullException("store");
            Dictionary<string, string> target = GetMap(presetId);
            HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in target)
            {
                if (!store.Keys.ContainsKey(pair.Key)) throw new InvalidOperationException("В раскладке отсутствует действие: " + pair.Key);
                if (String.IsNullOrWhiteSpace(pair.Value) || !keys.Add(pair.Value)) throw new InvalidOperationException("Повторяющаяся клавиша в профиле: " + pair.Value);
                if (pair.Value == "F1" || pair.Value == "Insert" || pair.Value.IndexOfAny(new char[] { ',', '\r', '\n' }) >= 0) throw new InvalidOperationException("Недопустимая клавиша в профиле.");
            }
            // Assign() resolves collisions by swapping, including assignments
            // left over from an arbitrary existing layout. Keep all aliases
            // and unrelated actions unless they collide with a required key.
            Dictionary<string, List<string>> before = Snapshot(store);
            string shortcutNote = String.Empty;
            try
            {
                if (String.Equals(presetId, "numpad_x", StringComparison.OrdinalIgnoreCase)) store.SetCommonBodyModifier(String.Empty);
                foreach (string id in BindingStore.InputIds)
                {
                    string key;
                    if (!target.TryGetValue(id, out key)) continue;
                    AssignResult result = store.Assign(id, key);
                    if (!result.Success) throw new InvalidOperationException(result.Message);
                }
                foreach (KeyValuePair<string, string> pair in target)
                    if (!String.Equals(store.Primary(pair.Key), pair.Value, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Не удалось подготовить назначение: " + pair.Key);
                if (String.Equals(presetId, "numpad", StringComparison.OrdinalIgnoreCase) && store.CommonBodyModifier == "—")
                {
                    AssignResult shortcut = store.SetCommonBodyModifier("C");
                    if (!shortcut.Success) shortcutNote = " Быстрый модификатор не добавлен: " + shortcut.Message;
                }
            }
            catch
            {
                store.Keys.Clear();
                foreach (KeyValuePair<string, List<string>> pair in before)
                    store.Keys[pair.Key] = pair.Value == null ? null : new List<string>(pair.Value);
                throw;
            }
            List<string> changed = new List<string>();
            foreach (KeyValuePair<string, List<string>> pair in before)
            {
                List<string> current;
                if (!store.Keys.TryGetValue(pair.Key, out current) || !Same(pair.Value, current)) changed.Add(pair.Key);
            }
            if (changed.Count == 0) return "Раскладка «" + Title(presetId) + "» уже подготовлена." + shortcutNote;
            return "Подготовлена раскладка «" + Title(presetId) + "». Изменено назначений: " + changed.Count.ToString() + ". Сохрани и перезапусти UFC 4." + shortcutNote;
        }

        private static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("BindingPresets self-test: " + name);
        }

        public static string SelfTest(string scratchDir)
        {
            string folder = Path.Combine(Path.GetFullPath(scratchDir), "binding-presets-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "fake-bbport.ini");
            string text = "# scratch preset only\r\nshow_fps=1\r\noutput_res=2560x1440\r\nfps_unlocked=1\r\nunknown_option=KeepMe\r\nkey.square=E,H\r\nkey.triangle=Space\r\nkey.r2=Keypad 5\r\nkey.r3=Keypad 4\r\nkey.look_right=Keypad 1\r\n";
            File.WriteAllText(path, text, new UTF8Encoding(false));
            BindingStore store = new BindingStore(path, Path.Combine(folder, "backups"));
            string oldPause = store.Primary("options"), oldPad = store.Primary("touchpad"), oldDpad = store.Primary("up");
            string summary = Apply(store, "numpad");
            foreach (KeyValuePair<string, string> pair in GetMap("numpad")) Check(store.Primary(pair.Key) == pair.Value, "exact final map: " + pair.Key);
            Check(store.Keys["square"].Contains("H"), "nonconflicting alias preserved");
            Check(store.Primary("options") == oldPause && store.Primary("touchpad") == oldPad && store.Primary("up") == oldDpad, "unrelated extras preserved");
            Check(store.Dirty && summary.Contains("Подготовлена"), "draft marked changed");
            Check(File.ReadAllText(path) == text, "applying does not save file or graphics settings");
            Check(!Directory.Exists(Path.Combine(folder, "backups")), "no save / backup side effect");
            string second = Apply(store, "NUMPAD");
            Check(second.Contains("уже подготовлена"), "idempotent apply");
            Dictionary<string, List<string>> snapshot = Snapshot(store);
            bool rejected = false;
            try { Apply(store, "not-a-preset"); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "unknown preset rejected");
            foreach (KeyValuePair<string, List<string>> pair in snapshot) Check(Same(pair.Value, store.Keys[pair.Key]), "rejection did not mutate draft");
            Check(GetMap("numpad").Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() == GetMap("numpad").Count, "target keys unique");
            Check(GetMap("numpad")["r2"] == "Space" && GetMap("numpad")["look_left"] == "Q" && GetMap("numpad")["look_right"] == "E" && GetMap("numpad")["look_up"] == "R" && GetMap("numpad")["look_down"] == "F", "left-hand defense layout");
            Check(GetMap("numpad")["l1"] == "Keypad 3" && GetMap("numpad")["l2"] == "Keypad 6" && GetMap("numpad")["r1"] == "Keypad Enter", "requested Num3 head modifier");
            Apply(store, "numpad_x");
            Check(store.Primary("l1") == "Left Ctrl" && store.Primary("l2") == "C" && store.Primary("r1") == "X", "minimal alternative restores its modifiers");
            Check(store.Primary("options") == oldPause && store.Primary("touchpad") == oldPad && store.Primary("up") == oldDpad, "alternative preserved extras");
            Check(store.Keys["square"].Contains("H"), "alternative preserved alias");
            Apply(store, "numpad");
            foreach (KeyValuePair<string, string> pair in GetMap("numpad")) Check(store.Primary(pair.Key) == pair.Value, "round-trip final map: " + pair.Key);
            Check(File.ReadAllText(path) == text, "profile round trip never saves");
            Check(GetMap("numpad_x").Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() == GetMap("numpad_x").Count, "alternative targets unique");
            return "PASS: two exact 17-action NumPad profiles; right-hand3/6/Enter and left-hand X alternative; collision swaps; aliases and extras; unique targets; idempotent; invalid rejection; round-trip; no settings saved. Scratch: " + folder;
        }
    }
}
