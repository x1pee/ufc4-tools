using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Ufc4Hud
{
    // An input reference does not assert that a fighter owns the move.
    // The fighter-specific card record must establish availability separately.
    public sealed class ComboActionRef
    {
        public string action_id;
        public int variant_index;
    }

    public sealed class ComboInputStep
    {
        public string ActionId;
        public string Title;
        public int VariantIndex;
        public string[] ModifierKeys;
        public string[] StrikeKeys;
        public bool StrikeHeld;
        public bool ReleaseAfterStep;
        public string Press;
        public bool SimultaneousStrike { get { return StrikeKeys != null && StrikeKeys.Length > 1; } }
    }

    // Pure input model for a short, pictured sequence. No input, IO or save.
    public static class ComboInputFormatter
    {
        static string Map(string id, bool dependent, bool southpaw)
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

        static string Label(string id, bool dependent, bool southpaw, BindingStore store)
        {
            string mapped = Map(id, dependent, southpaw);
            if (!store.Keys.ContainsKey(mapped)) throw new InvalidOperationException("Неизвестное назначение: " + mapped);
            string label = store.DisplayKey(store.Primary(mapped));
            return label == "Space" ? "Пробел" : label;
        }

        public static ComboInputStep FromMove(Move move, int variantIndex, BindingStore store, bool southpaw)
        {
            if (move == null) throw new ArgumentNullException("move");
            if (store == null) throw new ArgumentNullException("store");
            if (move.variants == null || variantIndex < 0 || variantIndex >= move.variants.Length) throw new ArgumentOutOfRangeException("variantIndex");
            Variant variant = move.variants[variantIndex];
            if (variant == null || variant.tokens == null || variant.tokens.Length == 0) throw new InvalidOperationException("У приёма нет ввода: " + move.id);
            string[] tokens = variant.tokens.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var held = new HashSet<string>(variant.hold ?? new string[0], StringComparer.OrdinalIgnoreCase);
            if (held.Any(id => !tokens.Contains(id, StringComparer.OrdinalIgnoreCase))) throw new InvalidOperationException("Удерживаемая клавиша отсутствует во вводе: " + move.id);
            return new ComboInputStep {
                ActionId = move.id, Title = move.label, VariantIndex = variantIndex,
                ModifierKeys = store.ModifierKeyNames(tokens.Where(held.Contains).Select(id => Map(id, move.stance_dependent, southpaw))).Select(key => store.DisplayKey(key) == "Space" ? "Пробел" : store.DisplayKey(key)).ToArray(),
                StrikeKeys = tokens.Where(id => !held.Contains(id)).Select(id => Label(id, move.stance_dependent, southpaw, store)).Distinct().ToArray(),
                StrikeHeld = String.Equals(variant.press, "hold", StringComparison.OrdinalIgnoreCase),
                Press = String.IsNullOrWhiteSpace(variant.press) ? "tap" : variant.press.ToLowerInvariant(),
                ReleaseAfterStep = true
            };
        }

        public static ComboInputStep[] Build(Catalog catalog, ComboActionRef[] actions, BindingStore store, bool southpaw)
        {
            if (catalog == null || catalog.actions == null) throw new ArgumentNullException("catalog");
            if (actions == null || actions.Length < 1 || actions.Length > 3) throw new ArgumentException("Нужно от одного до трёх шагов.", "actions");
            var lookup = catalog.actions.ToDictionary(move => move.id, StringComparer.OrdinalIgnoreCase);
            var result = new List<ComboInputStep>();
            foreach (ComboActionRef action in actions)
            {
                Move move;
                if (action == null || String.IsNullOrWhiteSpace(action.action_id) || !lookup.TryGetValue(action.action_id, out move)) throw new InvalidOperationException("Приём для связки не найден");
                result.Add(FromMove(move, action.variant_index, store, southpaw));
            }
            return result.ToArray();
        }

        public static ComboInputStep[] Build(Catalog catalog, string[] actionIds, BindingStore store, bool southpaw)
        {
            if (actionIds == null) throw new ArgumentNullException("actionIds");
            return Build(catalog, actionIds.Select(id => new ComboActionRef { action_id = id }).ToArray(), store, southpaw);
        }

        static string Keys(string[] keys)
        {
            return String.Join(" + ", keys.Select(key => "[" + key + "]").ToArray());
        }

        // For AccessibleDescription or a compact debug view; drawing can use
        // the separate key arrays and their hold/tap colors directly.
        public static string Summary(ComboInputStep[] steps)
        {
            if (steps == null) throw new ArgumentNullException("steps");
            var result = new List<string>();
            for (int index = 0; index < steps.Length; index++)
            {
                ComboInputStep step = steps[index];
                string held = step.ModifierKeys.Length == 0 ? "" : "держи " + Keys(step.ModifierKeys);
                string strike = step.StrikeKeys.Length == 0 ? "" : (step.StrikeHeld ? "держи " : "нажми ") + Keys(step.StrikeKeys) + (step.SimultaneousStrike ? " вместе" : "");
                string input = held + (held.Length > 0 && strike.Length > 0 ? "; не отпуская, " : "") + strike;
                result.Add((index + 1) + ". " + step.Title + ": " + input + (step.ReleaseAfterStep ? "; отпусти" : ""));
            }
            return String.Join(" → ", result.ToArray());
        }

        public static string SelfTest(Catalog catalog, string scratchDir)
        {
            string fake = Path.Combine(scratchDir, "combo-input-never-saved.ini");
            if (File.Exists(fake)) throw new InvalidOperationException("Use a new scratch path for the input formatter test");
            var store = new BindingStore(fake, Path.Combine(scratchDir, "backups"));
            store.Assign("triangle", "Keypad 4"); store.Assign("square", "Keypad 5");
            store.Assign("circle", "Keypad 2"); store.Assign("cross", "Keypad 1");
            store.Assign("l1", "Left Ctrl"); store.Assign("l2", "C"); store.Assign("r1", "Keypad +"); store.Assign("r2", "Space");
            ComboInputStep[] body = Build(catalog, new[] { "jab", "body_cross" }, store, true);
            Check(body[0].ModifierKeys.Length == 0 && body[0].StrikeKeys.SequenceEqual(new[] { "Num 4" }) && !body[0].StrikeHeld, "jab tap");
            Check(body[1].ModifierKeys.SequenceEqual(new[] { "C" }) && body[1].StrikeKeys.SequenceEqual(new[] { "Num 5" }) && !body[1].StrikeHeld, "body modifier then tap");
            ComboInputStep[] hook = Build(catalog, new[] { "jab", "cross_punch", "lead_hook" }, store, true);
            Check(hook[2].ModifierKeys.SequenceEqual(new[] { "LCtrl" }) && hook[2].StrikeKeys.SequenceEqual(new[] { "Num 4" }) && !hook[2].StrikeHeld, "third step modifier");
            Check(hook.All(step => step.ReleaseAfterStep), "release between steps");
            ComboInputStep[] upper = Build(catalog, new[] { "rear_uppercut", "cross_punch" }, store, true);
            Check(upper[0].SimultaneousStrike && upper[0].StrikeKeys.SequenceEqual(new[] { "Num 5", "Num 1" }) && !upper[0].StrikeHeld, "simultaneous strike chord");
            Move synthetic = new Move { id = "synthetic_hold", label = "Synthetic", stance_dependent = true, variants = new[] { new Variant { tokens = new[] { "l1", "r1", "square" }, hold = new[] { "l1", "r1" }, press = "hold" } } };
            ComboInputStep held = FromMove(synthetic, 0, store, true);
            Check(held.ModifierKeys.SequenceEqual(new[] { "LCtrl", "Num +" }) && held.StrikeKeys.SequenceEqual(new[] { "Num 4" }) && held.StrikeHeld, "hold attack does not move modifiers into strike");
            store.Assign("triangle", "H");
            Check(Build(catalog, new[] { "jab", "body_cross" }, store, true)[0].StrikeKeys[0] == "H", "dynamic rebind");
            Check(Build(catalog, new[] { "jab", "body_cross" }, store, false)[0].StrikeKeys[0] == "Num 5", "orthodox mapping");
            ComboInputStep block = FromMove(catalog.actions.First(move => move.id == "block_high"), 0, store, true);
            Check(block.ModifierKeys.SequenceEqual(new[] { "Пробел" }) && block.StrikeKeys.Length == 0, "pure block");
            Check(!File.Exists(fake), "no config writes");
            return "ComboInputFormatter PASS: per-step modifiers, tap/held strikes, simultaneous chords, release between steps, dynamic keys/stance; no fighter availability assertion, no file writes.";
        }

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException("ComboInputFormatter: " + label);
        }
    }
}
