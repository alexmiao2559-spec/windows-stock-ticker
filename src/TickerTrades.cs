using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace WindowsStockTicker
{
    internal sealed class TickerTradeRecord
    {
        public string id { get; set; }
        public string date { get; set; }
        public string kind { get; set; }
        public string symbol { get; set; }
        public double? quantity { get; set; }
        public double? price { get; set; }
        public double? fee { get; set; }
        public double? amount { get; set; }
    }

    internal sealed class TickerTradeFile
    {
        public int schemaVersion { get; set; }
        public TickerTradeRecord[] entries { get; set; }
    }

    internal static class TickerTradeLedger
    {
        private const int MaximumFileBytes = 2 * 1024 * 1024;
        private const int MaximumEntries = 10000;
        private static readonly Regex SymbolPattern = new Regex("^(sh|sz|bj)[0-9]{6}$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly string[] Kinds =
            { "buy", "sell", "dividend", "deposit", "withdraw", "fee" };

        public static TickerTradeFile Load(string path, string anchorDate)
        {
            var anchor = ParseDate(anchorDate, "收益基准日期");
            if (!File.Exists(path))
            {
                return new TickerTradeFile { schemaVersion = 1, entries = new TickerTradeRecord[0] };
            }
            if (new FileInfo(path).Length > MaximumFileBytes)
            {
                throw new InvalidOperationException("交易记录文件超过 2 MB 上限。");
            }
            TickerTradeFile file;
            try
            {
                file = new JavaScriptSerializer().Deserialize<TickerTradeFile>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("交易记录文件无法读取：" + ex.Message, ex);
            }
            if (file == null || file.schemaVersion != 1 || file.entries == null ||
                file.entries.Length > MaximumEntries)
            {
                throw new InvalidOperationException("交易记录文件格式或数量不正确。");
            }
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in file.entries)
            {
                ValidateRecord(record, anchor);
                if (!ids.Add(record.id))
                {
                    throw new InvalidOperationException("交易记录 ID 重复：" + record.id);
                }
            }
            return file;
        }

        public static void Append(string path, string anchorDate, TickerTradeRecord record)
        {
            if (record == null) throw new InvalidOperationException("交易记录不能为空。");
            if (string.IsNullOrWhiteSpace(record.id)) record.id = Guid.NewGuid().ToString("N");
            Normalize(record);
            ValidateRecord(record, ParseDate(anchorDate, "收益基准日期"));
            var file = Load(path, anchorDate);
            if (file.entries.Any(item => string.Equals(item.id, record.id, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("交易记录 ID 已存在。");
            }
            if (file.entries.Length >= MaximumEntries)
            {
                throw new InvalidOperationException("交易记录数量已达上限。");
            }
            file.entries = file.entries.Concat(new[] { record }).ToArray();
            SaveAtomic(path, file);
        }

        public static void Update(string path, string anchorDate, TickerTradeRecord record)
        {
            if (record == null || string.IsNullOrWhiteSpace(record.id))
            {
                throw new InvalidOperationException("请选择要更正的记录。");
            }
            Normalize(record);
            ValidateRecord(record, ParseDate(anchorDate, "收益基准日期"));
            var file = Load(path, anchorDate);
            var index = Array.FindIndex(file.entries, item =>
                string.Equals(item.id, record.id, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new InvalidOperationException("原交易记录已不存在，请刷新列表。");
            file.entries[index] = record;
            SaveAtomic(path, file);
        }

        public static void Remove(string path, string anchorDate, string id)
        {
            var file = Load(path, anchorDate);
            var remaining = file.entries.Where(item =>
                !string.Equals(item.id, id, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (remaining.Length == file.entries.Length)
            {
                throw new InvalidOperationException("原交易记录已不存在，请刷新列表。");
            }
            file.entries = remaining;
            SaveAtomic(path, file);
        }

        private static void Normalize(TickerTradeRecord record)
        {
            record.id = (record.id ?? string.Empty).Trim();
            record.date = (record.date ?? string.Empty).Trim();
            record.kind = (record.kind ?? string.Empty).Trim().ToLowerInvariant();
            record.symbol = (record.symbol ?? string.Empty).Trim().ToLowerInvariant();
        }

        private static void ValidateRecord(TickerTradeRecord record, DateTime anchor)
        {
            if (record == null || string.IsNullOrWhiteSpace(record.id) || record.id.Length > 80 ||
                record.id.Any(char.IsControl))
            {
                throw new InvalidOperationException("交易记录 ID 不正确。");
            }
            var date = ParseDate(record.date, "交易日期");
            if (date <= anchor || date > DateTime.Today)
            {
                throw new InvalidOperationException("交易日期须晚于收益基准日，且不能晚于今天。");
            }
            if (!Kinds.Contains(record.kind ?? string.Empty, StringComparer.Ordinal))
            {
                throw new InvalidOperationException("交易类型不正确。");
            }
            var isTrade = record.kind == "buy" || record.kind == "sell";
            var isSecurityCash = record.kind == "dividend" || record.kind == "fee";
            var isTransfer = record.kind == "deposit" || record.kind == "withdraw";
            if ((isTrade || isSecurityCash) && !SymbolPattern.IsMatch(record.symbol ?? string.Empty))
            {
                throw new InvalidOperationException("证券代码应为 sh、sz 或 bj 加 6 位数字。");
            }
            if (isTransfer && !string.IsNullOrEmpty(record.symbol))
            {
                throw new InvalidOperationException("银证转入或转出无需证券代码。");
            }
            if (isTrade)
            {
                if (!Positive(record.quantity) || !Positive(record.price) ||
                    (record.fee.HasValue && !Nonnegative(record.fee)) || record.amount.HasValue)
                {
                    throw new InvalidOperationException("买卖记录需要正数数量、成交价及非负费用，金额栏应留空。");
                }
            }
            else if (!Positive(record.amount) || record.quantity.HasValue || record.price.HasValue ||
                record.fee.HasValue)
            {
                throw new InvalidOperationException("分红、费用或转账只需要正数金额，数量、价格、交易费应留空。");
            }
        }

        private static bool Positive(double? value)
        {
            return value.HasValue && !double.IsNaN(value.Value) &&
                !double.IsInfinity(value.Value) && value.Value > 0.0 && value.Value <= 1000000000000.0;
        }

        private static bool Nonnegative(double? value)
        {
            return value.HasValue && !double.IsNaN(value.Value) &&
                !double.IsInfinity(value.Value) && value.Value >= 0.0 && value.Value <= 1000000000000.0;
        }

        private static DateTime ParseDate(string value, string label)
        {
            DateTime date;
            if (!DateTime.TryParseExact(value ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date))
            {
                throw new InvalidOperationException(label + "应使用 YYYY-MM-DD 格式。");
            }
            return date;
        }

        private static void SaveAtomic(string path, TickerTradeFile file)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(directory)) throw new InvalidOperationException("交易记录路径不正确。");
            Directory.CreateDirectory(directory);
            var tempPath = Path.Combine(directory, ".ticker-trades-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var json = new JavaScriptSerializer().Serialize(file);
                File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                if (new FileInfo(tempPath).Length > MaximumFileBytes)
                {
                    throw new InvalidOperationException("交易记录文件超过 2 MB 上限。");
                }
                if (File.Exists(path)) File.Replace(tempPath, path, null);
                else File.Move(tempPath, path);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }
    }

    internal sealed class TickerTradeEntryForm : Form
    {
        private sealed class KindOption
        {
            public string Value;
            public string Label;
            public override string ToString() { return Label; }
        }

        private readonly string path;
        private readonly string anchorDate;
        private readonly Action changed;
        private readonly ListView history;
        private readonly DateTimePicker dateInput;
        private readonly ComboBox kindInput;
        private readonly ComboBox symbolInput;
        private readonly TextBox quantityInput;
        private readonly TextBox priceInput;
        private readonly TextBox feeInput;
        private readonly TextBox amountInput;
        private readonly Button updateButton;
        private readonly Button removeButton;

        public TickerTradeEntryForm(string path, string anchorDate, string[] symbols, Action changed)
        {
            this.path = path;
            this.anchorDate = anchorDate;
            this.changed = changed;
            Text = "记录交易与资金流水";
            Font = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Regular, GraphicsUnit.Point);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            TopMost = true;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(760, 520);

            var explanation = new Label { Text = "仅录入基准日之后的买卖、分红、费用及银证转账；收益由跑马灯根据行情自动计算。" };
            explanation.SetBounds(18, 12, 720, 27);
            Controls.Add(explanation);

            history = new ListView { View = View.Details, FullRowSelect = true, MultiSelect = false,
                HideSelection = false };
            history.SetBounds(18, 43, 724, 228);
            history.Columns.Add("日期", 99);
            history.Columns.Add("类型", 87);
            history.Columns.Add("代码", 109);
            history.Columns.Add("数量", 107);
            history.Columns.Add("价格", 105);
            history.Columns.Add("金额", 114);
            history.Columns.Add("费用", 79);
            history.SelectedIndexChanged += delegate { PopulateSelection(); };
            Controls.Add(history);

            var anchor = DateTime.ParseExact(anchorDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            AddLabel("日期", 18, 282, 128);
            dateInput = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd" };
            dateInput.SetBounds(18, 308, 128, 29);
            dateInput.MinDate = anchor.AddDays(1);
            dateInput.MaxDate = DateTime.Today > anchor ? DateTime.Today : anchor.AddDays(1);
            dateInput.Value = DateTime.Today > anchor ? DateTime.Today : anchor.AddDays(1);
            dateInput.Enabled = DateTime.Today > anchor;
            Controls.Add(dateInput);

            AddLabel("类型", 158, 282, 120);
            kindInput = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            kindInput.SetBounds(158, 308, 120, 29);
            kindInput.Items.AddRange(new object[] {
                new KindOption { Value = "buy", Label = "买入" },
                new KindOption { Value = "sell", Label = "卖出" },
                new KindOption { Value = "dividend", Label = "现金分红" },
                new KindOption { Value = "deposit", Label = "银证转入" },
                new KindOption { Value = "withdraw", Label = "银证转出" },
                new KindOption { Value = "fee", Label = "其他费用" }
            });
            kindInput.SelectedIndexChanged += delegate { ApplyFieldMode(); };
            kindInput.SelectedIndex = 0;
            Controls.Add(kindInput);

            AddLabel("证券代码", 290, 282, 130);
            symbolInput = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
            symbolInput.SetBounds(290, 308, 130, 29);
            foreach (var symbol in (symbols ?? new string[0]).Distinct(StringComparer.OrdinalIgnoreCase))
                symbolInput.Items.Add(symbol);
            Controls.Add(symbolInput);

            AddLabel("数量", 432, 282, 92);
            quantityInput = new TextBox();
            quantityInput.SetBounds(432, 308, 92, 29);
            Controls.Add(quantityInput);

            AddLabel("成交价", 536, 282, 92);
            priceInput = new TextBox();
            priceInput.SetBounds(536, 308, 92, 29);
            Controls.Add(priceInput);

            AddLabel("交易费", 640, 282, 102);
            feeInput = new TextBox { Text = "0" };
            feeInput.SetBounds(640, 308, 102, 29);
            Controls.Add(feeInput);

            AddLabel("金额（分红、其他费用或银证转账）", 18, 352, 360);
            amountInput = new TextBox();
            amountInput.SetBounds(18, 378, 220, 29);
            Controls.Add(amountInput);

            var addButton = new Button { Text = "新增记录" };
            addButton.SetBounds(18, 451, 106, 34);
            addButton.Enabled = DateTime.Today > anchor;
            addButton.Click += delegate { SaveNew(); };
            Controls.Add(addButton);
            updateButton = new Button { Text = "更正所选", Enabled = false };
            updateButton.SetBounds(137, 451, 106, 34);
            updateButton.Click += delegate { UpdateSelected(); };
            Controls.Add(updateButton);
            removeButton = new Button { Text = "删除所选", Enabled = false };
            removeButton.SetBounds(256, 451, 106, 34);
            removeButton.Click += delegate { RemoveSelected(); };
            Controls.Add(removeButton);
            var clearButton = new Button { Text = "清空输入" };
            clearButton.SetBounds(375, 451, 106, 34);
            clearButton.Click += delegate { history.SelectedItems.Clear(); ClearInput(); };
            Controls.Add(clearButton);
            var closeButton = new Button { Text = "关闭" };
            closeButton.SetBounds(636, 451, 106, 34);
            closeButton.Click += delegate { Close(); };
            Controls.Add(closeButton);
            AcceptButton = addButton;
            CancelButton = closeButton;
            Shown += delegate { RefreshHistory(); Activate(); };
            ApplyFieldMode();
        }

        private void AddLabel(string text, int x, int y, int width)
        {
            var label = new Label { Text = text };
            label.SetBounds(x, y, width, 25);
            Controls.Add(label);
        }

        private string SelectedKind()
        {
            var option = kindInput.SelectedItem as KindOption;
            return option == null ? "buy" : option.Value;
        }

        private void ApplyFieldMode()
        {
            if (symbolInput == null) return;
            var kind = SelectedKind();
            var trade = kind == "buy" || kind == "sell";
            var security = trade || kind == "dividend" || kind == "fee";
            symbolInput.Enabled = security;
            quantityInput.Enabled = trade;
            priceInput.Enabled = trade;
            feeInput.Enabled = trade;
            amountInput.Enabled = !trade;
            if (!trade) { quantityInput.Clear(); priceInput.Clear(); feeInput.Clear(); }
            else amountInput.Clear();
            if (!security) symbolInput.Text = string.Empty;
        }

        private TickerTradeRecord ReadInput(string id)
        {
            var kind = SelectedKind();
            var trade = kind == "buy" || kind == "sell";
            var record = new TickerTradeRecord {
                id = id,
                date = dateInput.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                kind = kind,
                symbol = symbolInput.Enabled ? (symbolInput.Text ?? string.Empty).Trim().ToLowerInvariant() : string.Empty
            };
            if (trade)
            {
                record.quantity = ReadNumber(quantityInput.Text, "数量", false);
                record.price = ReadNumber(priceInput.Text, "成交价", false);
                record.fee = string.IsNullOrWhiteSpace(feeInput.Text) ? 0.0 :
                    ReadNumber(feeInput.Text, "交易费", true);
            }
            else
            {
                record.amount = ReadNumber(amountInput.Text, "金额", false);
            }
            return record;
        }

        private static double ReadNumber(string text, string label, bool allowZero)
        {
            double value;
            if (!double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float | NumberStyles.AllowThousands,
                CultureInfo.CurrentCulture, out value) &&
                !double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float | NumberStyles.AllowThousands,
                    CultureInfo.InvariantCulture, out value))
            {
                throw new InvalidOperationException(label + "必须是数字。");
            }
            if (double.IsNaN(value) || double.IsInfinity(value) ||
                (allowZero ? value < 0.0 : value <= 0.0))
            {
                throw new InvalidOperationException(label + (allowZero ? "不能为负数。" : "必须大于零。"));
            }
            return value;
        }

        private void SaveNew()
        {
            try
            {
                TickerTradeLedger.Append(path, anchorDate, ReadInput(null));
                RefreshHistory();
                ClearInput();
                if (changed != null) changed();
            }
            catch (Exception ex) { ShowError(ex); }
        }

        private void UpdateSelected()
        {
            if (history.SelectedItems.Count == 0) return;
            var current = history.SelectedItems[0].Tag as TickerTradeRecord;
            if (current == null) return;
            try
            {
                TickerTradeLedger.Update(path, anchorDate, ReadInput(current.id));
                RefreshHistory();
                if (changed != null) changed();
            }
            catch (Exception ex) { ShowError(ex); }
        }

        private void RemoveSelected()
        {
            if (history.SelectedItems.Count == 0) return;
            var current = history.SelectedItems[0].Tag as TickerTradeRecord;
            if (current == null) return;
            if (MessageBox.Show(this, "删除所选记录后，收益计算会随之改变。确定删除？", "删除交易记录",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                TickerTradeLedger.Remove(path, anchorDate, current.id);
                RefreshHistory();
                ClearInput();
                if (changed != null) changed();
            }
            catch (Exception ex) { ShowError(ex); }
        }

        private void RefreshHistory()
        {
            try
            {
                var file = TickerTradeLedger.Load(path, anchorDate);
                history.BeginUpdate();
                try
                {
                    history.Items.Clear();
                    foreach (var record in file.entries.OrderByDescending(item => item.date).ThenByDescending(item => item.id))
                    {
                        var row = new ListViewItem(record.date);
                        row.SubItems.Add(KindLabel(record.kind));
                        row.SubItems.Add(record.symbol ?? string.Empty);
                        row.SubItems.Add(Format(record.quantity));
                        row.SubItems.Add(Format(record.price));
                        row.SubItems.Add(Format(record.amount));
                        row.SubItems.Add(Format(record.fee));
                        row.Tag = record;
                        history.Items.Add(row);
                    }
                }
                finally { history.EndUpdate(); }
                updateButton.Enabled = removeButton.Enabled = false;
            }
            catch (Exception ex) { ShowError(ex); }
        }

        private void PopulateSelection()
        {
            var selected = history.SelectedItems.Count == 0 ? null : history.SelectedItems[0].Tag as TickerTradeRecord;
            updateButton.Enabled = removeButton.Enabled = selected != null;
            if (selected == null) return;
            dateInput.Value = DateTime.ParseExact(selected.date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            for (var i = 0; i < kindInput.Items.Count; i++)
            {
                var option = kindInput.Items[i] as KindOption;
                if (option != null && option.Value == selected.kind) { kindInput.SelectedIndex = i; break; }
            }
            symbolInput.Text = selected.symbol ?? string.Empty;
            quantityInput.Text = Format(selected.quantity);
            priceInput.Text = Format(selected.price);
            feeInput.Text = Format(selected.fee);
            amountInput.Text = Format(selected.amount);
        }

        private void ClearInput()
        {
            dateInput.Value = DateTime.Today > dateInput.MinDate ? DateTime.Today : dateInput.MinDate;
            kindInput.SelectedIndex = 0;
            symbolInput.Text = string.Empty;
            quantityInput.Clear();
            priceInput.Clear();
            feeInput.Text = "0";
            amountInput.Clear();
            updateButton.Enabled = removeButton.Enabled = false;
        }

        private static string Format(double? value)
        {
            return value.HasValue ? value.Value.ToString("0.########", CultureInfo.InvariantCulture) : string.Empty;
        }

        private static string KindLabel(string kind)
        {
            switch (kind)
            {
                case "buy": return "买入";
                case "sell": return "卖出";
                case "dividend": return "现金分红";
                case "deposit": return "银证转入";
                case "withdraw": return "银证转出";
                case "fee": return "其他费用";
                default: return kind ?? string.Empty;
            }
        }

        private void ShowError(Exception ex)
        {
            MessageBox.Show(this, ex.Message, "记录未保存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
