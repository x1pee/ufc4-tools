using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Ufc4Hud
{
    public sealed class LearningSource
    {
        public string id, title, url, type, supports, limits;
    }
    public sealed class LearningFighter
    {
        public string name, main_idea, damage_ranking_note;
    }
    public sealed class LearningSection
    {
        public string id, label, intro;
        public string[] recommendation_ids;
    }
    public sealed class LearningOverride
    {
        public string action_id, label, press, reason, source_id;
        public int variant_index;
    }
    public sealed class LearningAlternate
    {
        public string action_id, press_override, title, note;
    }
    public sealed class LearningRecommendation
    {
        public string id, kind, action_id, sequence_id, title, purpose, @when, avoid, range, difficulty, what_you_do, tactic_basis;
        public string[] steps, source_ids;
        public int learn_rank;
        public LearningAlternate alternate_input;
    }
    public sealed class LearningData
    {
        public int schema_version;
        public string title;
        public LearningFighter fighter;
        public LearningSection[] sections;
        public LearningRecommendation[] recommendations;
        public LearningOverride[] input_overrides;
        public LearningSource[] sources;
    }

    /// <summary>Readable teaching cards. Never writes settings or sends game input.</summary>
    public sealed class LearningPanel : UserControl
    {
        private readonly Catalog catalog;
        private readonly string tacticsPath;
        private BindingStore bindings;
        private bool southpaw = true;
        private LearningData data;
        private string loadError;
        private LearningSection selectedSection;
        private LearningRecommendation selectedRecommendation;
        private readonly Dictionary<string, Move> actions = new Dictionary<string, Move>(StringComparer.Ordinal);
        private readonly Dictionary<string, LearningRecommendation> recommendations = new Dictionary<string, LearningRecommendation>(StringComparer.Ordinal);
        private readonly List<Button> sectionButtons = new List<Button>();
        private ListBox list;
        private FlowLayoutPanel sectionStrip, detail;
        private Panel detailScroll;
        private Label intro, stanceNote, footer;
        private readonly Color canvas = Color.FromArgb(247, 249, 252);
        private readonly Color ink = Color.FromArgb(28, 40, 54);
        private readonly Color muted = Color.FromArgb(83, 100, 119);
        private readonly Color accent = Color.FromArgb(0, 103, 125);
        private readonly Color selected = Color.FromArgb(222, 240, 244);
        private readonly Font body = new Font("Segoe UI", 11, FontStyle.Regular);
        private readonly Font small = new Font("Segoe UI", 9, FontStyle.Regular);
        private readonly Font strong = new Font("Segoe UI", 11, FontStyle.Bold);
        private readonly Font titleFont = new Font("Segoe UI", 19, FontStyle.Bold);
        private readonly Font instructionFont = new Font("Segoe UI", 12, FontStyle.Regular);

        public LearningPanel(Catalog catalog, BindingStore store, string tacticsPath)
        {
            if (catalog == null || catalog.actions == null) throw new ArgumentNullException("catalog");
            if (store == null) throw new ArgumentNullException("store");
            if (String.IsNullOrWhiteSpace(tacticsPath)) throw new ArgumentException("Не указан файл учебных карточек.", "tacticsPath");
            this.catalog = catalog;
            this.bindings = store;
            this.tacticsPath = Path.GetFullPath(tacticsPath);
            BackColor = canvas;
            ForeColor = ink;
            Font = body;
            Size = new Size(1320, 650);
            Dock = DockStyle.Fill;
            foreach (Move action in catalog.actions) if (action != null && action.id != null) actions[action.id] = action;
            LoadData();
            Build();
        }

        private void LoadData()
        {
            try
            {
                if (!File.Exists(tacticsPath)) throw new FileNotFoundException("Файл учебных карточек отсутствует.", tacticsPath);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                data = serializer.Deserialize<LearningData>(File.ReadAllText(tacticsPath, Encoding.UTF8));
                if (data == null || data.sections == null || data.sections.Length == 0 || data.recommendations == null || data.recommendations.Length == 0)
                    throw new InvalidDataException("В файле нет разделов или карточек.");
                recommendations.Clear();
                foreach (LearningRecommendation item in data.recommendations)
                {
                    if (item == null || String.IsNullOrWhiteSpace(item.id) || recommendations.ContainsKey(item.id)) throw new InvalidDataException("Повторяющаяся или пустая карточка.");
                    recommendations[item.id] = item;
                }
                ValidateReferences();
                loadError = null;
            }
            catch (Exception ex)
            {
                data = null;
                loadError = ex.Message;
            }
        }

        private void ValidateReferences()
        {
            HashSet<string> sections = new HashSet<string>();
            foreach (LearningSection section in data.sections)
            {
                if (section == null || String.IsNullOrWhiteSpace(section.id) || !sections.Add(section.id)) throw new InvalidDataException("Некорректный раздел обучения.");
                foreach (string id in section.recommendation_ids ?? new string[0]) if (!recommendations.ContainsKey(id)) throw new InvalidDataException("Не найдена карточка: " + id);
            }
            foreach (LearningRecommendation item in data.recommendations)
            {
                if (!String.IsNullOrEmpty(item.action_id) && !actions.ContainsKey(item.action_id)) throw new InvalidDataException("Не найден приём: " + item.action_id);
                foreach (string id in item.steps ?? new string[0]) if (!actions.ContainsKey(id)) throw new InvalidDataException("Не найден шаг серии: " + id);
                if (String.IsNullOrEmpty(item.action_id) && (item.steps == null || item.steps.Length == 0)) throw new InvalidDataException("У карточки нет ввода: " + item.id);
                if (item.alternate_input != null && !actions.ContainsKey(item.alternate_input.action_id)) throw new InvalidDataException("Не найден альтернативный приём: " + item.alternate_input.action_id);
            }
            foreach (LearningOverride input in data.input_overrides ?? new LearningOverride[0])
            {
                Move action;
                if (!actions.TryGetValue(input.action_id, out action) || action.variants == null || input.variant_index < 0 || input.variant_index >= action.variants.Length)
                    throw new InvalidDataException("Некорректное уточнение ввода: " + input.action_id);
            }
        }

        private void Build()
        {
            foreach (Control c in Controls.Cast<Control>().ToArray()) c.Dispose();
            Controls.Clear();
            sectionButtons.Clear();
            if (data == null)
            {
                Label error = new Label { Dock = DockStyle.Top, Height = 130, Padding = new Padding(28), Font = strong, Text = "Не удалось загрузить учебные карточки.\nПерезапусти помощник после восстановления файлов учебника.", ForeColor = Color.FromArgb(151, 57, 43) };
                Controls.Add(error);
                return;
            }
            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = Padding.Empty, Padding = new Padding(12, 7, 12, 8), BackColor = canvas };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 51));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            Controls.Add(layout);

            Panel heading = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(15, 8, 15, 4) };
            Label h = new Label { Text = "ЗА КОНОРА: С ЧЕГО НАЧАТЬ", AutoSize = false, Location = new Point(15, 6), Height = 30, Width = 900, Font = titleFont, ForeColor = accent, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            heading.Controls.Add(h);
            stanceNote = new Label { AutoSize = false, Location = new Point(17, 43), Height = 32, Width = 1000, Font = small, ForeColor = muted, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            heading.Controls.Add(stanceNote);
            heading.Resize += delegate { h.Width = Math.Max(200, heading.Width - 30); stanceNote.Width = Math.Max(200, heading.Width - 34); };
            layout.Controls.Add(heading, 0, 0);

            sectionStrip = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, 6, 0, 4), Margin = Padding.Empty, BackColor = canvas };
            foreach (LearningSection section0 in data.sections)
            {
                LearningSection section = section0;
                Button button = new Button { Text = section.label ?? section.id, Tag = section, Height = 36, Width = 150, FlatStyle = FlatStyle.Flat, Font = strong, ForeColor = ink, BackColor = Color.White, Margin = new Padding(0, 0, 7, 0), TabStop = true };
                button.FlatAppearance.BorderColor = Color.FromArgb(189, 203, 215);
                button.Click += delegate { SelectSection(section); };
                sectionButtons.Add(button);
                sectionStrip.Controls.Add(button);
            }
            sectionStrip.Resize += delegate
            {
                int w = Math.Max(90, (sectionStrip.ClientSize.Width - Math.Max(0, sectionButtons.Count - 1) * 7 - 7) / Math.Max(1, sectionButtons.Count));
                foreach (Button b in sectionButtons) b.Width = w;
            };
            layout.Controls.Add(sectionStrip, 0, 1);
            intro = new Label { Dock = DockStyle.Fill, Padding = new Padding(5, 8, 5, 4), Font = body, ForeColor = muted, AutoEllipsis = false, Margin = Padding.Empty };
            layout.Controls.Add(intro, 0, 2);

            SplitContainer split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(1120, 550), SplitterDistance = 325, SplitterWidth = 8, Panel1MinSize = 250, Panel2MinSize = 450, BackColor = canvas, FixedPanel = FixedPanel.Panel1, Margin = Padding.Empty };
            TableLayoutPanel choices = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Color.White, Padding = new Padding(6), Margin = Padding.Empty };
            choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            choices.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            choices.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            choices.Controls.Add(new Label { Text = "ВЫБЕРИ ПРИЁМ ИЛИ КОРОТКУЮ СЕРИЮ", Dock = DockStyle.Fill, Font = small, ForeColor = muted, Padding = new Padding(7, 8, 0, 0) }, 0, 0);
            list = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Color.White, ForeColor = ink, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 94, IntegralHeight = false, Font = body, HorizontalScrollbar = false };
            list.DrawItem += DrawChoice;
            list.SelectedIndexChanged += delegate
            {
                selectedRecommendation = list.SelectedItem as LearningRecommendation;
                RenderCard();
            };
            list.Resize += delegate { list.Invalidate(); };
            choices.Controls.Add(list, 0, 1);
            split.Panel1.Controls.Add(choices);
            detailScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White, Padding = Padding.Empty };
            detail = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(22, 16, 22, 20), Location = Point.Empty, BackColor = Color.White, Margin = Padding.Empty };
            detailScroll.Controls.Add(detail);
            detailScroll.Resize += delegate { FitDetailWidth(); };
            split.Panel2.Controls.Add(detailScroll);
            layout.Controls.Add(split, 0, 3);

            Panel foot = new Panel { Dock = DockStyle.Fill, BackColor = canvas, Margin = Padding.Empty };
            Button sources = new Button { Text = "Источники и оговорки", Width = 205, Height = 31, FlatStyle = FlatStyle.Flat, Font = small, ForeColor = accent, BackColor = Color.White, Anchor = AnchorStyles.Top | AnchorStyles.Right, Location = new Point(850, 7) };
            sources.FlatAppearance.BorderColor = Color.FromArgb(189, 203, 215);
            sources.Click += delegate { ShowSources(); };
            foot.Controls.Add(sources);
            footer = new Label { Text = "Короткие серии, точная дистанция и пауза на восстановление.", Location = new Point(5, 12), Height = 25, Width = 820, ForeColor = muted, Font = small, AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            foot.Controls.Add(footer);
            foot.Resize += delegate { sources.Left = Math.Max(0, foot.Width - sources.Width); footer.Width = Math.Max(80, sources.Left - 12); };
            layout.Controls.Add(foot, 0, 4);
            SelectSection(data.sections[0]);
            UpdateStanceNote();
        }

        private void UpdateStanceNote()
        {
            if (stanceNote == null) return;
            stanceNote.Text = southpaw
                ? "Левша: правая рука впереди. Два-три удара — пауза, защита и восстановление выносливости."
                : "Ввод пересчитан для правши: левая рука впереди. Тактический текст ниже описывает Конора в исходной стойке левши.";
        }

        private IEnumerable<LearningRecommendation> InSection(LearningSection section)
        {
            if (section == null) return new LearningRecommendation[0];
            return (section.recommendation_ids ?? new string[0]).Where(id => recommendations.ContainsKey(id)).Select(id => recommendations[id]).OrderBy(r => r.learn_rank);
        }

        private void SelectSection(LearningSection section)
        {
            selectedSection = section;
            intro.Text = section.intro ?? String.Empty;
            foreach (Button button in sectionButtons)
            {
                bool current = Object.ReferenceEquals(button.Tag, section);
                button.BackColor = current ? selected : Color.White;
                button.ForeColor = current ? accent : ink;
                button.FlatAppearance.BorderColor = current ? accent : Color.FromArgb(189, 203, 215);
            }
            list.BeginUpdate();
            list.Items.Clear();
            foreach (LearningRecommendation item in InSection(section)) list.Items.Add(item);
            list.EndUpdate();
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            else { selectedRecommendation = null; RenderCard(); }
        }

        private string FriendlyTitle(LearningRecommendation item)
        {
            if (item == null) return String.Empty;
            if (southpaw) return item.title ?? item.id;
            if (!String.IsNullOrEmpty(item.action_id))
            {
                Move move = ResolveAction(item.action_id, null);
                if (move != null) return (item.kind == "counter" ? "Контратака: " : String.Empty) + move.label;
            }
            if (item.steps != null && item.steps.Length > 0)
                return String.Join(" → ", item.steps.Select(id => { Move m = ResolveAction(id, null); return m == null ? id : m.label; }).ToArray());
            return item.title ?? item.id;
        }

        private void DrawChoice(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= list.Items.Count) return;
            LearningRecommendation item = (LearningRecommendation)list.Items[e.Index];
            bool active = (e.State & DrawItemState.Selected) != 0;
            using (SolidBrush background = new SolidBrush(active ? selected : Color.White)) e.Graphics.FillRectangle(background, e.Bounds);
            if (active) using (SolidBrush stripe = new SolidBrush(accent)) e.Graphics.FillRectangle(stripe, e.Bounds.Left, e.Bounds.Top + 4, 3, e.Bounds.Height - 8);
            Rectangle title = new Rectangle(e.Bounds.Left + 12, e.Bounds.Top + 8, Math.Max(40, e.Bounds.Width - 24), 55);
            TextRenderer.DrawText(e.Graphics, FriendlyTitle(item), strong, title, active ? accent : ink, TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            Rectangle difficulty = new Rectangle(e.Bounds.Left + 12, e.Bounds.Top + 68, Math.Max(40, e.Bounds.Width - 24), 20);
            TextRenderer.DrawText(e.Graphics, item.difficulty ?? "Для тренировки", small, difficulty, muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
        }

        private static Variant CopyVariant(Variant v, string press)
        {
            return new Variant { tokens = v.tokens == null ? new string[0] : (string[])v.tokens.Clone(), hold = v.hold == null ? new string[0] : (string[])v.hold.Clone(), press = press ?? v.press, note = press != null && press != v.press ? null : v.note };
        }

        private Move ResolveAction(string id, string pressOverride)
        {
            Move original;
            if (id == null || !actions.TryGetValue(id, out original)) return null;
            LearningOverride instruction = (data.input_overrides ?? new LearningOverride[0]).FirstOrDefault(o => o.action_id == id);
            Variant[] variants = original.variants ?? new Variant[0];
            string label = original.label;
            if (instruction != null && instruction.variant_index >= 0 && instruction.variant_index < variants.Length)
            {
                variants = new Variant[] { CopyVariant(variants[instruction.variant_index], pressOverride ?? instruction.press) };
                if (!String.IsNullOrEmpty(instruction.label)) label = instruction.label;
            }
            else variants = variants.Select(v => CopyVariant(v, pressOverride)).ToArray();
            return new Move { id = original.id, label = label, category = original.category, variants = variants, stance_dependent = original.stance_dependent, fighter_dependent = original.fighter_dependent, needs_ingame_verification = original.needs_ingame_verification, notes = original.notes, source_pages = original.source_pages };
        }

        private string Instructions(LearningRecommendation item, BindingStore store, bool stance)
        {
            if (item == null) return "Сначала выбери приём слева.";
            if (item.steps != null && item.steps.Length > 0)
            {
                Move[] steps = item.steps.Select(id => ResolveAction(id, null)).ToArray();
                return InputExplainer.ExplainSequence(steps, stance, store);
            }
            return InputExplainer.ExplainMove(ResolveAction(item.action_id, null), stance, store);
        }

        private Label AddText(string value, Font font, Color color, int bottom, Color? background)
        {
            Label label = new Label { Text = value ?? String.Empty, Font = font, ForeColor = color, AutoSize = true, MaximumSize = new Size(600, 0), Margin = new Padding(0, 0, 0, bottom), BackColor = background ?? Color.Transparent, UseMnemonic = false };
            if (background.HasValue) label.Padding = new Padding(13, 11, 13, 11);
            detail.Controls.Add(label);
            return label;
        }

        private void AddHeading(string value)
        {
            AddText(value, strong, accent, 6, null);
        }

        private void AddParagraph(string heading, string value, Color? background)
        {
            if (String.IsNullOrWhiteSpace(value)) return;
            AddHeading(heading);
            AddText(value.Trim(), body, ink, 19, background);
        }

        private void RenderCard()
        {
            if (detail == null) return;
            detail.SuspendLayout();
            foreach (Control c in detail.Controls.Cast<Control>().ToArray()) c.Dispose();
            detail.Controls.Clear();
            LearningRecommendation item = selectedRecommendation;
            if (item == null)
            {
                AddText("Выбери приём слева.", titleFont, ink, 15, null);
                detail.ResumeLayout(true);
                return;
            }
            AddText(FriendlyTitle(item), titleFont, ink, 10, null);
            AddText((item.range ?? "По ситуации") + "  ·  " + (item.difficulty ?? "Для тренировки"), small, muted, 18, null);
            AddParagraph("Зачем это нужно", item.purpose, null);
            AddHeading("ЧТО НАЖАТЬ");
            AddText(Instructions(item, bindings, southpaw), instructionFont, ink, 20, Color.FromArgb(235, 247, 249));
            if (item.alternate_input != null)
            {
                LearningAlternate alternate = item.alternate_input;
                Move alternateMove = ResolveAction(alternate.action_id, alternate.press_override);
                if (alternateMove != null)
                {
                    alternateMove.label = alternate.title ?? alternateMove.label;
                    AddHeading(alternate.title ?? "Другой вариант ввода");
                    AddText(InputExplainer.ExplainMove(alternateMove, southpaw, bindings), body, ink, 8, Color.FromArgb(249, 246, 236));
                    if (!String.IsNullOrWhiteSpace(alternate.note)) AddText(alternate.note, small, muted, 20, null);
                }
            }
            AddParagraph("Что получится", item.what_you_do, null);
            AddParagraph("Когда применять", item.@when, null);
            AddParagraph("Не делай так", item.avoid, Color.FromArgb(253, 245, 241));
            if (item.kind == "combo" || item.kind == "counter")
                AddParagraph("Как потренироваться", "Сначала выполни ввод медленно и без лишних нажатий. Затем попробуй ту же короткую последовательность на подходящей дистанции. После неё сделай паузу и вернись к защите.", null);
            else AddParagraph("Как потренироваться", "Сначала добейся одного точного выполнения. Отпусти клавиши, вернись к защите и только потом повтори. Не превращай упражнение в бесконечное нажатие одной кнопки.", null);
            AddText("Уровни приёмов и быстрые связки зависят от выбранной версии бойца. Эта карточка объясняет ввод и ситуацию, а не обещает результат каждого попадания.", small, muted, 6, null);
            detail.ResumeLayout(true);
            FitDetailWidth();
            if (detailScroll != null) detailScroll.AutoScrollPosition = Point.Empty;
        }

        private void FitDetailWidth()
        {
            if (detail == null || detailScroll == null) return;
            int width = Math.Max(250, detailScroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2);
            detail.SuspendLayout();
            detail.MinimumSize = new Size(width, 0);
            detail.MaximumSize = new Size(width, 0);
            detail.Width = width;
            int textWidth = Math.Max(180, width - detail.Padding.Horizontal);
            foreach (Control control in detail.Controls) control.MaximumSize = new Size(textWidth, 0);
            detail.ResumeLayout(true);
        }

        public void UpdateContext(BindingStore store, bool southpaw)
        {
            if (store == null) throw new ArgumentNullException("store");
            bindings = store;
            this.southpaw = southpaw;
            UpdateStanceNote();
            if (list != null) list.Invalidate();
            RenderCard();
        }

        public string FirstInstructions()
        {
            if (data == null) return "Учебные карточки недоступны: " + loadError;
            LearningRecommendation first = InSection(data.sections[0]).FirstOrDefault();
            return Instructions(first, bindings, southpaw);
        }

        private void ShowSources()
        {
            using (Form window = new Form())
            {
                window.Text = "Откуда взяты подсказки";
                window.StartPosition = FormStartPosition.CenterParent;
                window.Size = new Size(850, 650);
                window.MinimumSize = new Size(550, 400);
                window.BackColor = Color.White;
                RichTextBox text = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = true, BorderStyle = BorderStyle.None, BackColor = Color.White, ForeColor = ink, Font = body, Padding = new Padding(18) };
                StringBuilder content = new StringBuilder("Кнопки сверены с руководством игры. Тактическая подборка помогает учиться и не является рейтингом урона.\n\n");
                foreach (LearningSource source in data.sources ?? new LearningSource[0])
                {
                    content.Append(source.title).Append('\n').Append(source.url).Append('\n');
                    if (!String.IsNullOrWhiteSpace(source.supports)) content.Append(source.supports).Append('\n');
                    if (!String.IsNullOrWhiteSpace(source.limits)) content.Append("Оговорка: ").Append(source.limits).Append('\n');
                    content.Append('\n');
                }
                text.Text = content.ToString();
                text.LinkClicked += delegate(object sender, LinkClickedEventArgs e)
                {
                    Uri uri;
                    if (!Uri.TryCreate(e.LinkText, UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;
                    try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
                    catch (Exception ex) { MessageBox.Show(window, "Не удалось открыть ссылку: " + ex.Message, "Источник", MessageBoxButtons.OK, MessageBoxIcon.Information); }
                };
                window.Controls.Add(text);
                window.ShowDialog(FindForm());
            }
        }

        public string SelfCheck()
        {
            if (data == null) throw new InvalidOperationException("Учебные карточки недоступны: " + loadError);
            ValidateReferences();
            string[] required = new string[] { "learn_first", "knockout", "body", "legs", "defense", "counter" };
            foreach (string id in required) if (!data.sections.Any(s => s.id == id)) throw new InvalidOperationException("Отсутствует учебный раздел: " + id);
            foreach (LearningRecommendation item in data.recommendations)
                if (String.IsNullOrWhiteSpace(Instructions(item, bindings, southpaw))) throw new InvalidOperationException("Пустая инструкция: " + item.id);
            string fake = Path.Combine(Path.GetDirectoryName(tacticsPath), ".learning-selfcheck-never-saved-" + Guid.NewGuid().ToString("N") + ".ini");
            BindingStore scratch = new BindingStore(fake, fake + ".backups");
            LearningRecommendation jab = data.recommendations.FirstOrDefault(r => r.action_id == "jab");
            if (jab == null) throw new InvalidOperationException("Нет учебной карточки джеба.");
            string south = Instructions(jab, scratch, true);
            string orthodox = Instructions(jab, scratch, false);
            if (!south.Contains("[Q]") || !orthodox.Contains("[E]")) throw new InvalidOperationException("Стойка не меняет учебный ввод.");
            scratch.Assign("triangle", "H");
            if (!Instructions(jab, scratch, true).Contains("[H]")) throw new InvalidOperationException("Переназначение не обновляет учебный ввод.");
            LearningRecommendation calf = data.recommendations.FirstOrDefault(r => r.id == "calf_kick");
            if (calf == null || calf.alternate_input == null) throw new InvalidOperationException("Нет различия калф-кика и лоукика.");
            Move tap = ResolveAction(calf.action_id, null);
            Move hold = ResolveAction(calf.alternate_input.action_id, calf.alternate_input.press_override);
            if (tap.variants.Length != 1 || tap.variants[0].press != "tap" || hold.variants.Length != 1 || hold.variants[0].press != "hold") throw new InvalidOperationException("Перепутаны короткое и долгое нажатия ногой.");
            if (File.Exists(fake)) throw new InvalidOperationException("Самопроверка не должна сохранять назначения.");
            return "PASS: " + data.sections.Length + " sections, " + data.recommendations.Length + " teaching cards; all references resolve; dynamic bindings and stance; calf tap / thigh hold separated; no settings saved.";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                body.Dispose(); small.Dispose(); strong.Dispose(); titleFont.Dispose(); instructionFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
