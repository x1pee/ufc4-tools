using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Ufc4Hud
{
    /// <summary>Human instructions only. Does not send input or save game settings.</summary>
    public static class InputExplainer
    {
        private static string Map(string id, bool dependent, bool southpaw)
        {
            if (!dependent || !southpaw) return id;
            switch (id)
            {
                case "square": return "triangle";
                case "triangle": return "square";
                case "cross": return "circle";
                case "circle": return "cross";
                default: return id;
            }
        }

        private static string KeyName(string id, BindingStore store)
        {
            return "[" + store.DisplayKey(store.Primary(id)) + "]";
        }

        private static List<string> Unique(IEnumerable<string> values)
        {
            List<string> result = new List<string>();
            foreach (string value in values)
                if (!String.IsNullOrEmpty(value) && !result.Contains(value)) result.Add(value);
            return result;
        }

        private static string Join(IEnumerable<string> values)
        {
            List<string> list = Unique(values);
            if (list.Count == 0) return String.Empty;
            if (list.Count == 1) return list[0];
            if (list.Count == 2) return list[0] + " и " + list[1];
            return String.Join(", ", list.Take(list.Count - 1).ToArray()) + " и " + list[list.Count - 1];
        }

        private static string Together(List<string> names)
        {
            return names.Count > 1 ? " одновременно" : String.Empty;
        }

        private static string Note(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) return String.Empty;
            return "\nПодсказка: " + text.Trim();
        }

        private static string Unbound(IEnumerable<string> ids, BindingStore store)
        {
            List<string> missing = new List<string>();
            foreach (string id in ids.Distinct())
            {
                if (!store.Keys.ContainsKey(id)) missing.Add(id);
                else if (store.Primary(id) == "—") missing.Add(store.LabelFor(id));
            }
            return missing.Count == 0 ? null : "Сначала назначь клавишу для: " + String.Join(", ", missing.ToArray()) + ".";
        }

        public static string ExplainVariant(Variant v, bool stanceDependent, bool southpaw, BindingStore store)
        {
            if (store == null) throw new ArgumentNullException("store");
            if (v == null || v.tokens == null || v.tokens.Length == 0) return "Для этого действия нет отдельного клавиатурного ввода.";
            string[] tokens = v.tokens.Select(t => Map(t, stanceDependent, southpaw)).ToArray();
            HashSet<string> heldIds = new HashSet<string>((v.hold ?? new string[0]).Select(t => Map(t, stanceDependent, southpaw)));
            string unbound = Unbound(tokens, store);
            if (unbound != null) return unbound + Note(v.note);
            List<string> modifiers = Unique(store.ModifierKeyNames(tokens.Where(t => heldIds.Contains(t))).Select(key => "[" + store.DisplayKey(key) + "]"));
            if (modifiers.Contains("[—]")) return "Сначала назначь отдельную клавишу для нужного модификатора.";
            List<string> pressed = Unique(tokens.Where(t => !heldIds.Contains(t)).Select(t => KeyName(t, store)));
            string press = (v.press ?? "tap").ToLowerInvariant();
            StringBuilder s = new StringBuilder();

            if (pressed.Count == 0)
            {
                if (press == "timed") s.Append("В момент атаки зажми ").Append(Join(modifiers)).Append(Together(modifiers)).Append('.');
                else s.Append("Держи ").Append(Join(modifiers));
                if (press != "timed") s.Append(tokens.Contains("r2") ? ", пока защищаешься." : ", пока выполняешь действие.");
                s.Append(" Затем отпусти ").Append(Join(modifiers)).Append('.');
                return s.ToString() + Note(v.note);
            }

            if (modifiers.Count > 0)
            {
                s.Append("Зажми ").Append(Join(modifiers)).Append('.').Append(' ');
                s.Append(modifiers.Count == 1 ? "Не отпуская эту клавишу, " : "Не отпуская их, ");
            }
            if (press == "hold")
            {
                s.Append(modifiers.Count > 0 ? "зажми " : "Зажми ").Append(Join(pressed)).Append(Together(pressed));
                s.Append(" и удерживай для выполнения этого варианта приёма.");
            }
            else if (press == "timed")
            {
                s.Append(modifiers.Count > 0 ? "в момент атаки коротко нажми " : "В момент атаки коротко нажми ");
                s.Append(Join(pressed)).Append(Together(pressed)).Append('.');
            }
            else if (press == "move")
            {
                s.Append(modifiers.Count > 0 ? "нажми " : "Нажми ").Append(Join(pressed)).Append(Together(pressed));
                s.Append(" и держи, пока нужно это направление.");
            }
            else if (press == "analog")
            {
                s.Append(modifiers.Count > 0 ? "нажимай и отпускай " : "Нажимай и отпускай ").Append(Join(pressed)).Append(" по индикатору мини-игры.");
                s.Append(" На геймпаде здесь плавное усилие; клавиатура передаёт только дискретное нажатие и отпускание.");
            }
            else
            {
                s.Append(modifiers.Count > 0 ? "коротко нажми " : "Коротко нажми ").Append(Join(pressed)).Append(Together(pressed)).Append('.');
            }
            // Every action is a complete gesture. This makes sequential series
            // unambiguous and never asks the player to hold an old modifier.
            s.Append(" Затем отпусти ").Append(Join(pressed.Concat(modifiers))).Append('.');
            return s.ToString() + Note(v.note);
        }

        private static bool IsDirection(string id)
        {
            return id != null && (id.StartsWith("move_", StringComparison.Ordinal) || id.StartsWith("look_", StringComparison.Ordinal));
        }

        private static string Direction(string id)
        {
            if (id.EndsWith("_up", StringComparison.Ordinal)) return "вверх";
            if (id.EndsWith("_down", StringComparison.Ordinal)) return "вниз";
            if (id.EndsWith("_left", StringComparison.Ordinal)) return "влево";
            if (id.EndsWith("_right", StringComparison.Ordinal)) return "вправо";
            return id;
        }

        private static string SetKey(IEnumerable<string> ids)
        {
            return String.Join("|", ids.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }

        private static bool CanGroupDirections(Variant[] variants)
        {
            if (variants.Length < 2) return false;
            Variant first = variants[0];
            if (first == null) return false;
            string common = SetKey((first.tokens ?? new string[0]).Where(t => !IsDirection(t)));
            string holds = SetKey(first.hold ?? new string[0]);
            foreach (Variant v in variants)
            {
                if (v == null || (v.tokens ?? new string[0]).Count(IsDirection) != 1) return false;
                if (!String.Equals(v.press, first.press, StringComparison.OrdinalIgnoreCase)) return false;
                if (SetKey((v.tokens ?? new string[0]).Where(t => !IsDirection(t))) != common) return false;
                if (SetKey(v.hold ?? new string[0]) != holds) return false;
                // Direction keys themselves must be the changing input, not a
                // held modifier. Different notes remain in the per-choice list.
                if ((v.hold ?? new string[0]).Any(IsDirection)) return false;
            }
            return true;
        }

        private static string ExplainDirections(Variant[] variants, bool dependent, bool southpaw, BindingStore store)
        {
            List<string> rawCommon = (variants[0].tokens ?? new string[0]).Where(t => !IsDirection(t)).ToList();
            HashSet<string> held = new HashSet<string>(variants[0].hold ?? new string[0]);
            // If common input contains non-modifier buttons, use the full variant
            // wording rather than silently dropping those inputs.
            if (rawCommon.Any(t => !held.Contains(t))) return null;
            string unbound = Unbound(variants.SelectMany(v => v.tokens ?? new string[0]).Select(t => Map(t, dependent, southpaw)), store);
            if (unbound != null) return unbound;
            List<string> modifiers = Unique(store.ModifierKeyNames(rawCommon.Select(t => Map(t, dependent, southpaw))).Select(key => "[" + store.DisplayKey(key) + "]"));
            if (modifiers.Contains("[—]")) return "Сначала назначь отдельную клавишу для нужного модификатора.";
            StringBuilder s = new StringBuilder("Выбери одно направление: ");
            List<string> choices = new List<string>();
            bool sameNote = variants.All(v => String.Equals(v.note, variants[0].note, StringComparison.Ordinal));
            foreach (Variant v in variants)
            {
                string d = v.tokens.First(IsDirection);
                string choice = KeyName(Map(d, dependent, southpaw), store) + " — " + Direction(d);
                if (!sameNote && !String.IsNullOrWhiteSpace(v.note)) choice += " (" + v.note.Trim() + ")";
                choices.Add(choice);
            }
            s.Append(String.Join("; ", choices.ToArray())).Append('.').Append('\n');
            if (modifiers.Count > 0) s.Append("Зажми ").Append(Join(modifiers)).Append(". Не отпуская ").Append(modifiers.Count == 1 ? "эту клавишу, " : "их, ");
            string press = (variants[0].press ?? "move").ToLowerInvariant();
            if (press == "timed") s.Append(modifiers.Count > 0 ? "в момент атаки нажми клавишу нужного направления." : "В момент атаки нажми клавишу нужного направления.");
            else if (press == "tap") s.Append(modifiers.Count > 0 ? "коротко нажми клавишу выбранного направления." : "Коротко нажми клавишу выбранного направления.");
            else s.Append(modifiers.Count > 0 ? "нажми клавишу выбранного направления и держи её, пока выполняешь движение." : "Нажми клавишу выбранного направления и держи её, пока выполняешь движение.");
            s.Append(" Затем отпусти клавишу направления");
            if (modifiers.Count > 0) s.Append(" и ").Append(Join(modifiers));
            s.Append('.');
            if (sameNote) s.Append(Note(variants[0].note));
            return s.ToString();
        }

        public static string ExplainMove(Move move, bool southpaw, BindingStore store)
        {
            if (move == null) return "Приём не выбран.";
            return ExplainMove(move, move.stance_dependent, southpaw, store);
        }

        public static string ExplainMove(Move move, bool stanceDependent, bool southpaw, BindingStore store)
        {
            if (store == null) throw new ArgumentNullException("store");
            if (move == null) return "Приём не выбран.";
            Variant[] variants = move.variants ?? new Variant[0];
            string main = null;
            if (CanGroupDirections(variants)) main = ExplainDirections(variants, stanceDependent, southpaw, store);
            if (main == null)
            {
                if (variants.Length == 1) main = ExplainVariant(variants[0], stanceDependent, southpaw, store);
                else if (variants.Length == 0) main = "Для этого действия нет отдельного клавиатурного ввода.";
                else
                {
                    List<string> alternatives = new List<string>();
                    for (int i = 0; i < variants.Length; i++) alternatives.Add("Вариант " + (i + 1).ToString() + ": " + ExplainVariant(variants[i], stanceDependent, southpaw, store));
                    main = "Выбери один вариант; не выполняй их все одновременно.\n" + String.Join("\n\n", alternatives.ToArray());
                }
            }
            StringBuilder result = new StringBuilder(main);
            if (!String.IsNullOrWhiteSpace(move.notes)) result.Append("\nУсловие: ").Append(move.notes.Trim());
            if (move.fighter_dependent) result.Append("\nПриём должен быть доступен выбранному бойцу; проверь его список приёмов в игре.");
            if (move.needs_ingame_verification) result.Append("\nЭтот ввод нужно проверить в игре: в источнике есть неоднозначность.");
            return result.ToString();
        }

        public static string ExplainSequence(Move[] moves, bool southpaw, BindingStore store)
        {
            if (store == null) throw new ArgumentNullException("store");
            if (moves == null || moves.Length == 0) return "Серия не выбрана.";
            StringBuilder result = new StringBuilder("Выполняй шаги по очереди, а не одновременно. После каждого шага отпускай его клавиши и переходи к следующему.\n");
            for (int i = 0; i < moves.Length; i++)
            {
                Move move = moves[i];
                result.Append('\n').Append(i + 1).Append(". ").Append(move == null ? "Приём" : move.label).Append(": ");
                result.Append(ExplainMove(move, southpaw, store)).Append('\n');
            }
            return result.ToString().TrimEnd();
        }

        private static void Assert(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("InputExplainer self-test: " + name);
        }

        public static string SelfTest(string scratchDir)
        {
            string folder = Path.Combine(Path.GetFullPath(scratchDir), "input-explainer-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string fake = Path.Combine(folder, "fake-bbport.ini");
            File.WriteAllText(fake, "# scratch only\nshow_fps=1\n", new UTF8Encoding(false));
            BindingStore store = new BindingStore(fake, Path.Combine(folder, "backups"));
            Variant advanced = new Variant { tokens = new string[] { "l1", "r1", "triangle" }, hold = new string[] { "l1", "r1" }, press = "hold" };
            string hold = ExplainVariant(advanced, false, false, store);
            Assert(hold.Contains("Зажми [1] и [3]. Не отпуская их, зажми [Q]"), "hold strike distinct from held modifiers");
            Assert(hold.Contains("Затем отпусти [Q], [1] и [3]"), "all keys released at gesture end");
            Variant hook = new Variant { tokens = new string[] { "l1", "square" }, hold = new string[] { "l1" }, press = "tap" };
            string tap = ExplainVariant(hook, true, true, store);
            Assert(tap.Contains("Зажми [1]. Не отпуская эту клавишу, коротко нажми [Q]"), "modifier tap and southpaw mapping");
            Variant block = new Variant { tokens = new string[] { "r2" }, hold = new string[] { "r2" }, press = "hold" };
            Assert(ExplainVariant(block, false, true, store).Contains("Держи [F], пока защищаешься"), "pure block");
            store.Assign("r2", "G");
            Assert(ExplainVariant(block, false, true, store).Contains("Держи [G]"), "live dynamic binding");
            Variant upper = new Variant { tokens = new string[] { "square", "cross" }, hold = new string[0], press = "tap" };
            Assert(ExplainVariant(upper, true, true, store).Contains("[Q] и [LShift] одновременно"), "uppercut buttons simultaneous");
            Move jab = new Move { label = "Джеб", stance_dependent = true, variants = new Variant[] { new Variant { tokens = new string[] { "square" }, hold = new string[0], press = "tap" } } };
            Move straight = new Move { label = "Прямой", stance_dependent = true, variants = new Variant[] { new Variant { tokens = new string[] { "triangle" }, hold = new string[0], press = "tap" } } };
            string seq = ExplainSequence(new Move[] { jab, straight }, true, store);
            Assert(seq.Contains("1. Джеб:") && seq.Contains("2. Прямой:") && seq.Contains("по очереди") && seq.IndexOf("[Q]", StringComparison.Ordinal) < seq.IndexOf("[E]", StringComparison.Ordinal), "sequential series order");
            Move direction = new Move { label = "Уклон с блоком", variants = new Variant[] {
                new Variant { tokens = new string[] { "r2", "look_left" }, hold = new string[] { "r2" }, press = "move" },
                new Variant { tokens = new string[] { "r2", "look_right" }, hold = new string[] { "r2" }, press = "move" }
            } };
            string directions = ExplainMove(direction, false, store);
            Assert(directions.Contains("Выбери одно направление") && directions.Contains("[←] — влево") && directions.Contains("[→] — вправо"), "direction alternatives grouped");
            Variant analog = new Variant { tokens = new string[] { "l2" }, hold = new string[0], press = "analog" };
            Assert(ExplainVariant(analog, false, false, store).Contains("плавное усилие") && ExplainVariant(analog, false, false, store).Contains("дискретное"), "analog limitation explicit");
            Assert(File.ReadAllText(fake) == "# scratch only\nshow_fps=1\n", "does not save or modify config");
            return "PASS: modifier hold vs strike hold; tap instructions; pure block; dynamic bindings; southpaw; simultaneous uppercut; numbered sequential series; grouped direction alternatives; analog limits; scratch config untouched. Scratch: " + folder;
        }
    }
}
