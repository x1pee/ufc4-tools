using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Ufc4Hud
{
    public sealed class QuickActionsPanel : UserControl
    {
        internal sealed class Card
        {
            internal string Title, Tip, Pose;
            internal string[] Actions;
            internal int VariantIndex;
            internal bool LowKickAlternatives;
            internal Card(string title, string tip, string pose, params string[] actions)
            { Title = title; Tip = tip; Pose = pose; Actions = actions; }
        }
        internal sealed class InputLine
        {
            internal string Label;
            internal bool Hold, Sequential;
            internal string[] Keys;
            internal ComboInputStep[] Steps;
        }
        static readonly Color Ink = Color.FromArgb(34, 46, 55);
        static readonly Color Muted = Color.FromArgb(99, 109, 117);
        static readonly Color TapColor = Color.FromArgb(0, 112, 128);
        static readonly Color HoldColor = Color.FromArgb(153, 87, 25);
        static readonly string[] SectionNames = { "База", "Ноги", "Защита", "Связки", "Корпус", "Макгрегор" };
        readonly Catalog catalog;
        BindingStore store;
        bool southpaw = true;
        int section = 5;
        readonly FlowLayoutPanel selector = new FlowLayoutPanel();
        readonly TableLayoutPanel grid = new TableLayoutPanel();
        readonly List<Button> buttons = new List<Button>();
        readonly List<QuickCard> cards = new List<QuickCard>();
        readonly Dictionary<string, Move> moves;

        public QuickActionsPanel(Catalog catalog, BindingStore store)
        {
            if (catalog == null || catalog.actions == null) throw new ArgumentNullException("catalog");
            if (store == null) throw new ArgumentNullException("store");
            this.catalog = catalog; this.store = store;
            moves = catalog.actions.ToDictionary(m => m.id, StringComparer.OrdinalIgnoreCase);
            BackColor = Color.White; MinimumSize = new Size(1100, 550); Size = new Size(1320, 650);
            AutoScaleMode = AutoScaleMode.None;
            selector.Dock = DockStyle.Top; selector.Height = 56; selector.Padding = new Padding(10, 7, 0, 5);
            selector.WrapContents = false; selector.BackColor = Color.White;
            string[] labels = SectionNames;
            for (int index = 0; index < labels.Length; index++)
            {
                int selected = index;
                var button = new Button { Text = labels[index], Width = 144, Height = 39, Margin = new Padding(0, 0, 10, 0), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 12, FontStyle.Bold), Cursor = Cursors.Hand, UseVisualStyleBackColor = false };
                button.FlatAppearance.BorderSize = 1;
                button.Click += delegate { section = selected; Populate(); };
                selector.Controls.Add(button); buttons.Add(button);
            }
            grid.Dock = DockStyle.Fill; grid.BackColor = Color.White; grid.ColumnCount = 3; grid.RowCount = 2;
            grid.Padding = new Padding(3, 0, 3, 4);
            for (int column = 0; column < 3; column++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
            for (int row = 0; row < 2; row++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            Controls.Add(grid); Controls.Add(selector); Populate();
        }

        public void UpdateContext(BindingStore store, bool southpaw)
        {
            if (store == null) throw new ArgumentNullException("store");
            this.store = store; this.southpaw = southpaw;
            foreach (QuickCard card in cards) card.RefreshInputs();
        }

        public void SelectSection(int index)
        {
            if (index < 0 || index >= SectionNames.Length) throw new ArgumentOutOfRangeException("index");
            section = index; Populate();
        }

        static Card[] Section(int index)
        {
            if (index == 1) return new[] {
                new Card("Лоукик передней", "Икра: коротко. Бедро: держи.", "lowkick", "lead_leg_kick") { LowKickAlternatives = true },
                new Card("Лоукик задней", "Икра: коротко. Бедро: держи.", "lowkick", "rear_leg_kick") { LowKickAlternatives = true },
                new Card("В корпус передней", "С дальней дистанции", "bodykick", "lead_body_kick"),
                new Card("В корпус задней", "С дальней дистанции", "bodykick", "rear_body_kick"),
                new Card("В голову передней", "Ударную кнопку сразу отпусти", "headkick", "lead_head_kick"),
                new Card("В голову задней", "Ударную кнопку сразу отпусти", "headkick", "rear_head_kick") };
            if (index == 2) return new[] {
                new Card("Блок головы", "Держи, пока защищаешься", "highblock", "block_high"),
                new Card("Блок корпуса", "От ударов ниже головы", "lowblock", "block_low"),
                new Card("Уклон ←", "Короткое движение головой", "slipleft", "head_movement") { VariantIndex = 2 },
                new Card("Уклон →", "Короткое движение головой", "slipright", "head_movement") { VariantIndex = 3 },
                new Card("Уклон ↑", "Короткое движение головой", "slipup", "head_movement") { VariantIndex = 0 },
                new Card("Уклон ↓", "Короткое движение головой", "slipdown", "head_movement") { VariantIndex = 1 } };
            if (index == 3) return new[] {
                new Card("Джеб → прямой → хук", "Отпусти после каждого удара", "jab", "jab", "cross_punch", "lead_hook"),
                new Card("Джеб → корпус", "Отпусти после каждого удара", "bodycross", "jab", "body_cross"),
                new Card("Голова → корпус", "Отпусти после каждого удара", "headkick", "lead_head_kick", "rear_body_kick") };
            if (index == 4) return new[] {
                new Card("Джеб по корпусу", "Коротко нажми удар", "bodyjab", "body_jab"),
                new Card("Прямой по корпусу", "Коротко нажми удар", "bodycross", "body_cross"),
                new Card("Хук в корпус · передней", "Ударную кнопку сразу отпусти", "bodyhook", "body_lead_hook"),
                new Card("Хук в корпус · задней", "Ударную кнопку сразу отпусти", "bodyhook", "body_rear_hook"),
                new Card("Ногой передней", "Бей по корпусу", "bodykick", "lead_body_kick"),
                new Card("Ногой задней", "Бей по корпусу", "bodykick", "rear_body_kick") };
            if (index == 5) return new[] {
                new Card("Прыжковый кик · задней", "С дальней дистанции", "jumpkick", "conor_rear_jump_switch"),
                new Card("Прыжковый кик · передней", "С дальней дистанции", "jumpswitchkick", "conor_lead_jump_switch"),
                new Card("Торнадо · 360°", "Не бей вплотную", "tornado", "conor_tornado"),
                new Card("Кувырок · Rolling Thunder", "Риск при промахе", "rolling", "conor_rolling_thunder"),
                new Card("Колено в прыжке", "С ближней дистанции", "jumpknee", "conor_flying_knee"),
                new Card("Супермен · рукой", "С дальней дистанции", "jumppunch", "conor_superman") };
            return new[] {
                new Card("Джеб", "Проверяй дистанцию", "jab", "jab"),
                new Card("Прямой задней", "Следом за джебом", "cross", "cross_punch"),
                new Card("Хайкик", "Ударную кнопку сразу отпусти", "headkick", "rear_head_kick"),
                new Card("Прямой по корпусу", "Коротко нажми удар", "bodycross", "body_cross"),
                new Card("Блок головы", "Держи, пока защищаешься", "highblock", "block_high"),
                new Card("Блок корпуса", "От ударов ниже головы", "lowblock", "block_low") };
        }

        void Populate()
        {
            grid.SuspendLayout();
            foreach (QuickCard card in cards) card.Dispose();
            cards.Clear(); grid.Controls.Clear();
            Card[] definitions = Section(section);
            for (int index = 0; index < definitions.Length; index++)
            {
                var card = new QuickCard(this, definitions[index]);
                card.Dock = DockStyle.Fill; card.Margin = new Padding(8);
                cards.Add(card); grid.Controls.Add(card, index % 3, index / 3);
                if (section == 3) grid.SetRowSpan(card, 2);
            }
            for (int index = 0; index < buttons.Count; index++)
            {
                buttons[index].ForeColor = index == section ? TapColor : Ink;
                buttons[index].BackColor = index == section ? Color.FromArgb(237, 247, 248) : Color.White;
                buttons[index].FlatAppearance.BorderColor = index == section ? TapColor : Color.FromArgb(214, 220, 225);
            }
            grid.ResumeLayout();
        }

        static string Map(string id, bool dependent, bool southpaw)
        {
            if (!dependent || !southpaw) return id;
            switch (id) { case "square": return "triangle"; case "triangle": return "square"; case "cross": return "circle"; case "circle": return "cross"; default: return id; }
        }

        Move Find(string id)
        {
            Move result;
            if (!moves.TryGetValue(id, out result) || result.variants == null || result.variants.Length == 0) throw new InvalidOperationException("Нет приёма: " + id);
            return result;
        }

        List<InputLine> Lines(Card card, BindingStore bindings, bool stance)
        {
            var result = new List<InputLine>();
            if (card.Actions.Length > 1)
            {
                result.Add(new InputLine { Label = "По очереди", Keys = new string[0], Sequential = true, Steps = ComboInputFormatter.Build(catalog, card.Actions, bindings, stance) });
                return result;
            }
            Move action = Find(card.Actions[0]);
            if (card.LowKickAlternatives)
            {
                if (action.variants.Length < 2 || action.variants[0].press != "tap" || action.variants[1].press != "hold") throw new InvalidOperationException("Нет разделения икра/бедро");
                result.Add(new InputLine { Label = "Коротко · икра", Keys = action.variants[0].tokens.Select(t => Key(t, action, bindings, stance)).ToArray() });
                result.Add(new InputLine { Label = "Держи · бедро", Hold = true, Keys = action.variants[1].tokens.Select(t => Key(t, action, bindings, stance)).ToArray() });
                return result;
            }
            if (card.VariantIndex >= action.variants.Length) throw new InvalidOperationException("Нет варианта приёма");
            Variant input = action.variants[card.VariantIndex];
            var held = new HashSet<string>(input.hold ?? new string[0]);
            string[] modifiers = bindings.ModifierKeyNames(input.tokens.Where(t => held.Contains(t)).Select(t => Map(t, action.stance_dependent, stance))).Select(key => bindings.DisplayKey(key) == "Space" ? "Пробел" : bindings.DisplayKey(key)).ToArray();
            string[] strikes = input.tokens.Where(t => !held.Contains(t)).Select(t => Key(t, action, bindings, stance)).Distinct().ToArray();
            if (modifiers.Length > 0) result.Add(new InputLine { Label = modifiers.Length > 1 ? "Держи вместе" : "Держи", Keys = modifiers, Hold = true });
            if (strikes.Length > 0) result.Add(new InputLine { Label = input.press == "hold" ? strikes.Length > 1 ? "И держи вместе" : "И держи" : strikes.Length > 1 ? "Коротко вместе" : "Коротко", Keys = strikes, Hold = input.press == "hold" });
            return result;
        }

        static string Key(string id, Move move, BindingStore bindings, bool stance)
        {
            string mapped = Map(id, move.stance_dependent, stance);
            if (!bindings.Keys.ContainsKey(mapped)) throw new InvalidOperationException("Неизвестное назначение: " + mapped);
            string displayed = bindings.DisplayKey(bindings.Primary(mapped));
            return displayed == "Space" ? "Пробел" : displayed;
        }

        public string SelfCheck()
        {
            int count = 0;
            using (var image = new Bitmap(1100, 550))
            using (Graphics graphics = Graphics.FromImage(image))
            {
                for (int group = 0; group < SectionNames.Length; group++)
                {
                    Card[] definitions = Section(group);
                    if (definitions.Length > 6) throw new InvalidOperationException("Too many quick cards");
                    foreach (Card definition in definitions)
                    {
                        List<InputLine> lines = Lines(definition, store, southpaw);
                        if (lines.Count == 0 || lines.Count > 2) throw new InvalidOperationException("Quick card input overflow");
                        foreach (InputLine line in lines)
                        {
                            if (line.Sequential)
                            {
                                if (line.Steps == null || line.Steps.Length < 2 || line.Steps.Length > 3) throw new InvalidOperationException("Quick sequence step overflow");
                                foreach (ComboInputStep step in line.Steps)
                                {
                                    if (!step.ReleaseAfterStep) throw new InvalidOperationException("Sequence must release between steps");
                                    foreach (string[] keys in new[] { step.ModifierKeys, step.StrikeKeys })
                                    {
                                        if (keys.Length == 0) continue;
                                        using (var font = new Font("Segoe UI", QuickCard.KeyFontSize(graphics, keys, 172, false), FontStyle.Bold, GraphicsUnit.Pixel))
                                        {
                                            float measured = keys.Sum(k => Math.Max(53, graphics.MeasureString(k, font).Width + 17)) + Math.Max(0, keys.Length - 1) * 16;
                                            if (font.Size < 18 || measured > 172) throw new InvalidOperationException("Sequence key width overflow");
                                        }
                                    }
                                }
                                continue;
                            }
                            if (line.Keys.Length == 0) throw new InvalidOperationException("Empty quick input");
                            float available = line.Sequential ? 310 : 191;
                            float fontSize = QuickCard.KeyFontSize(graphics, line.Keys, available, line.Sequential);
                            using (var keyFont = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
                            {
                                float measured = line.Keys.Sum(k => Math.Max(53, graphics.MeasureString(k, keyFont).Width + 17)) + Math.Max(0, line.Keys.Length - 1) * (line.Sequential ? 25 : 16);
                                if (fontSize < 18 || measured > available) throw new InvalidOperationException("Quick keys overflow at minimum size");
                            }
                        }
                        count++;
                    }
                }
            }
            Card highKick = Section(0).First(c => c.Actions.Length == 1 && c.Actions[0] == "rear_head_kick");
            List<InputLine> kick = Lines(highKick, store, true);
            string expectedModifier = store.DisplayKey(store.Primary("l1"));
            string expectedStrike = store.DisplayKey(store.Primary("cross"));
            if (expectedModifier == "Space") expectedModifier = "Пробел";
            if (expectedStrike == "Space") expectedStrike = "Пробел";
            if (kick.Count != 2 || !kick[0].Hold || kick[1].Hold || kick[0].Keys[0] != expectedModifier || kick[1].Keys[0] != expectedStrike || kick[1].Label != "Коротко" || highKick.Tip != "Ударную кнопку сразу отпусти") throw new InvalidOperationException("Southpaw high kick hold/tap mismatch");
            Card low = Section(1)[0]; List<InputLine> lowLines = Lines(low, store, true);
            if (lowLines[0].Hold || !lowLines[1].Hold || lowLines[0].Keys[0] != lowLines[1].Keys[0]) throw new InvalidOperationException("Calf/thigh hold distinction lost");
            string fake = Path.Combine(Path.GetTempPath(), "ufc4-quick-check-" + Guid.NewGuid().ToString("N"), "bbport.ini");
            var clone = new BindingStore(fake, Path.GetDirectoryName(fake));
            clone.Assign("triangle", "F12");
            if (Lines(Section(0)[0], clone, true)[0].Keys[0] != "F12") throw new InvalidOperationException("Rebinding not dynamic");
            if (Lines(Section(0)[0], clone, false)[0].Keys[0] != clone.DisplayKey(clone.Primary("square"))) throw new InvalidOperationException("Orthodox mapping mismatch");
            clone.Assign("r2", "Space"); clone.Assign("l2", "C"); clone.Assign("l1", "Left Ctrl"); clone.Assign("r1", "Keypad +");
            clone.Assign("triangle", "Keypad 4"); clone.Assign("square", "Keypad 5"); clone.Assign("circle", "Keypad 2"); clone.Assign("cross", "Keypad 1");
            clone.Assign("look_left", "Q"); clone.Assign("look_right", "E"); clone.Assign("look_up", "R"); clone.Assign("look_down", "F");
            List<InputLine> highBlock = Lines(Section(0).First(c => c.Actions[0] == "block_high"), clone, true);
            List<InputLine> lowBlock = Lines(Section(0).First(c => c.Actions[0] == "block_low"), clone, true);
            if (!highBlock[0].Hold || highBlock[0].Keys[0] != "Пробел" || !lowBlock[0].Hold || !lowBlock[0].Keys.Contains("C") || !lowBlock[0].Keys.Contains("Пробел")) throw new InvalidOperationException("Space block/C modifier mismatch");
            List<InputLine> bodyCross = Lines(Section(4)[1], clone, true);
            if (bodyCross.Count != 2 || !bodyCross[0].Hold || bodyCross[0].Keys[0] != "C" || bodyCross[1].Hold || bodyCross[1].Keys[0] != "Num 5") throw new InvalidOperationException("Body cross must hold C and tap rear hand");
            string[] directionIds = { "look_up", "look_down", "look_left", "look_right" };
            foreach (Card direction in Section(2).Where(c => c.Actions[0] == "head_movement"))
            {
                InputLine line = Lines(direction, clone, true)[0];
                if (line.Keys[0] != clone.DisplayKey(clone.Primary(directionIds[direction.VariantIndex])) || line.Hold) throw new InvalidOperationException("Head direction mapping mismatch");
            }
            string[] conorIds = { "conor_rear_jump_switch", "conor_lead_jump_switch", "conor_tornado", "conor_rolling_thunder", "conor_flying_knee", "conor_superman" };
            string[][] conorModifiers = { new[] { "Num +" }, new[] { "Num +" }, new[] { "Num +" }, new[] { "LCtrl" }, new[] { "Пробел", "LCtrl" }, new[] { "LCtrl" } };
            string[][] conorStrikes = { new[] { "Num 2" }, new[] { "Num 1" }, new[] { "Num 2", "Num 4" }, new[] { "Num 1", "Num 5" }, new[] { "Num 1" }, new[] { "Num 1", "Num 5" } };
            bool[] conorStrikeHeld = { true, true, true, true, false, false };
            if (Section(5).Length != 6 || !Section(5).Select(c => c.Actions[0]).SequenceEqual(conorIds)) throw new InvalidOperationException("Conor card set mismatch");
            for (int index = 0; index < conorIds.Length; index++)
            {
                List<InputLine> lines = Lines(Section(5)[index], clone, true);
                if (lines.Count != 2 || !lines[0].Hold || lines[1].Hold != conorStrikeHeld[index] || !lines[0].Keys.SequenceEqual(conorModifiers[index]) || !lines[1].Keys.SequenceEqual(conorStrikes[index])) throw new InvalidOperationException("Conor DB input mismatch: " + conorIds[index]);
            }
            ComboInputStep[] bodySequence = Lines(Section(3)[1], clone, true)[0].Steps;
            if (bodySequence[1].ModifierKeys[0] != "C" || bodySequence[1].StrikeKeys[0] != "Num 5" || bodySequence[1].StrikeHeld) throw new InvalidOperationException("Body sequence modifier/tap mismatch");
            ComboInputStep[] kicks = Lines(Section(3)[2], clone, true)[0].Steps;
            if (kicks[0].ModifierKeys[0] != "LCtrl" || kicks[0].StrikeKeys[0] != "Num 2" || kicks[1].ModifierKeys[0] != "C" || kicks[1].StrikeKeys[0] != "Num 1" || kicks.Any(step => step.StrikeHeld)) throw new InvalidOperationException("Head/body kick sequence mismatch");
            clone.Assign("r1", "X");
            foreach (Card conor in Section(5).Take(3))
                if (Lines(conor, clone, true)[0].Keys[0] != "X") throw new InvalidOperationException("Conor special modifier remap did not propagate");
            BindingPresets.Apply(clone, "numpad");
            string[][] fingerModifiers = { new[] { "Num Enter" }, new[] { "Num Enter" }, new[] { "Num Enter" }, new[] { "Num 3" }, new[] { "Пробел", "Num 3" }, new[] { "Num 3" } };
            for (int index = 0; index < conorIds.Length; index++)
            {
                List<InputLine> lines = Lines(Section(5)[index], clone, true);
                if (!lines[0].Keys.SequenceEqual(fingerModifiers[index]) || !lines[1].Keys.SequenceEqual(conorStrikes[index]) || lines[1].Hold != conorStrikeHeld[index]) throw new InvalidOperationException("Finger profile Conor input mismatch: " + conorIds[index]);
            }
            if (!Lines(Section(0).First(c => c.Actions[0] == "block_low"), clone, true)[0].Keys.SequenceEqual(new[] { "Num 6", "Пробел" })) throw new InvalidOperationException("Finger profile low block mismatch");
            if (Lines(Section(3)[1], clone, true)[0].Steps[1].ModifierKeys[0] != "Num 6") throw new InvalidOperationException("Finger profile body combo mismatch");
            using (var image = new Bitmap(1100, 550))
            using (Graphics graphics = Graphics.FromImage(image))
            {
                using (var labelFont = new Font("Segoe UI", 12, FontStyle.Bold, GraphicsUnit.Pixel)) if (graphics.MeasureString("Коротко", labelFont).Width > 62) throw new InvalidOperationException("Compact tap label overflow");
                Action<string[], float> fits = delegate(string[] keys, float width) {
                    if (keys.Length == 0) return;
                    float size = QuickCard.KeyFontSize(graphics, keys, width, false);
                    using (var font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        float measured = keys.Sum(k => Math.Max(53, graphics.MeasureString(k, font).Width + 17)) + Math.Max(0, keys.Length - 1) * 16;
                        if (size < 18 || measured > width) throw new InvalidOperationException("Finger profile key width overflow");
                    }
                };
                for (int group = 0; group < SectionNames.Length; group++) foreach (Card definition in Section(group)) foreach (InputLine line in Lines(definition, clone, true))
                {
                    if (line.Sequential) foreach (ComboInputStep step in line.Steps) { fits(step.ModifierKeys, 172); fits(step.StrikeKeys, 172); }
                    else fits(line.Keys, 191);
                }
            }
            return "QuickActionsPanel PASS: " + count + " cards/" + SectionNames.Length + " sections, minimum key font18px including NumEnter; dynamic rebind/stance; legacy and3/6/Enter profiles; explicit short-tap highkick hint; six exact Conor inputs; low block, body combo, per-step modifiers/taps/releases. No config saved.";
        }

        internal sealed class QuickCard : Control
        {
            readonly QuickActionsPanel owner; readonly Card card;
            internal QuickCard(QuickActionsPanel owner, Card card)
            {
                this.owner = owner; this.card = card; DoubleBuffered = true; BackColor = Color.White;
                SetStyle(ControlStyles.ResizeRedraw, true); AccessibleRole = AccessibleRole.StaticText; RefreshInputs();
            }
            internal void RefreshInputs()
            {
                AccessibleName = card.Title;
                AccessibleDescription = String.Join("; ", owner.Lines(card, owner.store, owner.southpaw).Select(l => l.Sequential ? ComboInputFormatter.Summary(l.Steps) : l.Label + " " + String.Join(" и ", l.Keys)).ToArray());
                Invalidate();
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e); Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                using (GraphicsPath border = Rounded(new RectangleF(1, 1, Width - 3, Height - 3), 13))
                using (var pen = new Pen(Color.FromArgb(213, 220, 225), 1.25f)) g.DrawPath(pen, border);
                using (var title = new Font("Segoe UI", 20, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var ink = new SolidBrush(Ink)) g.DrawString(card.Title, title, ink, new RectangleF(16, 13, Width - 30, 43));
                List<InputLine> lines = owner.Lines(card, owner.store, owner.southpaw);
                bool sequence = lines[0].Sequential;
                if (sequence)
                {
                    DrawSequence(g, lines[0].Steps);
                }
                else
                {
                    DrawPose(g, new RectangleF(14, 64, 108, Math.Min(128, Height - 112)), card.Pose);
                    float firstY = lines.Count == 1 ? 87 : 62;
                    for (int index = 0; index < lines.Count; index++) DrawLine(g, lines[index], new RectangleF(134, firstY + index * 62, Width - 150, 60));
                }
                using (var tipFont = new Font("Segoe UI", 14, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var brush = new SolidBrush(Muted)) g.DrawString(card.Tip, tipFont, brush, new RectangleF(15, Height - 31, Width - 28, 25));
            }

            void DrawSequence(Graphics graphics, ComboInputStep[] steps)
            {
                float rowHeight = (Height - 108f) / steps.Length;
                for (int index = 0; index < steps.Length; index++)
                {
                    ComboInputStep step = steps[index]; float y = 58 + index * rowHeight;
                    string pose = step.ActionId == "body_cross" ? "bodycross" : step.ActionId == "lead_hook" ? "hook" : step.ActionId == "lead_head_kick" ? "headkick" : step.ActionId == "rear_body_kick" ? "bodykick" : step.ActionId == "cross_punch" ? "cross" : "jab";
                    DrawPose(graphics, new RectangleF(13, y + 12, 73, Math.Min(85, rowHeight - 18)), pose);
                    string stepTitle = step.ActionId == "cross_punch" ? "Прямой" : step.ActionId == "body_cross" ? "Прямой в корпус" : step.Title;
                    using (var font = new Font("Segoe UI", 15, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var ink = new SolidBrush(Ink)) graphics.DrawString((index + 1) + ". " + stepTitle, font, ink, new RectangleF(96, y, Width - 111, 24));
                    bool modifiers = step.ModifierKeys.Length > 0;
                    if (modifiers) DrawCompactInput(graphics, "Держи", step.ModifierKeys, true, new RectangleF(96, y + 27, Width - 112, 33));
                    if (step.StrikeKeys.Length > 0) DrawCompactInput(graphics, step.StrikeHeld ? "Держи" : "Коротко", step.StrikeKeys, step.StrikeHeld, new RectangleF(96, y + (modifiers ? 66 : 34), Width - 112, 33));
                    if (index + 1 < steps.Length)
                    {
                        using (var pen = new Pen(TapColor, 1.7f))
                        using (var cap = new AdjustableArrowCap(3, 4)) { pen.CustomEndCap = cap; graphics.DrawLine(pen, 49, y + rowHeight - 11, 49, y + rowHeight + 1); }
                    }
                }
            }

            static void DrawCompactInput(Graphics graphics, string label, string[] keys, bool hold, RectangleF bounds)
            {
                Color color = hold ? HoldColor : TapColor;
                using (var labelFont = new Font("Segoe UI", 12, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var labelBrush = new SolidBrush(color)) graphics.DrawString(label, labelFont, labelBrush, new RectangleF(bounds.X, bounds.Y + 7, 62, 23));
                float x = bounds.X + 65;
                using (var font = new Font("Segoe UI", KeyFontSize(graphics, keys, bounds.Width - 65, false), FontStyle.Bold, GraphicsUnit.Pixel))
                using (var pen = new Pen(color, 1.4f))
                using (var ink = new SolidBrush(Ink))
                using (var symbol = new Font("Segoe UI", 17, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                {
                    for (int index = 0; index < keys.Length; index++)
                    {
                        if (index > 0) { graphics.DrawString("+", symbol, ink, new RectangleF(x, bounds.Y, 16, 32), format); x += 16; }
                        float width = Math.Max(53, graphics.MeasureString(keys[index], font).Width + 17);
                        var rect = new RectangleF(x, bounds.Y, width, 33);
                        using (GraphicsPath shape = Rounded(rect, 5)) graphics.DrawPath(pen, shape);
                        graphics.DrawString(keys[index], font, ink, rect, format); x += width;
                    }
                }
            }
            internal static float KeyFontSize(Graphics g, string[] keys, float width, bool sequential)
            {
                float size = 24;
                while (size > 18)
                {
                    using (var font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        float total = keys.Sum(k => Math.Max(53, g.MeasureString(k, font).Width + 17)) + Math.Max(0, keys.Length - 1) * (sequential ? 25 : 16);
                        if (total <= width) return size;
                    }
                    size -= 1;
                }
                return size;
            }
            static void DrawLine(Graphics g, InputLine line, RectangleF bounds)
            {
                Color color = line.Hold ? HoldColor : TapColor;
                using (var font = new Font("Segoe UI", 13, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var brush = new SolidBrush(color)) g.DrawString(line.Label, font, brush, bounds.X, bounds.Y);
                float fontSize = KeyFontSize(g, line.Keys, bounds.Width, line.Sequential);
                using (var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var pen = new Pen(color, 1.6f))
                using (var ink = new SolidBrush(Ink))
                using (var symbols = new Font("Segoe UI", 19, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                {
                    float x = bounds.X;
                    for (int index = 0; index < line.Keys.Length; index++)
                    {
                        if (index > 0)
                        {
                            float gap = line.Sequential ? 25 : 16;
                            g.DrawString(line.Sequential ? "→" : "+", symbols, ink, new RectangleF(x, bounds.Y + 23, gap, 30), format); x += gap;
                        }
                        float width = Math.Max(53, g.MeasureString(line.Keys[index], font).Width + 17);
                        var rect = new RectangleF(x, bounds.Y + 21, width, 37);
                        using (GraphicsPath path = Rounded(rect, 6)) g.DrawPath(pen, path);
                        g.DrawString(line.Keys[index], font, ink, rect, format); x += width;
                    }
                }
            }
        }

        static GraphicsPath Rounded(RectangleF rect, float radius)
        {
            var path = new GraphicsPath(); float diameter = radius * 2;
            path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90); path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
            path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90); path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90); path.CloseFigure(); return path;
        }

        static void DrawPose(Graphics g, RectangleF area, string pose)
        {
            GraphicsState saved = g.Save();
            float scale = Math.Min(area.Width / 112, area.Height / 110);
            g.TranslateTransform(area.X + (area.Width - 112 * scale) / 2, area.Y + (area.Height - 110 * scale) / 2); g.ScaleTransform(scale, scale);
            using (var pen = new Pen(Ink, 3.1f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                if (DrawSpecialPose(g, pen, pose)) { g.Restore(saved); return; }
                bool kick = pose.EndsWith("kick"); bool slip = pose.StartsWith("slip"); bool jumping = pose.StartsWith("jump"); bool bodyHand = pose.StartsWith("body") && !kick;
                float headX = kick ? 34 : slip ? (pose == "slipleft" ? 33 : 63) : 49;
                g.DrawEllipse(pen, headX - 10, 7, 20, 20);
                g.DrawLine(pen, headX, 28, kick ? 43 : 49, 68);
                if (kick)
                {
                    g.DrawLines(pen, jumping ? new[] { new PointF(43, 68), new PointF(29, 87), new PointF(13, 77) } : new[] { new PointF(43, 68), new PointF(34, 88), new PointF(26, 104) });
                    float kickY = pose.Contains("body") ? 55 : pose == "headkick" || jumping ? 22 : 91;
                    g.DrawLines(pen, new[] { new PointF(43, 68), new PointF(74, kickY + 8), new PointF(106, kickY) });
                    g.DrawLines(pen, new[] { new PointF(39, 36), new PointF(57, 31), new PointF(65, 18) });
                    g.DrawLines(pen, new[] { new PointF(39, 37), new PointF(20, 49), new PointF(10, 41) });
                }
                else
                {
                    g.DrawLines(pen, new[] { new PointF(49, 68), new PointF(32, 88), new PointF(19, 104) });
                    g.DrawLines(pen, new[] { new PointF(49, 68), new PointF(66, 88), new PointF(76, 104) });
                    g.DrawLines(pen, new[] { new PointF(47, 38), new PointF(29, 31), new PointF(26, 19) });
                    if (pose.EndsWith("jab") || pose.EndsWith("cross") || pose == "feint") g.DrawLines(pen, new[] { new PointF(50, 37), new PointF(73, bodyHand ? 49 : 31), new PointF(105, bodyHand ? 56 : 31) });
                    else if (pose.EndsWith("hook")) g.DrawLines(pen, bodyHand ? new[] { new PointF(50, 37), new PointF(77, 47), new PointF(98, 62), new PointF(84, 68) } : new[] { new PointF(50, 37), new PointF(77, 19), new PointF(98, 33), new PointF(84, 39) });
                    else g.DrawLines(pen, new[] { new PointF(50, 38), new PointF(72, 30), new PointF(66, 17) });
                }
                using (var cue = new Pen(TapColor, 2.4f))
                using (var cap = new AdjustableArrowCap(3, 4))
                {
                    cue.CustomEndCap = cap;
                    if (pose.EndsWith("jab") || pose.EndsWith("cross")) g.DrawLine(cue, 78, bodyHand ? 74 : 14, 109, bodyHand ? 74 : 14);
                    if (pose.EndsWith("hook")) g.DrawArc(cue, 63, bodyHand ? 40 : 4, 42, 42, 200, 145);
                    if (slip && (pose == "slipleft" || pose == "slipright")) g.DrawLine(cue, pose == "slipleft" ? 68 : 28, 2, pose == "slipleft" ? 20 : 79, 2);
                    if (pose == "slipup") g.DrawLine(cue, 94, 47, 94, 5);
                    if (pose == "slipdown") g.DrawLine(cue, 94, 5, 94, 47);
                    if (jumping) g.DrawLine(cue, 9, 62, 9, 30);
                    if (pose.Contains("spin")) g.DrawArc(cue, 48, 4, 48, 40, 180, 240);
                }
                if (pose == "highblock" || pose == "lowblock")
                {
                    int y = pose == "highblock" ? 9 : 45;
                    using (var shield = new Pen(HoldColor, 2.5f)) g.DrawPolygon(shield, new[] { new Point(81, y), new Point(105, y + 8), new Point(102, y + 35), new Point(81, y + 52), new Point(60, y + 35), new Point(57, y + 8) });
                }
                if (pose == "feint") using (var cancel = new Pen(HoldColor, 3)) { g.DrawLine(cancel, 86, 41, 105, 58); g.DrawLine(cancel, 105, 41, 86, 58); }
            }
            g.Restore(saved);
        }

        static bool DrawSpecialPose(Graphics graphics, Pen pen, string pose)
        {
            if (pose != "tornado" && pose != "rolling" && pose != "handplant" && pose != "jumpknee" && pose != "jumppunch") return false;
            if (pose == "rolling")
            {
                graphics.DrawEllipse(pen, 76, 60, 19, 19);
                graphics.DrawLines(pen, new[] { new PointF(77, 63), new PointF(59, 46), new PointF(37, 47) });
                graphics.DrawLines(pen, new[] { new PointF(59, 46), new PointF(46, 71), new PointF(29, 80) });
                graphics.DrawLines(pen, new[] { new PointF(60, 48), new PointF(81, 36), new PointF(95, 44) });
                graphics.DrawLines(pen, new[] { new PointF(37, 47), new PointF(55, 24), new PointF(102, 12) });
                graphics.DrawLines(pen, new[] { new PointF(37, 47), new PointF(18, 28), new PointF(7, 43) });
            }
            else if (pose == "handplant")
            {
                graphics.DrawEllipse(pen, 31, 45, 19, 19);
                graphics.DrawLine(pen, 49, 64, 65, 35);
                graphics.DrawLines(pen, new[] { new PointF(49, 64), new PointF(60, 85), new PointF(62, 105) });
                graphics.DrawLines(pen, new[] { new PointF(49, 64), new PointF(29, 77), new PointF(15, 69) });
                graphics.DrawLines(pen, new[] { new PointF(65, 35), new PointF(84, 17), new PointF(108, 13) });
                graphics.DrawLines(pen, new[] { new PointF(65, 35), new PointF(83, 63), new PointF(104, 65) });
            }
            else if (pose == "jumpknee")
            {
                graphics.DrawEllipse(pen, 34, 6, 20, 20); graphics.DrawLine(pen, 44, 28, 48, 63);
                graphics.DrawLines(pen, new[] { new PointF(46, 37), new PointF(67, 22), new PointF(82, 23) });
                graphics.DrawLines(pen, new[] { new PointF(46, 37), new PointF(28, 36), new PointF(24, 23) });
                graphics.DrawLines(pen, new[] { new PointF(48, 63), new PointF(76, 44), new PointF(65, 76) });
                graphics.DrawLines(pen, new[] { new PointF(48, 63), new PointF(31, 91), new PointF(14, 77) });
            }
            else if (pose == "jumppunch")
            {
                graphics.DrawEllipse(pen, 38, 12, 20, 20); graphics.DrawLine(pen, 49, 34, 43, 67);
                graphics.DrawLines(pen, new[] { new PointF(49, 40), new PointF(75, 28), new PointF(109, 28) });
                graphics.DrawLines(pen, new[] { new PointF(47, 42), new PointF(27, 35), new PointF(23, 21) });
                graphics.DrawLines(pen, new[] { new PointF(43, 67), new PointF(67, 82), new PointF(91, 77) });
                graphics.DrawLines(pen, new[] { new PointF(43, 67), new PointF(25, 87), new PointF(5, 76) });
            }
            else
            {
                graphics.DrawEllipse(pen, 33, 7, 20, 20); graphics.DrawLine(pen, 43, 29, 48, 62);
                graphics.DrawLines(pen, new[] { new PointF(43, 38), new PointF(22, 28), new PointF(10, 39) });
                graphics.DrawLines(pen, new[] { new PointF(43, 38), new PointF(63, 27), new PointF(69, 12) });
                graphics.DrawLines(pen, new[] { new PointF(48, 62), new PointF(76, 38), new PointF(110, 25) });
                graphics.DrawLines(pen, new[] { new PointF(48, 62), new PointF(32, 82), new PointF(13, 67) });
            }
            using (var cue = new Pen(TapColor, 2.3f))
            using (var cap = new AdjustableArrowCap(3, 4))
            {
                cue.CustomEndCap = cap;
                if (pose == "rolling") graphics.DrawArc(cue, 7, 15, 96, 81, 190, 250);
                else if (pose == "tornado") graphics.DrawArc(cue, 3, 2, 103, 102, 110, 245);
                else if (pose == "handplant") graphics.DrawArc(cue, 15, 9, 81, 80, 215, 170);
                else if (pose == "jumppunch") graphics.DrawLine(cue, 76, 9, 109, 9);
                else graphics.DrawLine(cue, 95, 76, 95, 40);
            }
            return true;
        }
    }
}
