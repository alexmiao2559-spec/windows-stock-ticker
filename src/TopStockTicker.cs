using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace WindowsStockTicker
{
    internal sealed class TickerConfig
    {
        public string[] symbols { get; set; }
        public string[] holdingSymbols { get; set; }
        public Dictionary<string, string> displayNames { get; set; }
        public int refreshSeconds { get; set; }
        public double pixelsPerSecond { get; set; }
        public int height { get; set; }
        public float fontSize { get; set; }
        public string fontFamily { get; set; }
        public string background { get; set; }
        public string upColor { get; set; }
        public string downColor { get; set; }
        public string neutralColor { get; set; }
        public string staleColor { get; set; }
        public string surfaceTop { get; set; }
        public string surfaceBottom { get; set; }
        public string dividerColor { get; set; }
        public string nameColor { get; set; }
        public string holdingNameColor { get; set; }
        public string priceColor { get; set; }
        public string controlBackground { get; set; }
        public string controlForeground { get; set; }
        public string accentPrimary { get; set; }
        public string accentSecondary { get; set; }
        public double opacity { get; set; }
        public int gap { get; set; }
    }

    internal sealed class Quote
    {
        public string Symbol;
        public string Name;
        public string Code;
        public double Price;
        public double Change;
        public double ChangePct;
        public string QuoteTime;
    }

    internal sealed class MinutePrices
    {
        public string TradingDate;
        public double[] Prices;
    }

    internal sealed class MinuteResponse
    {
        public int code { get; set; }
        public Dictionary<string, MinuteSymbolResponse> data { get; set; }
    }

    internal sealed class MinuteSymbolResponse
    {
        public MinuteDataResponse data { get; set; }
    }

    internal sealed class MinuteDataResponse
    {
        public string date { get; set; }
        public string[] data { get; set; }
    }

    internal sealed class TickerPerformanceItem
    {
        public string symbol { get; set; }
        public double? yearProfit { get; set; }
        public double? yearReturnPct { get; set; }
    }

    internal sealed class TickerPerformanceDocument
    {
        public int schemaVersion { get; set; }
        public string asOfDate { get; set; }
        public string source { get; set; }
        public double? yearProfit { get; set; }
        public double? yearReturnPct { get; set; }
        public TickerPerformanceItem[] items { get; set; }
    }

    internal sealed class PerformanceLoadResult
    {
        public string Status;
        public string Signature;
        public TickerPerformanceDocument Document;
        public Dictionary<string, TickerPerformanceItem> Items =
            new Dictionary<string, TickerPerformanceItem>(StringComparer.OrdinalIgnoreCase);
    }

    internal static class TickerPerformanceLoader
    {
        private static readonly Regex SymbolPattern = new Regex("^(sh|sz|bj)[0-9]{6}$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static PerformanceLoadResult LoadFile(string path)
        {
            if (!File.Exists(path))
            {
                return new PerformanceLoadResult { Status = "missing" };
            }
            try
            {
                if (new FileInfo(path).Length > 1024 * 1024)
                {
                    return new PerformanceLoadResult { Status = "invalid" };
                }
                return LoadJson(File.ReadAllText(path, Encoding.UTF8));
            }
            catch
            {
                return new PerformanceLoadResult { Status = "invalid" };
            }
        }

        internal static PerformanceLoadResult LoadJson(string json)
        {
            try
            {
                var document = new JavaScriptSerializer().Deserialize<TickerPerformanceDocument>(json);
                DateTime asOfDate;
                if (document == null || document.schemaVersion != 1 ||
                    !DateTime.TryParseExact(document.asOfDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out asOfDate) ||
                    asOfDate > DateTime.Today ||
                    string.IsNullOrWhiteSpace(document.source) ||
                    !IsFinite(document.yearProfit) || !IsFinite(document.yearReturnPct) ||
                    document.items == null || document.items.Length > 50)
                {
                    return new PerformanceLoadResult { Status = "invalid" };
                }
                var result = new PerformanceLoadResult { Status = "valid", Signature = json, Document = document };
                foreach (var item in document.items)
                {
                    if (item == null || !SymbolPattern.IsMatch(item.symbol ?? string.Empty) ||
                        !IsFinite(item.yearProfit) || !IsFinite(item.yearReturnPct) ||
                        result.Items.ContainsKey(item.symbol))
                    {
                        return new PerformanceLoadResult { Status = "invalid" };
                    }
                    result.Items.Add(item.symbol, item);
                }
                return result;
            }
            catch
            {
                return new PerformanceLoadResult { Status = "invalid" };
            }
        }

        private static bool IsFinite(double? value)
        {
            return value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);
        }
    }

    internal sealed class SignalPriceRange
    {
        public double low { get; set; }
        public double high { get; set; }
    }

    internal sealed class TickerSignal
    {
        public string symbol { get; set; }
        public string action { get; set; }
        public SignalPriceRange executionPrice { get; set; }
        public double? stopLoss { get; set; }
        public string validFrom { get; set; }
        public string expiresAt { get; set; }
        public string confidence { get; set; }
        public string reason { get; set; }
    }

    internal sealed class TickerSignalDocument
    {
        public int schemaVersion { get; set; }
        public string generatedAt { get; set; }
        public TickerSignal[] signals { get; set; }
    }

    internal sealed class SignalLoadResult
    {
        public string Status;
        public string GeneratedAt;
        public Dictionary<string, TickerSignal> Signals = new Dictionary<string, TickerSignal>(StringComparer.OrdinalIgnoreCase);
    }

    internal static class TickerSignalLoader
    {
        private static readonly Regex SymbolPattern = new Regex("^(sh|sz|bj)[0-9]{6}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static SignalLoadResult LoadFile(string path, DateTimeOffset nowUtc)
        {
            if (!File.Exists(path))
            {
                return NewResult("missing", null);
            }
            try
            {
                if (new FileInfo(path).Length > 1024 * 1024)
                {
                    return NewResult("invalid", null);
                }
                return LoadJson(File.ReadAllText(path, Encoding.UTF8), nowUtc);
            }
            catch
            {
                return NewResult("invalid", null);
            }
        }

        internal static SignalLoadResult LoadJson(string json, DateTimeOffset nowUtc)
        {
            TickerSignalDocument document;
            try
            {
                document = new JavaScriptSerializer().Deserialize<TickerSignalDocument>(json);
            }
            catch
            {
                return NewResult("invalid", null);
            }

            DateTimeOffset generatedAt;
            if (document == null || document.schemaVersion != 1 || document.signals == null || document.signals.Length > 500 ||
                !TryParseTimestamp(document.generatedAt, out generatedAt))
            {
                return NewResult("invalid", null);
            }
            generatedAt = generatedAt.ToUniversalTime();
            if (generatedAt > nowUtc.AddMinutes(5.0))
            {
                return NewResult("invalid", generatedAt.ToString("o", CultureInfo.InvariantCulture));
            }
            if (generatedAt < nowUtc.AddHours(-24.0))
            {
                return NewResult("stale", generatedAt.ToString("o", CultureInfo.InvariantCulture));
            }

            var result = NewResult("valid", generatedAt.ToString("o", CultureInfo.InvariantCulture));
            var seenSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var duplicateSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in document.signals)
            {
                if (candidate == null || !SymbolPattern.IsMatch(candidate.symbol ?? string.Empty))
                {
                    continue;
                }
                var candidateSymbol = candidate.symbol.Trim().ToLowerInvariant();
                if (!seenSymbols.Add(candidateSymbol))
                {
                    duplicateSymbols.Add(candidateSymbol);
                }
            }
            foreach (var signal in document.signals)
            {
                DateTimeOffset expiresAt;
                DateTimeOffset validFrom;
                if (!IsValidEntry(signal, generatedAt, nowUtc, out validFrom, out expiresAt))
                {
                    continue;
                }
                var symbol = signal.symbol.Trim().ToLowerInvariant();
                if (duplicateSymbols.Contains(symbol))
                {
                    continue;
                }
                signal.symbol = symbol;
                signal.action = signal.action.Trim().ToUpperInvariant();
                result.Signals.Add(symbol, signal);
            }
            return result;
        }

        private static bool IsValidEntry(TickerSignal signal, DateTimeOffset generatedAt, DateTimeOffset nowUtc,
            out DateTimeOffset validFrom, out DateTimeOffset expiresAt)
        {
            validFrom = generatedAt;
            expiresAt = DateTimeOffset.MinValue;
            if (signal == null || !SymbolPattern.IsMatch(signal.symbol ?? string.Empty) ||
                !(string.Equals(signal.action, "BUY", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(signal.action, "SELL", StringComparison.OrdinalIgnoreCase)) ||
                signal.executionPrice == null ||
                !IsFinitePositive(signal.executionPrice.low) ||
                !IsFinitePositive(signal.executionPrice.high) ||
                signal.executionPrice.low > signal.executionPrice.high ||
                !TryParseTimestamp(signal.expiresAt, out expiresAt))
            {
                return false;
            }
            expiresAt = expiresAt.ToUniversalTime();
            if (expiresAt <= nowUtc || expiresAt < generatedAt || expiresAt > generatedAt.AddHours(36.0))
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(signal.validFrom))
            {
                if (!TryParseTimestamp(signal.validFrom, out validFrom))
                {
                    return false;
                }
                validFrom = validFrom.ToUniversalTime();
                if (validFrom > expiresAt)
                {
                    return false;
                }
            }
            if (nowUtc < validFrom)
            {
                return false;
            }
            var isBuy = string.Equals(signal.action, "BUY", StringComparison.OrdinalIgnoreCase);
            if (isBuy && (!signal.stopLoss.HasValue || !IsFinitePositive(signal.stopLoss.Value) ||
                signal.stopLoss.Value >= signal.executionPrice.low))
            {
                return false;
            }
            if (!isBuy && signal.stopLoss.HasValue && !IsFinitePositive(signal.stopLoss.Value))
            {
                return false;
            }
            if (signal.confidence != null &&
                !(string.Equals(signal.confidence, "low", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(signal.confidence, "medium", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(signal.confidence, "high", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
            return true;
        }

        private static bool TryParseTimestamp(string value, out DateTimeOffset timestamp)
        {
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out timestamp);
        }

        private static bool IsFinitePositive(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value > 0.0;
        }

        private static SignalLoadResult NewResult(string status, string generatedAt)
        {
            return new SignalLoadResult { Status = status, GeneratedAt = generatedAt };
        }
    }

    internal static class QuoteClient
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public static List<Quote> Fetch(IEnumerable<string> symbols)
        {
            var symbolList = symbols.ToArray();
            var uri = "https://qt.gtimg.cn/q=" + string.Join(",", symbolList);
            byte[] bytes;
            using (var client = new WebClient())
            {
                client.Headers[HttpRequestHeader.UserAgent] = "Mozilla/5.0 WindowsStockTicker/1.0";
                bytes = client.DownloadData(uri);
            }

            var quotes = Parse(bytes);
            if (quotes.Count == 0)
            {
                throw new InvalidOperationException("No valid quote rows were returned.");
            }
            return quotes;
        }

        public static List<Quote> FetchForValidation(IEnumerable<string> symbols, int timeoutMilliseconds)
        {
            var symbolList = symbols.ToArray();
            var uri = "https://qt.gtimg.cn/q=" + string.Join(",", symbolList);
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.UserAgent = "Mozilla/5.0 WindowsStockTicker/1.0";
            request.Timeout = timeoutMilliseconds;
            request.ReadWriteTimeout = timeoutMilliseconds;
            using (var response = request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                return Parse(buffer.ToArray());
            }
        }

        public static List<Quote> Parse(byte[] bytes)
        {
            var text = Encoding.GetEncoding(936).GetString(bytes);
            var quotes = new List<Quote>();
            foreach (var line in text.Split(';'))
            {
                var match = Regex.Match(line, "v_(?<symbol>[^=]+)=\"(?<data>[^\"]*)\"");
                if (!match.Success)
                {
                    continue;
                }

                var fields = match.Groups["data"].Value.Split('~');
                if (fields.Length < 33 || string.IsNullOrWhiteSpace(fields[1]))
                {
                    continue;
                }

                double price;
                double change;
                double changePct;
                if (!double.TryParse(fields[3], NumberStyles.Float, Invariant, out price) ||
                    !double.TryParse(fields[31], NumberStyles.Float, Invariant, out change) ||
                    !double.TryParse(fields[32], NumberStyles.Float, Invariant, out changePct))
                {
                    continue;
                }

                quotes.Add(new Quote
                {
                    Symbol = match.Groups["symbol"].Value,
                    Name = fields[1],
                    Code = fields[2],
                    Price = price,
                    Change = change,
                    ChangePct = changePct,
                    QuoteTime = fields[30]
                });
            }
            return quotes;
        }
    }

    internal static class MinuteClient
    {
        public static MinutePrices Fetch(string symbol, int timeoutMilliseconds)
        {
            var uri = "https://web.ifzq.gtimg.cn/appstock/app/minute/query?code=" + Uri.EscapeDataString(symbol);
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.UserAgent = "Mozilla/5.0 WindowsStockTicker/1.0";
            request.Timeout = timeoutMilliseconds;
            request.ReadWriteTimeout = timeoutMilliseconds;
            using (var response = request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                return Parse(reader.ReadToEnd(), symbol);
            }
        }

        public static MinutePrices Parse(string json, string symbol)
        {
            try
            {
                var envelope = new JavaScriptSerializer().Deserialize<MinuteResponse>(json);
                MinuteSymbolResponse symbolData;
                DateTime tradingDate;
                if (envelope == null || envelope.code != 0 || envelope.data == null ||
                    !envelope.data.TryGetValue(symbol, out symbolData) || symbolData == null ||
                    symbolData.data == null ||
                    !DateTime.TryParseExact(symbolData.data.date, "yyyyMMdd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out tradingDate) ||
                    symbolData.data.data == null || symbolData.data.data.Length == 0 ||
                    symbolData.data.data.Length > 300)
                {
                    return null;
                }
                var prices = new List<double>(symbolData.data.data.Length);
                foreach (var row in symbolData.data.data)
                {
                    var fields = (row ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    double price;
                    if (fields.Length < 2 || !Regex.IsMatch(fields[0], "^[0-9]{4}$") ||
                        !double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out price) ||
                        double.IsNaN(price) || double.IsInfinity(price) || price <= 0.0)
                    {
                        return null;
                    }
                    prices.Add(price);
                }
                return new MinutePrices { TradingDate = symbolData.data.date, Prices = prices.ToArray() };
            }
            catch
            {
                return null;
            }
        }
    }

    internal static class TickerLayout
    {
        public const int ControlAreaWidth = 96;
        public const int TickerLeftWidth = 320;
        public const int TickerRightWidth = 280;
        public const int SparklineWidth = 72;
        public const int SparklineHeight = 26;
    }

    internal sealed class TickerControlsForm : Form
    {
        private const int WsExNoActivate = 0x08000000;
        private const int WsExToolWindow = 0x00000080;
        private readonly bool verifyUi;
        private readonly Button manageButton;
        private readonly Button minimizeButton;
        private readonly Button closeButton;
        private readonly Panel leftDivider;
        private readonly ToolTip buttonTip;
        private Color frameColor = Color.FromArgb(255, 135, 8);

        public event EventHandler ManageRequested;
        public event EventHandler MinimizeRequested;
        public event EventHandler CloseRequested;

        public TickerControlsForm(bool verifyUi)
        {
            this.verifyUi = verifyUi;
            Text = "Windows Stock Ticker Controls";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = verifyUi;
            TopMost = true;

            manageButton = CreateButton("+", "\u7ba1\u7406\u80a1\u7968");
            minimizeButton = CreateButton("\u2212", "\u9690\u85cf\u884c\u60c5\u6761");
            closeButton = CreateButton("\u00d7", "\u5173\u95ed\u884c\u60c5\u6761");
            manageButton.Font = new Font("Segoe UI Variable Display Semibold", 15.0f, FontStyle.Regular, GraphicsUnit.Point);
            minimizeButton.Font = new Font("Segoe UI Variable Display Semibold", 13.0f, FontStyle.Regular, GraphicsUnit.Point);
            closeButton.Font = new Font("Segoe UI Variable Display Semibold", 15.0f, FontStyle.Regular, GraphicsUnit.Point);
            buttonTip = new ToolTip();
            buttonTip.ShowAlways = true;
            buttonTip.SetToolTip(manageButton, "\u7ba1\u7406\u80a1\u7968\uff08\u6dfb\u52a0\u3001\u79fb\u9664\u6216\u6807\u8bb0\u6301\u4ed3\uff09");
            leftDivider = new Panel();
            leftDivider.TabStop = false;
            manageButton.Click += delegate
            {
                var handler = ManageRequested;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            };
            minimizeButton.Click += delegate
            {
                var handler = MinimizeRequested;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            };
            closeButton.Click += delegate
            {
                var handler = CloseRequested;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            };

            Controls.Add(manageButton);
            Controls.Add(minimizeButton);
            Controls.Add(closeButton);
            Controls.Add(leftDivider);
            Layout += delegate
            {
                var buttonWidth = ClientSize.Width / 3;
                manageButton.SetBounds(2, 2, Math.Max(0, buttonWidth - 2), Math.Max(0, ClientSize.Height - 4));
                minimizeButton.SetBounds(buttonWidth, 2, buttonWidth, Math.Max(0, ClientSize.Height - 4));
                closeButton.SetBounds(buttonWidth * 2, 2,
                    Math.Max(0, ClientSize.Width - buttonWidth * 2 - 2),
                    Math.Max(0, ClientSize.Height - 16));
                leftDivider.SetBounds(0, 10, 2, Math.Max(0, ClientSize.Height - 20));
                leftDivider.BringToFront();
            };
            Paint += delegate(object sender, PaintEventArgs args)
            {
                var width = ClientSize.Width;
                var height = ClientSize.Height;
                using (var frameBrush = new SolidBrush(frameColor))
                using (var framePen = new Pen(frameColor, 2.0f))
                {
                    args.Graphics.FillRectangle(frameBrush, 0, 0, width, 2);
                    args.Graphics.FillRectangle(frameBrush, 0, height - 2, Math.Max(0, width - 14), 2);
                    args.Graphics.FillRectangle(frameBrush, width - 2, 0, 2, Math.Max(0, height - 14));
                    args.Graphics.DrawLine(framePen, width - 14, height - 1, width - 1, height - 14);
                }
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                buttonTip.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= WsExNoActivate;
                if (!verifyUi) parameters.ExStyle |= WsExToolWindow;
                return parameters;
            }
        }

        internal void ApplyLayout(Rectangle screenBounds, int height)
        {
            Bounds = new Rectangle(
                screenBounds.Right - TickerLayout.ControlAreaWidth,
                screenBounds.Top,
                TickerLayout.ControlAreaWidth,
                height);
        }

        internal void ApplyAppearance(Color background, Color foreground, Color divider, Color accent)
        {
            frameColor = accent;
            BackColor = background;
            leftDivider.BackColor = accent;
            manageButton.BackColor = background;
            minimizeButton.BackColor = background;
            closeButton.BackColor = background;
            manageButton.ForeColor = accent;
            minimizeButton.ForeColor = foreground;
            closeButton.ForeColor = Color.FromArgb(255, 43, 36);
            manageButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(53, 34, 10);
            manageButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(83, 47, 8);
            minimizeButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(53, 34, 10);
            minimizeButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(83, 47, 8);
            closeButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(69, 16, 13);
            closeButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(107, 20, 14);
            Invalidate();
        }

        private static Button CreateButton(string text, string accessibleName)
        {
            var button = new Button();
            button.Text = text;
            button.AccessibleName = accessibleName;
            button.TabStop = false;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.UseVisualStyleBackColor = false;
            button.Margin = Padding.Empty;
            return button;
        }
    }

    internal sealed class TickerManagerForm : Form
    {
        private static readonly Regex SymbolPattern = new Regex("^(sh|sz|bj)[0-9]{6}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private readonly ListView symbolList;
        private readonly TextBox symbolInput;
        private readonly Button addButton;
        private readonly Button removeButton;
        private readonly Button saveButton;
        private readonly Label countLabel;
        private readonly Action<string[], string[]> saveSymbols;
        private readonly HashSet<string> initialSymbols;
        private readonly bool demo;
        private bool saving;

        public TickerManagerForm(string[] symbols, string[] holdings, List<Quote> quotes,
            Action<string[], string[]> saveSymbols, Action openTradeEntry, bool demo)
        {
            this.saveSymbols = saveSymbols;
            this.demo = demo;
            Text = "\u7ba1\u7406\u80a1\u7968\u00b7\u9876\u90e8\u8dd1\u9a6c\u706f";
            Font = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Regular, GraphicsUnit.Point);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            TopMost = true;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(520, 500);

            var explanation = new Label();
            explanation.Text = "\u52fe\u9009\u8868\u793a\u6301\u4ed3\uff0c\u540d\u79f0\u663e\u793a\u4e3a\u7d2b\u8272\u3002\u4e0b\u65b9\u5217\u8868\u5c31\u662f\u8dd1\u9a6c\u706f\u4e2d\u663e\u793a\u7684\u80a1\u7968\u3002";
            explanation.SetBounds(20, 16, 480, 36);

            symbolList = new ListView();
            symbolList.SetBounds(20, 58, 480, 310);
            symbolList.View = View.Details;
            symbolList.CheckBoxes = true;
            symbolList.FullRowSelect = true;
            symbolList.HideSelection = false;
            symbolList.MultiSelect = false;
            symbolList.Columns.Add("\u4ee3\u7801\uff08\u52fe\u9009\u4e3a\u6301\u4ed3\uff09", 200);
            symbolList.Columns.Add("\u540d\u79f0", 250);

            var nameBySymbol = (quotes ?? new List<Quote>())
                .Where(quote => quote != null && !string.IsNullOrEmpty(quote.Symbol))
                .GroupBy(quote => quote.Symbol, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.OrdinalIgnoreCase);
            var held = new HashSet<string>(holdings ?? new string[0], StringComparer.OrdinalIgnoreCase);
            initialSymbols = new HashSet<string>(symbols ?? new string[0], StringComparer.OrdinalIgnoreCase);
            foreach (var symbol in symbols ?? new string[0])
            {
                string name;
                nameBySymbol.TryGetValue(symbol, out name);
                AddItem(symbol, name, held.Contains(symbol));
            }
            symbolList.ItemChecked += delegate { UpdateCount(); };
            symbolList.SelectedIndexChanged += delegate { removeButton.Enabled = symbolList.SelectedItems.Count > 0; };

            var inputLabel = new Label();
            inputLabel.Text = "\u6dfb\u52a0\u80a1\u7968\u4ee3\u7801\uff08\u5982 sh699998\uff09";
            inputLabel.SetBounds(20, 384, 300, 24);
            symbolInput = new TextBox();
            symbolInput.SetBounds(20, 411, 180, 28);
            addButton = new Button();
            addButton.Text = "\u6dfb\u52a0\u5e76\u6807\u4e3a\u6301\u4ed3";
            addButton.SetBounds(210, 410, 145, 30);
            addButton.Click += delegate { AddFromInput(); };
            removeButton = new Button();
            removeButton.Text = "\u79fb\u9664\u6240\u9009";
            removeButton.SetBounds(365, 410, 135, 30);
            removeButton.Enabled = false;
            removeButton.Click += delegate { RemoveSelected(); };

            countLabel = new Label();
            countLabel.SetBounds(150, 461, 160, 25);
            var tradesButton = new Button();
            tradesButton.Text = "记录交易";
            tradesButton.SetBounds(20, 454, 120, 30);
            tradesButton.Click += delegate { if (openTradeEntry != null) openTradeEntry(); };
            saveButton = new Button();
            saveButton.Text = "\u4fdd\u5b58";
            saveButton.SetBounds(320, 454, 85, 30);
            saveButton.Click += delegate { Save(); };
            var cancelButton = new Button();
            cancelButton.Text = "\u53d6\u6d88";
            cancelButton.SetBounds(415, 454, 85, 30);
            cancelButton.DialogResult = DialogResult.Cancel;
            cancelButton.Click += delegate { Close(); };

            Controls.Add(explanation);
            Controls.Add(symbolList);
            Controls.Add(inputLabel);
            Controls.Add(symbolInput);
            Controls.Add(addButton);
            Controls.Add(removeButton);
            Controls.Add(countLabel);
            Controls.Add(tradesButton);
            Controls.Add(saveButton);
            Controls.Add(cancelButton);
            AcceptButton = addButton;
            CancelButton = cancelButton;
            Shown += delegate { Activate(); symbolInput.Focus(); };
            UpdateCount();
        }

        private void AddItem(string symbol, string name, bool isHolding)
        {
            if (symbolList.Items.Cast<ListViewItem>().Any(item =>
                string.Equals(item.Text, symbol, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }
            var newItem = new ListViewItem(symbol);
            newItem.SubItems.Add(string.IsNullOrWhiteSpace(name) ? "\u4fdd\u5b58\u540e\u83b7\u53d6\u540d\u79f0" : name);
            newItem.Checked = isHolding;
            symbolList.Items.Add(newItem);
        }

        private void AddFromInput()
        {
            var symbol = (symbolInput.Text ?? string.Empty).Trim().ToLowerInvariant();
            if (!SymbolPattern.IsMatch(symbol))
            {
                MessageBox.Show(this, "\u8bf7\u8f93\u5165 sh\u3001sz \u6216 bj \u52a0 6 \u4f4d\u6570\u5b57\u7684\u4ee3\u7801\u3002",
                    "\u4ee3\u7801\u683c\u5f0f\u4e0d\u6b63\u786e", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                symbolInput.Focus();
                return;
            }
            var existing = symbolList.Items.Cast<ListViewItem>().FirstOrDefault(item =>
                string.Equals(item.Text, symbol, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.Checked = true;
                existing.Selected = true;
                existing.EnsureVisible();
            }
            else
            {
                if (symbolList.Items.Count >= 50)
                {
                    MessageBox.Show(this, "\u6700\u591a\u663e\u793a 50 \u53ea\u80a1\u7968\u3002", "\u5df2\u8fbe\u4e0a\u9650",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                AddItem(symbol, null, true);
                var added = symbolList.Items[symbolList.Items.Count - 1];
                added.Selected = true;
                added.EnsureVisible();
            }
            symbolInput.Clear();
            symbolInput.Focus();
            UpdateCount();
        }

        private void RemoveSelected()
        {
            if (symbolList.SelectedItems.Count == 0)
            {
                return;
            }
            var index = symbolList.SelectedItems[0].Index;
            symbolList.Items.RemoveAt(index);
            if (symbolList.Items.Count > 0)
            {
                symbolList.Items[Math.Min(index, symbolList.Items.Count - 1)].Selected = true;
            }
            UpdateCount();
        }

        private void UpdateCount()
        {
            if (countLabel != null)
            {
                countLabel.Text = string.Format(CultureInfo.CurrentCulture,
                    "\u663e\u793a {0} \u53ea\uff0c\u6301\u4ed3 {1} \u53ea", symbolList.Items.Count,
                    symbolList.Items.Cast<ListViewItem>().Count(item => item.Checked));
            }
        }

        private void Save()
        {
            if (saving)
            {
                return;
            }
            var symbols = symbolList.Items.Cast<ListViewItem>().Select(item => item.Text).ToArray();
            var holdings = symbolList.Items.Cast<ListViewItem>().Where(item => item.Checked)
                .Select(item => item.Text).ToArray();
            if (symbols.Length == 0)
            {
                MessageBox.Show(this, "\u8bf7\u81f3\u5c11\u4fdd\u7559\u4e00\u53ea\u80a1\u7968\u3002", "\u5217\u8868\u4e0d\u80fd\u4e3a\u7a7a",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var newSymbols = symbols.Where(symbol => !initialSymbols.Contains(symbol)).ToArray();
            if (demo || newSymbols.Length == 0)
            {
                CommitSave(symbols, holdings);
                return;
            }

            saving = true;
            symbolList.Enabled = false;
            symbolInput.Enabled = false;
            addButton.Enabled = false;
            removeButton.Enabled = false;
            saveButton.Enabled = false;
            countLabel.Text = "\u6b63\u5728\u6838\u9a8c\u65b0\u4ee3\u7801\u2026";
            ThreadPool.QueueUserWorkItem(delegate
            {
                Exception validationError = null;
                string[] unknownSymbols = null;
                Dictionary<string, string> verifiedNames = null;
                try
                {
                    var returned = QuoteClient.FetchForValidation(newSymbols, 5000);
                    verifiedNames = returned.Where(quote => quote != null && !string.IsNullOrEmpty(quote.Symbol))
                        .GroupBy(quote => quote.Symbol, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.OrdinalIgnoreCase);
                    unknownSymbols = newSymbols.Where(symbol => !verifiedNames.ContainsKey(symbol)).ToArray();
                }
                catch (Exception ex)
                {
                    validationError = ex;
                }

                try
                {
                    if (IsDisposed || !IsHandleCreated)
                    {
                        return;
                    }
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (IsDisposed)
                        {
                            return;
                        }
                        if (validationError != null)
                        {
                            EndValidation();
                            MessageBox.Show(this, "\u65b0\u4ee3\u7801\u6682\u65f6\u65e0\u6cd5\u6838\u9a8c\uff0c\u8bf7\u7a0d\u540e\u91cd\u8bd5\u3002\n" + validationError.Message,
                                "\u6838\u9a8c\u5931\u8d25", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        if (unknownSymbols.Length > 0)
                        {
                            EndValidation();
                            MessageBox.Show(this, "\u672a\u627e\u5230\u8fd9\u4e9b\u4ee3\u7801\u7684\u884c\u60c5\uff1a" + string.Join("\u3001", unknownSymbols),
                                "\u4ee3\u7801\u65e0\u6548", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        foreach (ListViewItem item in symbolList.Items)
                        {
                            string name;
                            if (verifiedNames.TryGetValue(item.Text, out name))
                            {
                                item.SubItems[1].Text = name;
                            }
                        }
                        CommitSave(symbols, holdings);
                    });
                }
                catch (ObjectDisposedException)
                {
                }
                catch (InvalidOperationException)
                {
                }
            });
        }

        private void EndValidation()
        {
            saving = false;
            symbolList.Enabled = true;
            symbolInput.Enabled = true;
            addButton.Enabled = true;
            removeButton.Enabled = symbolList.SelectedItems.Count > 0;
            saveButton.Enabled = true;
            UpdateCount();
        }

        private void CommitSave(string[] symbols, string[] holdings)
        {
            try
            {
                saveSymbols(symbols, holdings);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                EndValidation();
                MessageBox.Show(this, ex.Message, "\u4fdd\u5b58\u5931\u8d25", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    internal sealed class TickerForm : Form
    {
        private const int MaxTickerBitmapWidth = 32000;
        private const int WmNcHitTest = 0x0084;
        private const int HtTransparent = -1;
        private const int WsExTransparent = 0x00000020;
        private const int WsExLayered = 0x00080000;
        private const int WsExNoActivate = 0x08000000;
        private const int WsExToolWindow = 0x00000080;
        private const uint LwaAlpha = 0x00000002;
        private const uint AbmNew = 0x00000000;
        private const uint AbmRemove = 0x00000001;
        private const uint AbmQueryPos = 0x00000002;
        private const uint AbmSetPos = 0x00000003;
        private const uint AbnPosChanged = 0x00000001;
        private const uint AbeTop = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AppBarData
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public NativeRect rc;
            public IntPtr lParam;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colorKey, byte alpha, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegisterWindowMessage(string messageName);

        [DllImport("shell32.dll", SetLastError = true)]
        private static extern UIntPtr SHAppBarMessage(uint message, ref AppBarData data);

        private readonly string configPath;
        private readonly string signalPath;
        private readonly string performancePath;
        private readonly string autoBasisPath;
        private readonly string tradeLedgerPath;
        private readonly bool verifyUi;
        private readonly string proofPath;
        private readonly EventWaitHandle stopEvent;
        private readonly EventWaitHandle showEvent;
        private readonly EventWaitHandle manageEvent;
        private readonly bool manageOnStart;
        private readonly System.Windows.Forms.Timer animationTimer;
        private readonly System.Windows.Forms.Timer refreshTimer;
        private readonly System.Windows.Forms.Timer minuteRefreshTimer;
        private readonly System.Windows.Forms.Timer stopTimer;
        private readonly Stopwatch clock;
        private readonly object quoteLock = new object();
        private readonly ContextMenuStrip trayMenu;
        private readonly NotifyIcon trayIcon;
        private readonly ToolStripMenuItem visibilityMenuItem;
        private readonly TickerControlsForm controlsForm;
        private readonly StringFormat textFormat;
        private readonly bool demo;
        private Bitmap clockBitmap;
        private string clockBitmapKey;
        private TickerManagerForm managerForm;
        private TickerTradeEntryForm tradeForm;
        private TickerConfig config;
        private List<Quote> quotes = new List<Quote>();
        private HashSet<string> holdingSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> displayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, MinutePrices> minutePrices = new Dictionary<string, MinutePrices>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, TickerSignal> signals = new Dictionary<string, TickerSignal>(StringComparer.OrdinalIgnoreCase);
        private string signalStatus = "missing";
        private string signalGeneratedAt;
        private TickerPerformanceDocument performance;
        private Dictionary<string, TickerPerformanceItem> performanceItems =
            new Dictionary<string, TickerPerformanceItem>(StringComparer.OrdinalIgnoreCase);
        private string performanceStatus = "missing";
        private string performanceSignature;
        private bool performanceEstimated;
        private string performanceQuoteDate;
        private double? performanceEffectiveRateBase;
        private int performanceAppliedTradeCount;
        private string autoCalculationStatus = "not-run";
        private Font nameFont;
        private Font priceFont;
        private Font changeFont;
        private Font signalFont;
        private Font performanceLabelFont;
        private Font clockFont;
        private Font linkFont;
        private Bitmap backgroundBitmap;
        private Bitmap tickerBitmap;
        private Color upColor;
        private Color downColor;
        private Color neutralColor;
        private Color staleColor;
        private Color surfaceTopColor;
        private Color surfaceBottomColor;
        private Color dividerColor;
        private Color nameColor;
        private Color holdingNameColor;
        private Color priceColor;
        private Color controlBackgroundColor;
        private Color controlForegroundColor;
        private Color accentPrimaryColor;
        private Color accentSecondaryColor;
        private double offset;
        private int cycleWidth = 1;
        private int lastPaintOffset = int.MinValue;
        private uint appBarCallbackMessage;
        private bool appBarRegistered;
        private bool applyingAppBarPosition;
        private Rectangle appBarBounds;
        private long previousTicks;
        private int refreshing;
        private int minuteRefreshing;
        private int configVersion;
        private bool stale;
        private float renderDpiX = 96.0f;
        private float renderDpiY = 96.0f;

        public TickerForm(string configPath, bool verifyUi, string proofPath, EventWaitHandle stopEvent,
            EventWaitHandle showEvent, EventWaitHandle manageEvent, bool manageOnStart, bool demo)
        {
            this.configPath = configPath;
            signalPath = Path.Combine(Path.GetDirectoryName(configPath), "ticker-signals.json");
            performancePath = Path.Combine(Path.GetDirectoryName(configPath), "ticker-performance.json");
            autoBasisPath = Path.Combine(Path.GetDirectoryName(configPath), "ticker-auto-basis.json");
            tradeLedgerPath = Path.Combine(Path.GetDirectoryName(configPath), "ticker-trades.json");
            this.demo = demo;
            this.verifyUi = verifyUi;
            this.proofPath = proofPath;
            this.stopEvent = stopEvent;
            this.showEvent = showEvent;
            this.manageEvent = manageEvent;
            this.manageOnStart = manageOnStart;

            Text = "Windows Stock Ticker";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = verifyUi;
            DoubleBuffered = true;
            KeyPreview = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);

            textFormat = new StringFormat(StringFormat.GenericTypographic);
            textFormat.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoClip;

            controlsForm = new TickerControlsForm(verifyUi);
            controlsForm.ManageRequested += delegate { OpenManager(); };
            controlsForm.MinimizeRequested += delegate { HideTicker(); };
            controlsForm.CloseRequested += delegate { CloseTicker(); };

            trayMenu = new ContextMenuStrip();
            visibilityMenuItem = new ToolStripMenuItem("\u9690\u85cf");
            visibilityMenuItem.Click += delegate { ToggleTickerVisibility(); };
            trayMenu.Items.Add(visibilityMenuItem);
            trayMenu.Items.Add("\u7ba1\u7406\u80a1\u7968\u2026", null, delegate { OpenManager(); });
            trayMenu.Items.Add("\u8bb0\u5f55\u4e70\u5356\u4e0e\u8d44\u91d1\u2026", null, delegate { OpenTradeEntry(); });
            trayMenu.Items.Add("\u91cd\u8f7d\u914d\u7f6e", null, delegate { ReloadConfig(); });
            trayMenu.Items.Add("\u9000\u51fa", null, delegate { CloseTicker(); });
            trayIcon = new NotifyIcon();
            trayIcon.Text = "A \u80a1\u9876\u90e8\u8dd1\u9a6c\u706f";
            trayIcon.Icon = SystemIcons.Information;
            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.Visible = true;
            trayIcon.DoubleClick += delegate { ShowTicker(); };

            animationTimer = new System.Windows.Forms.Timer();
            animationTimer.Interval = 16;
            animationTimer.Tick += Animate;

            refreshTimer = new System.Windows.Forms.Timer();
            refreshTimer.Tick += delegate { BeginRefresh(); };

            minuteRefreshTimer = new System.Windows.Forms.Timer();
            minuteRefreshTimer.Interval = 60000;
            minuteRefreshTimer.Tick += delegate { BeginMinuteRefresh(); };

            stopTimer = new System.Windows.Forms.Timer();
            stopTimer.Interval = 200;
            stopTimer.Tick += delegate
            {
                UpdateClockBitmap();
                if (this.stopEvent.WaitOne(0))
                {
                    CloseTicker();
                }
                else if (this.manageEvent.WaitOne(0))
                {
                    OpenManager();
                }
                else if (this.showEvent.WaitOne(0))
                {
                    ShowTicker();
                }
            };

            clock = Stopwatch.StartNew();
            Load += delegate
            {
                ReloadConfig();
                animationTimer.Start();
                refreshTimer.Start();
                minuteRefreshTimer.Start();
                stopTimer.Start();
                BeginRefresh();
                BeginMinuteRefresh();
            };
            Shown += delegate
            {
                if (!controlsForm.Visible)
                {
                    controlsForm.Show(this);
                }
                WriteRuntimeProof();
                if (manageOnStart)
                {
                    BeginInvoke((MethodInvoker)OpenManager);
                }
            };
            Resize += delegate
            {
                if (config != null && ClientSize.Width > 0 && ClientSize.Height > 0)
                {
                    RebuildBackgroundBitmap();
                    RecalculateWidth();
                    Invalidate();
                }
            };
        }

        private Font NewTickerFont(string family, float size)
        {
            return new Font(family, size, FontStyle.Bold, GraphicsUnit.Point);
        }

        protected override bool ShowWithoutActivation
        {
            get { return !verifyUi; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= WsExTransparent | WsExLayered | WsExNoActivate;
                if (!verifyUi)
                {
                    parameters.ExStyle |= WsExToolWindow;
                }
                return parameters;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetLayeredWindowAttributes(Handle, 0, 255, LwaAlpha);
            RegisterAppBar();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            UnregisterAppBar();
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message message)
        {
            if (appBarCallbackMessage != 0 && (uint)message.Msg == appBarCallbackMessage)
            {
                if ((uint)message.WParam.ToInt64() == AbnPosChanged)
                {
                    ApplyAppBarPosition();
                }
                return;
            }
            if (message.Msg == WmNcHitTest)
            {
                message.Result = new IntPtr(HtTransparent);
                return;
            }
            base.WndProc(ref message);
        }

        private AppBarData CreateAppBarData()
        {
            return new AppBarData
            {
                cbSize = Marshal.SizeOf(typeof(AppBarData)),
                hWnd = Handle,
                uCallbackMessage = appBarCallbackMessage,
                uEdge = AbeTop
            };
        }

        private void RegisterAppBar()
        {
            if (appBarRegistered || !IsHandleCreated)
            {
                return;
            }
            if (appBarCallbackMessage == 0)
            {
                appBarCallbackMessage = RegisterWindowMessage("WindowsStockTickerAppBarMessage");
            }
            var data = CreateAppBarData();
            appBarRegistered = SHAppBarMessage(AbmNew, ref data).ToUInt64() != 0;
        }

        private void ApplyAppBarPosition()
        {
            if (!appBarRegistered || config == null || applyingAppBarPosition || !IsHandleCreated)
            {
                return;
            }
            applyingAppBarPosition = true;
            try
            {
                var screenBounds = Screen.PrimaryScreen.Bounds;
                var data = CreateAppBarData();
                data.rc = new NativeRect
                {
                    Left = screenBounds.Left,
                    Top = screenBounds.Top,
                    Right = screenBounds.Right,
                    Bottom = screenBounds.Top + config.height
                };
                SHAppBarMessage(AbmQueryPos, ref data);
                data.rc.Bottom = data.rc.Top + config.height;
                SHAppBarMessage(AbmSetPos, ref data);

                appBarBounds = Rectangle.FromLTRB(data.rc.Left, data.rc.Top, data.rc.Right, data.rc.Bottom);
                Bounds = new Rectangle(
                    appBarBounds.Left,
                    appBarBounds.Top,
                    Math.Max(1, appBarBounds.Width - TickerLayout.ControlAreaWidth),
                    appBarBounds.Height);
                controlsForm.ApplyLayout(appBarBounds, appBarBounds.Height);
            }
            finally
            {
                applyingAppBarPosition = false;
            }
        }

        private void UnregisterAppBar()
        {
            if (!appBarRegistered || !IsHandleCreated)
            {
                return;
            }
            var data = CreateAppBarData();
            SHAppBarMessage(AbmRemove, ref data);
            appBarRegistered = false;
            appBarBounds = Rectangle.Empty;
        }

        private void HideTicker()
        {
            animationTimer.Stop();
            UnregisterAppBar();
            controlsForm.Hide();
            Hide();
            visibilityMenuItem.Text = "\u663e\u793a";
            WriteRuntimeProof();
        }

        private void ShowTicker()
        {
            Show();
            WindowState = FormWindowState.Normal;
            RegisterAppBar();
            ApplyAppBarPosition();
            TopMost = true;
            if (!controlsForm.Visible)
            {
                controlsForm.Show(this);
            }
            controlsForm.TopMost = true;
            previousTicks = 0;
            animationTimer.Start();
            Invalidate();
            visibilityMenuItem.Text = "\u9690\u85cf";
            WriteRuntimeProof();
        }

        private void CloseTicker()
        {
            if (managerForm != null && !managerForm.IsDisposed)
            {
                managerForm.Close();
            }
            animationTimer.Stop();
            refreshTimer.Stop();
            stopTimer.Stop();
            UnregisterAppBar();
            controlsForm.Close();
            Close();
        }

        private void ToggleTickerVisibility()
        {
            if (Visible && WindowState != FormWindowState.Minimized)
            {
                HideTicker();
            }
            else
            {
                ShowTicker();
            }
        }

        private void OpenManager()
        {
            if (config == null)
            {
                return;
            }
            if (managerForm != null && !managerForm.IsDisposed)
            {
                managerForm.BringToFront();
                managerForm.Activate();
                return;
            }
            var manager = new TickerManagerForm(config.symbols, config.holdingSymbols,
                GetQuoteSnapshot(), SaveManagedSymbols, OpenTradeEntry, demo);
            managerForm = manager;
            manager.FormClosed += delegate
            {
                if (ReferenceEquals(managerForm, manager))
                {
                    managerForm = null;
                }
                manager.Dispose();
            };
            manager.Show();
            manager.BringToFront();
            manager.Activate();
        }

        private void OpenTradeEntry()
        {
            if (config == null)
            {
                return;
            }
            if (tradeForm != null && !tradeForm.IsDisposed)
            {
                tradeForm.BringToFront();
                tradeForm.Activate();
                return;
            }
            var anchor = TickerPerformanceLoader.LoadFile(performancePath);
            if (anchor.Document == null)
            {
                MessageBox.Show("年度基准数据不可用。", "记录交易", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var editor = new TickerTradeEntryForm(tradeLedgerPath, anchor.Document.asOfDate,
                config.symbols, delegate { BeginRefresh(); });
            tradeForm = editor;
            editor.FormClosed += delegate
            {
                if (ReferenceEquals(tradeForm, editor)) tradeForm = null;
                editor.Dispose();
            };
            editor.Show();
            editor.BringToFront();
            editor.Activate();
        }

        private void SaveManagedSymbols(string[] symbols, string[] holdings)
        {
            var serializer = new JavaScriptSerializer();
            var document = serializer.DeserializeObject(File.ReadAllText(configPath, Encoding.UTF8)) as Dictionary<string, object>;
            if (document == null)
            {
                throw new InvalidOperationException("ticker-config.json \u683c\u5f0f\u4e0d\u6b63\u786e\u3002");
            }
            document["symbols"] = symbols;
            document["holdingSymbols"] = holdings;
            var updatedJson = serializer.Serialize(document);
            ValidateConfig(serializer.Deserialize<TickerConfig>(updatedJson));

            var saveBase = Path.Combine(Path.GetDirectoryName(configPath),
                ".ticker-config-" + Guid.NewGuid().ToString("N"));
            var tempPath = saveBase + ".tmp";
            var backupPath = saveBase + ".bak";
            var applied = false;
            try
            {
                File.WriteAllText(tempPath, updatedJson + Environment.NewLine, new UTF8Encoding(false));
                File.Replace(tempPath, configPath, backupPath);
                try
                {
                    ReloadConfig(true);
                    applied = true;
                }
                catch (Exception reloadError)
                {
                    try
                    {
                        File.Replace(backupPath, configPath, null);
                        ReloadConfig(true);
                    }
                    catch (Exception restoreError)
                    {
                        throw new InvalidOperationException(
                            "\u65b0\u914d\u7f6e\u65e0\u6cd5\u5e94\u7528\uff0c\u65e7\u914d\u7f6e\u4e5f\u65e0\u6cd5\u81ea\u52a8\u6062\u590d\u3002\u5907\u4efd\u6587\u4ef6\uff1a" +
                            backupPath, new AggregateException(reloadError, restoreError));
                    }
                    throw new InvalidOperationException("\u65b0\u914d\u7f6e\u65e0\u6cd5\u5e94\u7528\uff0c\u5df2\u6062\u590d\u65e7\u914d\u7f6e\u3002", reloadError);
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch (IOException) { }
                }
                if (applied && File.Exists(backupPath))
                {
                    try { File.Delete(backupPath); } catch (IOException) { }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (managerForm != null && !managerForm.IsDisposed) managerForm.Close();
                if (tradeForm != null && !tradeForm.IsDisposed) tradeForm.Close();
                trayIcon.Visible = false;
                trayIcon.Dispose();
                trayMenu.Dispose();
                controlsForm.Dispose();
                animationTimer.Dispose();
                refreshTimer.Dispose();
                minuteRefreshTimer.Dispose();
                stopTimer.Dispose();
                UnregisterAppBar();
                DisposeRenderCaches();
                DisposeFonts();
                textFormat.Dispose();
            }
            base.Dispose(disposing);
        }

        private void ReloadConfig(bool throwOnError = false)
        {
            try
            {
                var json = File.ReadAllText(configPath, Encoding.UTF8);
                var loaded = new JavaScriptSerializer().Deserialize<TickerConfig>(json);
                ValidateConfig(loaded);
                config = loaded;
                holdingSymbols = new HashSet<string>(config.holdingSymbols ?? new string[0], StringComparer.OrdinalIgnoreCase);
                displayNames = config.displayNames == null
                    ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string>(config.displayNames, StringComparer.OrdinalIgnoreCase);
                var visibleSymbols = new HashSet<string>(config.symbols, StringComparer.OrdinalIgnoreCase);
                lock (quoteLock)
                {
                    quotes = quotes.Where(quote => quote != null && visibleSymbols.Contains(quote.Symbol ?? string.Empty)).ToList();
                }
                minutePrices = minutePrices.Where(entry => visibleSymbols.Contains(entry.Key))
                    .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);
                Interlocked.Increment(ref configVersion);

                DisposeFonts();
                nameFont = new Font(config.fontFamily, config.fontSize, FontStyle.Regular, GraphicsUnit.Point);
                priceFont = NewTickerFont("Segoe UI Variable Text", config.fontSize + 0.5f);
                changeFont = NewTickerFont("Segoe UI Variable Text", Math.Max(8.0f, config.fontSize - 1.0f));
                signalFont = NewTickerFont("Microsoft YaHei UI", Math.Max(8.0f, config.fontSize - 2.0f));
                performanceLabelFont = NewTickerFont("Microsoft YaHei UI", Math.Max(8.0f, config.fontSize - 1.0f));
                clockFont = NewTickerFont("Georgia", Math.Max(11.0f, config.fontSize + 1.0f));
                linkFont = NewTickerFont("Georgia", Math.Max(10.0f, config.fontSize - 0.5f));
                clockBitmapKey = null;
                upColor = ColorTranslator.FromHtml(config.upColor);
                downColor = ColorTranslator.FromHtml(config.downColor);
                neutralColor = ColorTranslator.FromHtml(config.neutralColor);
                staleColor = ColorTranslator.FromHtml(config.staleColor);
                surfaceTopColor = ParseColor(config.surfaceTop, "#111A24");
                surfaceBottomColor = ParseColor(config.surfaceBottom, config.background);
                dividerColor = ParseColor(config.dividerColor, "#283644");
                nameColor = ParseColor(config.nameColor, "#AAB7C5");
                holdingNameColor = ParseColor(config.holdingNameColor, "#C084FC");
                priceColor = ParseColor(config.priceColor, "#F3F6F9");
                controlBackgroundColor = ParseColor(config.controlBackground, "#0D151E");
                controlForegroundColor = ParseColor(config.controlForeground, "#91A0AE");
                accentPrimaryColor = ParseColor(config.accentPrimary, "#25D9FF");
                accentSecondaryColor = ParseColor(config.accentSecondary, "#A855F7");
                BackColor = surfaceBottomColor;
                Opacity = config.opacity;
                SetLayeredWindowAttributes(Handle, 0, 255, LwaAlpha);
                RegisterAppBar();
                ApplyAppBarPosition();
                controlsForm.ApplyAppearance(controlBackgroundColor, controlForegroundColor, dividerColor, accentPrimaryColor);
                refreshTimer.Interval = Math.Max(1, config.refreshSeconds) * 1000;
                offset = 0.0;
                RebuildBackgroundBitmap();
                UpdateClockBitmap();
                RecalculateWidth();
                Invalidate();
                BeginRefresh();
                BeginMinuteRefresh();
                WriteRuntimeProof();
            }
            catch (Exception ex)
            {
                if (throwOnError)
                {
                    throw;
                }
                MessageBox.Show(ex.Message, "Ticker config error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        internal static void ValidateConfig(TickerConfig value)
        {
            if (value == null || value.symbols == null || value.symbols.Length == 0)
            {
                throw new InvalidOperationException("ticker-config.json must contain at least one symbol.");
            }
            if (value.symbols.Length > 50)
            {
                throw new InvalidOperationException("ticker-config.json supports at most 50 symbols.");
            }
            foreach (var symbol in value.symbols)
            {
                if (!Regex.IsMatch(symbol ?? string.Empty, "^(sh|sz|bj)[0-9]{6}$"))
                {
                    throw new InvalidOperationException("Invalid symbol: " + symbol);
                }
            }
            if (value.symbols.Distinct(StringComparer.OrdinalIgnoreCase).Count() != value.symbols.Length)
            {
                throw new InvalidOperationException("Duplicate ticker symbol.");
            }
            var configuredHoldings = value.holdingSymbols ?? new string[0];
            if (configuredHoldings.Length > 50)
            {
                throw new InvalidOperationException("ticker-config.json supports at most 50 holding symbols.");
            }
            foreach (var symbol in configuredHoldings)
            {
                if (!Regex.IsMatch(symbol ?? string.Empty, "^(sh|sz|bj)[0-9]{6}$"))
                {
                    throw new InvalidOperationException("Invalid holding symbol: " + symbol);
                }
            }
            if (configuredHoldings.Distinct(StringComparer.OrdinalIgnoreCase).Count() != configuredHoldings.Length ||
                configuredHoldings.Any(symbol => !value.symbols.Contains(symbol, StringComparer.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Holding symbols must be unique and present in the ticker list.");
            }
            if (value.displayNames != null && (value.displayNames.Count > 50 ||
                value.displayNames.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != value.displayNames.Count ||
                value.displayNames.Any(entry =>
                    !Regex.IsMatch(entry.Key ?? string.Empty, "^(sh|sz|bj)[0-9]{6}$") ||
                    string.IsNullOrWhiteSpace(entry.Value) || entry.Value.Length > 16 ||
                    entry.Value.Any(char.IsControl))))
            {
                throw new InvalidOperationException("Invalid displayNames entry in ticker-config.json.");
            }
            if (value.height < 20 || value.height > 120 || value.fontSize < 8 || value.fontSize > 48 ||
                value.pixelsPerSecond <= 0 || value.refreshSeconds < 1 || value.opacity <= 0 || value.opacity > 1)
            {
                throw new InvalidOperationException("One or more ticker display settings are out of range.");
            }
        }

        private sealed class PerformanceUpdate
        {
            public PerformanceLoadResult State;
            public TickerAutoPerformanceResult Auto;
            public string Status;
        }

        private PerformanceUpdate CalculatePerformance(PerformanceLoadResult official, IList<Quote> latestQuotes)
        {
            var update = new PerformanceUpdate
            {
                State = new PerformanceLoadResult { Status = "auto-unavailable", Signature = "auto-unavailable" },
                Status = "auto-unavailable"
            };
            if (official == null || official.Document == null)
            {
                update.Status = "official-invalid";
                return update;
            }
            try
            {
                var trades = TickerTradeLedger.Load(tradeLedgerPath, official.Document.asOfDate);
                var calculated = TickerAutoPerformance.TryCalculate(autoBasisPath,
                    official.Document, trades, latestQuotes);
                if (calculated == null)
                {
                    return update;
                }
                update.Auto = calculated;
                update.Status = calculated.Status;
                if (calculated.IsEstimate)
                {
                    var json = new JavaScriptSerializer().Serialize(calculated.Document);
                    var validated = TickerPerformanceLoader.LoadJson(json);
                    if (validated.Document == null)
                    {
                        update.Auto = null;
                        update.Status = "estimate-invalid";
                        return update;
                    }
                    validated.Status = "estimated";
                    update.State = validated;
                }
                else
                {
                    update.State = official;
                }
            }
            catch
            {
                update.Auto = null;
                update.Status = "auto-input-invalid";
            }
            return update;
        }

        private string[] BuildFetchSymbols(string[] displaySymbols, PerformanceLoadResult official)
        {
            var needed = new HashSet<string>(displaySymbols, StringComparer.OrdinalIgnoreCase);
            if (official != null && official.Document != null)
            {
                foreach (var item in official.Document.items)
                {
                    needed.Add(item.symbol);
                }
                try
                {
                    var trades = TickerTradeLedger.Load(tradeLedgerPath, official.Document.asOfDate);
                    foreach (var entry in trades.entries)
                    {
                        if (!string.IsNullOrEmpty(entry.symbol)) needed.Add(entry.symbol);
                    }
                }
                catch
                {
                    // The estimate path reports invalid input; quotes remain available.
                }
            }
            return needed.ToArray();
        }

        private void BeginRefresh()
        {
            if (config == null || Interlocked.Exchange(ref refreshing, 1) != 0)
            {
                return;
            }
            var displaySymbols = config.symbols.ToArray();
            var version = Interlocked.CompareExchange(ref configVersion, 0, 0);
            ThreadPool.QueueUserWorkItem(delegate
            {
                var newSignalState = TickerSignalLoader.LoadFile(signalPath, DateTimeOffset.UtcNow);
                var officialPerformance = TickerPerformanceLoader.LoadFile(performancePath);
                try
                {
                    var fetchSymbols = BuildFetchSymbols(displaySymbols, officialPerformance);
                    var newQuotes = demo ? DemoQuotes.ForSymbols(fetchSymbols) : QuoteClient.Fetch(fetchSymbols);
                    var performanceUpdate = CalculatePerformance(officialPerformance, newQuotes);
                    TryPostToUi(delegate
                    {
                        if (version != configVersion)
                        {
                            return;
                        }
                        lock (quoteLock)
                        {
                            var bySymbol = newQuotes.GroupBy(quote => quote.Symbol,
                                StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key,
                                group => group.First(), StringComparer.OrdinalIgnoreCase);
                            quotes = displaySymbols.Where(bySymbol.ContainsKey)
                                .Select(symbol => bySymbol[symbol]).ToList();
                            stale = false;
                            ApplySignalState(newSignalState);
                        }
                        if (ApplyPerformanceState(performanceUpdate))
                        {
                            RebuildBackgroundBitmap();
                        }
                        RecalculateWidth();
                        Invalidate();
                        WriteRuntimeProof();
                    });
                }
                catch
                {
                    TryPostToUi(delegate
                    {
                        if (version != configVersion)
                        {
                            return;
                        }
                        lock (quoteLock)
                        {
                            stale = true;
                            ApplySignalState(newSignalState);
                        }
                        if (ApplyPerformanceState(new PerformanceUpdate
                        {
                            State = new PerformanceLoadResult
                            {
                                Status = "quote-unavailable",
                                Signature = "quote-unavailable"
                            },
                            Status = "quote-unavailable"
                        }))
                        {
                            RebuildBackgroundBitmap();
                        }
                        RecalculateWidth();
                        Invalidate();
                        WriteRuntimeProof();
                    });
                }
                finally
                {
                    Interlocked.Exchange(ref refreshing, 0);
                    if (version != Interlocked.CompareExchange(ref configVersion, 0, 0))
                    {
                        TryPostToUi(delegate { BeginRefresh(); });
                    }
                }
            });
        }

        private void BeginMinuteRefresh()
        {
            if (config == null || Interlocked.Exchange(ref minuteRefreshing, 1) != 0)
            {
                return;
            }
            var symbols = config.symbols.ToArray();
            var version = Interlocked.CompareExchange(ref configVersion, 0, 0);
            ThreadPool.QueueUserWorkItem(delegate
            {
                var next = new Dictionary<string, MinutePrices>(StringComparer.OrdinalIgnoreCase);
                var gate = new object();
                try
                {
                    Parallel.ForEach(symbols, new ParallelOptions { MaxDegreeOfParallelism = 3 }, symbol =>
                    {
                        MinutePrices series = null;
                        try { series = demo ? DemoQuotes.Minutes(symbol) : MinuteClient.Fetch(symbol, 3000); } catch { }
                        if (series != null)
                        {
                            lock (gate) { next[symbol] = series; }
                        }
                    });
                }
                catch
                {
                    next.Clear();
                }
                finally
                {
                    TryPostToUi(delegate
                    {
                        if (version != configVersion)
                        {
                            return;
                        }
                        minutePrices = next;
                        RecalculateWidth();
                        Invalidate();
                        WriteRuntimeProof();
                    });
                    Interlocked.Exchange(ref minuteRefreshing, 0);
                    if (version != Interlocked.CompareExchange(ref configVersion, 0, 0))
                    {
                        TryPostToUi(delegate { BeginMinuteRefresh(); });
                    }
                }
            });
        }

        private void ApplySignalState(SignalLoadResult state)
        {
            signals = new Dictionary<string, TickerSignal>(state.Signals, StringComparer.OrdinalIgnoreCase);
            signalStatus = state.Status;
            signalGeneratedAt = state.GeneratedAt;
        }

        private bool ApplyPerformanceState(PerformanceUpdate update)
        {
            var state = update.State;
            var isEstimate = update.Auto != null && update.Auto.IsEstimate;
            var changed = performanceStatus != state.Status ||
                !string.Equals(performanceSignature, state.Signature, StringComparison.Ordinal) ||
                performanceEstimated != isEstimate;
            autoCalculationStatus = update.Status;
            performanceEstimated = isEstimate;
            performanceQuoteDate = update.Auto == null ? null : update.Auto.QuoteDate;
            performanceEffectiveRateBase = update.Auto == null ? (double?)null : update.Auto.EffectiveRateBase;
            performanceAppliedTradeCount = update.Auto == null ? 0 : update.Auto.AppliedTradeCount;
            if (!changed)
            {
                return false;
            }
            performanceStatus = state.Status;
            performanceSignature = state.Signature;
            performance = state.Document;
            performanceItems = new Dictionary<string, TickerPerformanceItem>(state.Items,
                StringComparer.OrdinalIgnoreCase);
            return true;
        }

        private void TryPostToUi(MethodInvoker action)
        {
            if (IsDisposed || Disposing || !IsHandleCreated)
            {
                return;
            }
            try
            {
                BeginInvoke(action);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void Animate(object sender, EventArgs e)
        {
            if (config == null || tickerBitmap == null || cycleWidth <= 0)
            {
                return;
            }
            var now = clock.ElapsedTicks;
            if (previousTicks == 0)
            {
                previousTicks = now;
                return;
            }
            var seconds = Math.Min((double)(now - previousTicks) / Stopwatch.Frequency, 0.05);
            previousTicks = now;
            offset -= config.pixelsPerSecond * seconds;
            if (offset <= -cycleWidth)
            {
                offset = -((-offset) % cycleWidth);
            }
            var paintOffset = (int)Math.Floor(offset);
            if (paintOffset == lastPaintOffset)
            {
                return;
            }
            lastPaintOffset = paintOffset;
            Invalidate(new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));
        }

        private void RecalculateWidth()
        {
            if (nameFont == null || priceFont == null || changeFont == null || signalFont == null || ClientSize.Height <= 0)
            {
                return;
            }

            var snapshot = GetQuoteSnapshot();
            var signalSnapshot = GetSignalSnapshot();
            if (snapshot.Count == 0)
            {
                snapshot.Add(new Quote { Name = "QUOTE UNAVAILABLE" });
            }

            int nextWidth;
            using (var measureBitmap = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
            {
                ApplyWindowDpi(measureBitmap);
                using (var graphics = Graphics.FromImage(measureBitmap))
                {
                    graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                    float width = 0.0f;
                    foreach (var quote in snapshot)
                    {
                        TickerSignal signal;
                        signalSnapshot.TryGetValue(quote.Symbol ?? string.Empty, out signal);
                        width += MeasureQuoteWidth(graphics, quote, signal);
                    }
                    width += MeasureStatusWidth(graphics, "DATA STALE");
                    nextWidth = Math.Max((int)Math.Ceiling(width + config.gap), 1);
                }
            }
            if (nextWidth > MaxTickerBitmapWidth)
            {
                throw new InvalidOperationException("Ticker content is too wide for the render cache.");
            }

            var nextBitmap = new Bitmap(nextWidth, ClientSize.Height, PixelFormat.Format32bppPArgb);
            nextBitmap.SetResolution(renderDpiX, renderDpiY);
            using (var graphics = Graphics.FromImage(nextBitmap))
            {
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                RenderBaseBackground(graphics, new Rectangle(0, 0, nextWidth, ClientSize.Height));
                DrawSequence(graphics, 0.0f, snapshot, signalSnapshot, ClientSize.Height);
            }

            var oldBitmap = tickerBitmap;
            tickerBitmap = nextBitmap;
            cycleWidth = nextWidth;
            if (oldBitmap != null)
            {
                oldBitmap.Dispose();
            }
            if (cycleWidth > 0)
            {
                offset = -((-offset) % cycleWidth);
            }
            previousTicks = clock.ElapsedTicks;
            lastPaintOffset = int.MinValue;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (backgroundBitmap != null)
            {
                e.Graphics.DrawImageUnscaled(backgroundBitmap, 0, 0);
            }
            if (tickerBitmap == null || cycleWidth <= 0 || ClientSize.Width <= 0)
            {
                return;
            }

            var state = e.Graphics.Save();
            e.Graphics.SetClip(new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));
            e.Graphics.CompositingMode = CompositingMode.SourceCopy;
            e.Graphics.CompositingQuality = CompositingQuality.HighSpeed;
            e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.None;
            var viewportLeft = Math.Min(TickerLayout.TickerLeftWidth, Math.Max(0, ClientSize.Width - 1));
            var viewportRight = Math.Max(viewportLeft + 1, ClientSize.Width - TickerLayout.TickerRightWidth);
            e.Graphics.SetClip(new Rectangle(viewportLeft, 0, viewportRight - viewportLeft, ClientSize.Height));
            var tileX = viewportLeft + (int)Math.Floor(offset);
            while (tileX < viewportRight)
            {
                var destinationLeft = Math.Max(viewportLeft, tileX);
                var sourceLeft = destinationLeft - tileX;
                var visibleWidth = Math.Min(tickerBitmap.Width - sourceLeft, viewportRight - destinationLeft);
                if (visibleWidth > 0)
                {
                    e.Graphics.DrawImage(
                        tickerBitmap,
                        new Rectangle(destinationLeft, 0, visibleWidth, ClientSize.Height),
                        sourceLeft,
                        0,
                        visibleWidth,
                        tickerBitmap.Height,
                        GraphicsUnit.Pixel);
                }
                tileX += cycleWidth;
            }
            e.Graphics.Restore(state);
            if (clockBitmap != null)
            {
                e.Graphics.DrawImageUnscaled(clockBitmap,
                    ClientSize.Width - TickerLayout.TickerRightWidth, 0);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        private void RebuildBackgroundBitmap()
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0)
            {
                return;
            }
            var nextBitmap = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppPArgb);
            ApplyWindowDpi(nextBitmap);
            using (var graphics = Graphics.FromImage(nextBitmap))
            {
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                RenderBaseBackground(graphics, new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));
                DrawTickerFixedChrome(graphics);
            }
            var oldBitmap = backgroundBitmap;
            backgroundBitmap = nextBitmap;
            if (oldBitmap != null)
            {
                oldBitmap.Dispose();
            }
        }

        private void RenderBaseBackground(Graphics graphics, Rectangle bounds)
        {
            using (var backgroundBrush = new SolidBrush(surfaceBottomColor))
            using (var frameBrush = new SolidBrush(accentPrimaryColor))
            {
                graphics.FillRectangle(backgroundBrush, bounds);
                graphics.FillRectangle(frameBrush, bounds.Left, bounds.Top, bounds.Width, 2);
                graphics.FillRectangle(frameBrush, bounds.Left, bounds.Bottom - 2, bounds.Width, 2);
            }
        }

        private void DrawTickerFixedChrome(Graphics graphics)
        {
            var previousInterpolation = graphics.InterpolationMode;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            using (var mark = new Pen(accentPrimaryColor, 3.0f))
            {
                graphics.DrawLines(mark, new[] { new Point(20, 39), new Point(30, 29),
                    new Point(37, 34), new Point(49, 21), new Point(60, 27) });
            }
            DrawTickerDivider(graphics, 80, 10, 44);
            DrawAnnualReturnBadge(graphics);
            DrawTickerDivider(graphics, TickerLayout.TickerLeftWidth - 9, 10, 44);
            graphics.InterpolationMode = previousInterpolation;
            using (var cutPen = new Pen(accentPrimaryColor, 2.0f))
            {
                graphics.DrawLine(cutPen, 1.0f, 14.0f, 14.0f, 1.0f);
                graphics.DrawLine(cutPen, 1.0f, 14.0f, 1.0f, ClientSize.Height - 2.0f);
            }
            using (var blackBrush = new SolidBrush(surfaceBottomColor))
            {
                graphics.FillRectangle(blackBrush, 0, 0, 14, 2);
            }
        }

        private void DrawAnnualReturnBadge(Graphics graphics)
        {
            const float left = 94.0f;
            const float availableWidth = 112.0f;
            var rate = performance == null ? "--" :
                FormatDisplayedPerformanceRate(performance.yearReturnPct.Value);
            var rateColor = performance == null ? neutralColor :
                (performance.yearReturnPct.Value >= 0.0 ? upColor : downColor);
            using (var rateBrush = new SolidBrush(rateColor))
            {
                var numericSize = Math.Max(8.0f, Math.Min(config.fontSize + 3.5f, 18.0f));
                using (var probeFont = NewTickerFont("Georgia", numericSize))
                {
                    var measured = MeasureText(graphics, rate, probeFont);
                    if (measured > availableWidth)
                    {
                        numericSize = Math.Max(8.0f, numericSize * availableWidth / measured);
                    }
                }
                using (var rateFont = NewTickerFont("Georgia", numericSize))
                {
                    var textX = left + Math.Max(0.0f,
                        (availableWidth - MeasureText(graphics, rate, rateFont)) / 2.0f);
                    var textY = Math.Max(0.0f,
                        (ClientSize.Height - rateFont.GetHeight(graphics)) / 2.0f);
                    graphics.DrawString(rate, rateFont, rateBrush, textX, textY, textFormat);
                }
            }
        }

        private void DrawTickerDivider(Graphics graphics, int x, int y, int height)
        {
            using (var brush = new SolidBrush(accentPrimaryColor))
                graphics.FillRectangle(brush, x, y, 2, height);
        }

        private void UpdateClockBitmap()
        {
            if (config == null || clockFont == null || linkFont == null || ClientSize.Height <= 0)
            {
                return;
            }
            var timeText = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            var linked = !stale && GetQuoteSnapshot().Count > 0;
            var statusText = demo ? "DEMO" : (linked ? "LINK" : "OFFLINE");
            var key = timeText + "|" + statusText + "|" + ClientSize.Height.ToString(CultureInfo.InvariantCulture);
            if (string.Equals(clockBitmapKey, key, StringComparison.Ordinal)) return;

            var nextBitmap = new Bitmap(TickerLayout.TickerRightWidth, ClientSize.Height,
                PixelFormat.Format32bppPArgb);
            nextBitmap.SetResolution(renderDpiX, renderDpiY);
            using (var graphics = Graphics.FromImage(nextBitmap))
            {
                graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                RenderBaseBackground(graphics,
                    new Rectangle(0, 0, nextBitmap.Width, nextBitmap.Height));
                DrawTickerDivider(graphics, 0, 10, 44);
                using (var statusFont = NewTickerFont("Georgia",
                    linked ? Math.Max(10.0f, config.fontSize - 1.0f) : 10.0f))
                using (var clockBrush = new SolidBrush(Color.FromArgb(244, 238, 220)))
                using (var statusBrush = new SolidBrush(linked
                    ? Color.FromArgb(181, 242, 59) : Color.FromArgb(255, 43, 36)))
                using (var dividerBrush = new SolidBrush(accentPrimaryColor))
                {
                    var statusWidth = MeasureText(graphics, statusText, statusFont);
                    var statusX = nextBitmap.Width - statusWidth - 15.0f;
                    var dividerX = Math.Max(166.0f, statusX - 15.0f);
                    DrawText(graphics, timeText, clockFont, clockBrush,
                        13.0f, nextBitmap.Height);
                    graphics.FillRectangle(dividerBrush, dividerX, 10.0f, 2.0f,
                        Math.Max(1.0f, nextBitmap.Height - 20.0f));
                    DrawText(graphics, statusText, statusFont, statusBrush,
                        statusX, nextBitmap.Height);
                }
            }
            var oldBitmap = clockBitmap;
            clockBitmap = nextBitmap;
            clockBitmapKey = key;
            if (oldBitmap != null) oldBitmap.Dispose();
            Invalidate(new Rectangle(Math.Max(0, ClientSize.Width - TickerLayout.TickerRightWidth),
                0, TickerLayout.TickerRightWidth, ClientSize.Height));
        }

        private void DrawSequence(Graphics graphics, float startX, List<Quote> snapshot,
            Dictionary<string, TickerSignal> signalSnapshot, int canvasHeight)
        {
            var x = startX;
            using (var nameBrush = new SolidBrush(nameColor))
            using (var holdingNameBrush = new SolidBrush(holdingNameColor))
            using (var priceBrush = new SolidBrush(priceColor))
            using (var separatorPen = new Pen(dividerColor))
            using (var statusBrush = new SolidBrush(Color.FromArgb(205, accentPrimaryColor)))
            using (var accentPen = new Pen(Color.FromArgb(88, accentPrimaryColor)))
            {
                foreach (var quote in snapshot)
                {
                    var itemStart = x;
                    x += 16.0f;
                    graphics.FillRectangle(statusBrush, (float)Math.Round(x), canvasHeight / 2.0f - 1.5f, 3.0f, 3.0f);
                    x += 10.0f;
                    var displayedNameBrush = holdingSymbols.Contains(quote.Symbol ?? string.Empty) ? holdingNameBrush : nameBrush;
                    var displayName = GetDisplayName(quote);
                    DrawText(graphics, displayName, nameFont, displayedNameBrush, x, canvasHeight);
                    x += MeasureText(graphics, displayName, nameFont);

                    if (quote.Code != null)
                    {
                        var priceSlotWidth = MeasurePriceSlot(graphics, quote);
                        var changeSlotWidth = MeasureChangeSlot(graphics, quote);
                        var percentSlotWidth = MeasurePercentSlot(graphics);
                        x += 9.0f;
                        var priceText = FormatQuotePrice(quote);
                        DrawText(graphics, priceText, priceFont, priceBrush, x, canvasHeight);
                        x += priceSlotWidth + 5.0f;
                        DrawSparkline(graphics, quote, x, canvasHeight);
                        x += TickerLayout.SparklineWidth + 7.0f;

                        var movementColor = quote.Change > 0 ? upColor : (quote.Change < 0 ? downColor : neutralColor);
                        using (var movementBrush = new SolidBrush(movementColor))
                        {
                            var changeText = FormatQuoteChange(quote);
                            DrawText(graphics, changeText, changeFont, movementBrush, x, canvasHeight);
                            x += changeSlotWidth + 7.0f;

                            var percentText = quote.ChangePct.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + "%";
                            DrawText(graphics, percentText, changeFont, movementBrush, x, canvasHeight);
                            x += percentSlotWidth;
                        }

                        TickerPerformanceItem annual;
                        if (performanceItems.TryGetValue(quote.Symbol ?? string.Empty, out annual))
                        {
                            x += 12.0f;
                            DrawText(graphics, "今年", performanceLabelFont, nameBrush, x, canvasHeight);
                            x += MeasureText(graphics, "今年", performanceLabelFont) + 4.0f;
                            var annualRate = annual.yearReturnPct.Value;
                            using (var annualBrush = new SolidBrush(annualRate >= 0 ? upColor : downColor))
                            {
                                var annualText = FormatDisplayedPerformanceRate(annualRate);
                                DrawText(graphics, annualText, changeFont, annualBrush, x, canvasHeight);
                                x += MeasureText(graphics, annualText, changeFont);
                            }
                        }

                        TickerSignal signal;
                        if (signalSnapshot.TryGetValue(quote.Symbol ?? string.Empty, out signal))
                        {
                            x += 9.0f;
                            x += DrawSignalBadge(graphics, signal, quote.Price, x, canvasHeight);
                        }
                    }
                    x += 16.0f;
                    var separatorX = (float)Math.Round(x) + 0.5f;
                    graphics.DrawLine(separatorPen, separatorX, 9.0f, separatorX, canvasHeight - 9.0f);
                    graphics.DrawLine(accentPen, itemStart + 16.0f, canvasHeight - 2.0f, itemStart + 38.0f, canvasHeight - 2.0f);
                    x += 19.0f;
                }
            }
            if (stale)
            {
                using (var brush = new SolidBrush(staleColor))
                {
                    x += 26.0f;
                    DrawText(graphics, "DATA STALE", changeFont, brush, x, canvasHeight);
                }
            }
        }

        private float MeasureQuoteWidth(Graphics graphics, Quote quote, TickerSignal signal)
        {
            var width = 26.0f + MeasureText(graphics, GetDisplayName(quote), nameFont);
            if (quote.Code != null)
            {
                width += 9.0f + MeasurePriceSlot(graphics, quote);
                width += 5.0f + TickerLayout.SparklineWidth + 7.0f + MeasureChangeSlot(graphics, quote);
                width += 7.0f + MeasurePercentSlot(graphics);
                TickerPerformanceItem annual;
                if (performanceItems.TryGetValue(quote.Symbol ?? string.Empty, out annual))
                {
                    width += 12.0f + MeasureText(graphics, "今年", performanceLabelFont) + 4.0f;
                    width += MeasureText(graphics,
                        FormatDisplayedPerformanceRate(annual.yearReturnPct.Value), changeFont);
                }
                if (signal != null)
                {
                    width += 9.0f + MeasureSignalBadgeWidth(graphics, signal);
                }
            }
            return width + 16.0f + 19.0f;
        }

        private string GetDisplayName(Quote quote)
        {
            string label;
            return quote != null && displayNames.TryGetValue(quote.Symbol ?? string.Empty, out label)
                ? label : (quote == null ? string.Empty : quote.Name);
        }

        private void DrawSparkline(Graphics graphics, Quote quote, float x, int canvasHeight)
        {
            var width = TickerLayout.SparklineWidth;
            var height = TickerLayout.SparklineHeight;
            var top = (canvasHeight - height) / 2.0f;
            var zeroY = top + height / 2.0f;
            using (var baselinePen = new Pen(Color.FromArgb(55, neutralColor), 1.0f))
            {
                graphics.DrawLine(baselinePen, x + 1.0f, zeroY, x + width - 1.0f, zeroY);
            }

            MinutePrices series;
            if (quote == null || string.IsNullOrEmpty(quote.QuoteTime) || quote.QuoteTime.Length < 8 ||
                !minutePrices.TryGetValue(quote.Symbol ?? string.Empty, out series) ||
                series == null || series.Prices == null || series.Prices.Length < 2 ||
                !string.Equals(series.TradingDate, quote.QuoteTime.Substring(0, 8), StringComparison.Ordinal))
            {
                return;
            }

            // The zero line is yesterday's close. Both sides of the intraday chart use
            // the same percentage scale, even when all observed prices are on one side.
            var previousClose = quote.Price - quote.Change;
            if (double.IsNaN(previousClose) || double.IsInfinity(previousClose) || previousClose <= 0.0)
            {
                var denominator = 1.0 + quote.ChangePct / 100.0;
                previousClose = denominator > 0.0 ? quote.Price / denominator : 0.0;
            }
            if (double.IsNaN(previousClose) || double.IsInfinity(previousClose) || previousClose <= 0.0)
            {
                return;
            }

            var maxAbsolutePercent = Math.Abs((quote.Price - previousClose) * 100.0 / previousClose);
            foreach (var price in series.Prices)
            {
                maxAbsolutePercent = Math.Max(maxAbsolutePercent,
                    Math.Abs((price - previousClose) * 100.0 / previousClose));
            }
            if (double.IsNaN(maxAbsolutePercent) || double.IsInfinity(maxAbsolutePercent))
            {
                return;
            }
            var axisStep = maxAbsolutePercent <= 1.0 ? 0.1 :
                (maxAbsolutePercent <= 10.0 ? 0.5 : 1.0);
            var axisPercent = Math.Max(axisStep,
                Math.Ceiling((maxAbsolutePercent - 0.000000001) / axisStep) * axisStep);

            var points = new PointF[series.Prices.Length];
            for (var i = 0; i < points.Length; i++)
            {
                var percent = (series.Prices[i] - previousClose) * 100.0 / previousClose;
                points[i] = new PointF(x + 2.0f + (width - 4.0f) * i / (points.Length - 1),
                    zeroY - (float)(percent / axisPercent) * (height - 4.0f) / 2.0f);
            }
            var lineColor = quote.Change > 0 ? upColor : (quote.Change < 0 ? downColor : neutralColor);
            var priorSmoothing = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var linePen = new Pen(Color.FromArgb(225, lineColor), 1.55f))
            using (var dotBrush = new SolidBrush(lineColor))
            {
                graphics.DrawLines(linePen, points);
                var last = points[points.Length - 1];
                graphics.FillEllipse(dotBrush, last.X - 1.5f, last.Y - 1.5f, 3.0f, 3.0f);
            }
            graphics.SmoothingMode = priorSmoothing;
        }

        private float DrawSignalBadge(Graphics graphics, TickerSignal signal, double currentPrice, float x, int canvasHeight)
        {
            var text = GetSignalBadgeText(signal, currentPrice);
            var width = MeasureSignalBadgeWidth(graphics, signal);
            var textWidth = MeasureText(graphics, text, signalFont);
            var badgeHeight = Math.Min(26.0f, Math.Max(20.0f, canvasHeight - 10.0f));
            var bounds = new RectangleF((float)Math.Round(x), (canvasHeight - badgeHeight) / 2.0f, width, badgeHeight);
            var isBuy = string.Equals(signal.action, "BUY", StringComparison.OrdinalIgnoreCase);
            var fill = isBuy ? Color.FromArgb(70, 255, 70, 94) : Color.FromArgb(64, 19, 211, 145);
            var border = isBuy ? Color.FromArgb(225, 255, 82, 108) : Color.FromArgb(220, 24, 224, 156);
            var foreground = isBuy ? Color.FromArgb(255, 255, 224, 229) : Color.FromArgb(255, 210, 255, 240);
            using (var path = CreateRoundedRectangle(bounds, 6.0f))
            using (var fillBrush = new SolidBrush(fill))
            using (var borderPen = new Pen(border, 1.0f))
            using (var textBrush = new SolidBrush(foreground))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillPath(fillBrush, path);
                graphics.DrawPath(borderPen, path);
                DrawText(graphics, text, signalFont, textBrush,
                    bounds.Left + Math.Max(8.0f, (width - textWidth) / 2.0f), canvasHeight);
                graphics.SmoothingMode = SmoothingMode.None;
            }
            return width;
        }

        private string GetSignalBadgeText(TickerSignal signal, double currentPrice)
        {
            var atExecutionPrice = !stale && currentPrice >= signal.executionPrice.low && currentPrice <= signal.executionPrice.high;
            return GetSignalBadgeText(signal, atExecutionPrice);
        }

        private static string GetSignalBadgeText(TickerSignal signal, bool atExecutionPrice)
        {
            var isBuy = string.Equals(signal.action, "BUY", StringComparison.OrdinalIgnoreCase);
            var range = FormatSignalPrice(signal.executionPrice.low) + "\u2013" + FormatSignalPrice(signal.executionPrice.high);
            if (atExecutionPrice)
            {
                return (isBuy ? "\u4e70\u5165\u00b7\u5230\u4ef7 " : "\u5356\u51fa\u00b7\u5230\u4ef7 ") + range;
            }
            return (isBuy ? "\u4e70\u533a " : "\u5356\u533a ") + range;
        }

        private float MeasureSignalBadgeWidth(Graphics graphics, TickerSignal signal)
        {
            var waitingWidth = MeasureText(graphics, GetSignalBadgeText(signal, false), signalFont);
            var atPriceWidth = MeasureText(graphics, GetSignalBadgeText(signal, true), signalFont);
            return (float)Math.Ceiling(Math.Max(waitingWidth, atPriceWidth)) + 16.0f;
        }

        internal static string FormatQuotePrice(Quote quote)
        {
            return quote.Price.ToString(UsesThreeDecimalQuote(quote.Symbol) ? "0.000" : "0.00", CultureInfo.InvariantCulture);
        }

        internal static string FormatQuoteChange(Quote quote)
        {
            return quote.Change.ToString(
                UsesThreeDecimalQuote(quote.Symbol) ? "+0.000;-0.000;0.000" : "+0.00;-0.00;0.00",
                CultureInfo.InvariantCulture);
        }

        internal static string FormatPerformanceAmount(double amount)
        {
            return amount.ToString("+#,##0.00;-#,##0.00;0.00", CultureInfo.InvariantCulture);
        }

        internal static string FormatPerformanceRate(double rate)
        {
            return rate.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + "%";
        }

        private string FormatDisplayedPerformanceRate(double rate)
        {
            return (performanceEstimated ? "\u2248" : string.Empty) + FormatPerformanceRate(rate);
        }

        internal static bool UsesThreeDecimalQuote(string symbol)
        {
            return !string.IsNullOrEmpty(symbol) &&
                (symbol.StartsWith("sh5", StringComparison.OrdinalIgnoreCase) ||
                 symbol.StartsWith("sz15", StringComparison.OrdinalIgnoreCase) ||
                 symbol.StartsWith("sz16", StringComparison.OrdinalIgnoreCase));
        }

        private float MeasureFixedSlot(Graphics graphics, Font font, params string[] samples)
        {
            var width = 0.0f;
            foreach (var sample in samples)
            {
                width = Math.Max(width, MeasureText(graphics, sample, font));
            }
            return (float)Math.Ceiling(width);
        }

        private float MeasurePriceSlot(Graphics graphics, Quote quote)
        {
            var sample = IsIndexQuote(quote.Symbol)
                ? "88888.88"
                : (UsesThreeDecimalQuote(quote.Symbol) ? "888.888" : "8888.88");
            return MeasureFixedSlot(graphics, priceFont, sample);
        }

        private float MeasureChangeSlot(Graphics graphics, Quote quote)
        {
            var sample = UsesThreeDecimalQuote(quote.Symbol) ? "+88.888" : "+888.88";
            return MeasureFixedSlot(graphics, changeFont, sample, sample.Replace('+', '-'));
        }

        private float MeasurePercentSlot(Graphics graphics)
        {
            return MeasureFixedSlot(graphics, changeFont, "+99.99%", "-99.99%");
        }

        private static bool IsIndexQuote(string symbol)
        {
            return !string.IsNullOrEmpty(symbol) &&
                (symbol.StartsWith("sh000", StringComparison.OrdinalIgnoreCase) ||
                 symbol.StartsWith("sz399", StringComparison.OrdinalIgnoreCase));
        }

        private static string FormatSignalPrice(double value)
        {
            var roundedToThree = Math.Round(value, 3, MidpointRounding.AwayFromZero);
            var roundedToTwo = Math.Round(value, 2, MidpointRounding.AwayFromZero);
            return Math.Abs(roundedToThree - roundedToTwo) > 0.0000001
                ? roundedToThree.ToString("0.000", CultureInfo.InvariantCulture)
                : roundedToTwo.ToString("0.00", CultureInfo.InvariantCulture);
        }

        private static GraphicsPath CreateRoundedRectangle(RectangleF bounds, float radius)
        {
            var diameter = radius * 2.0f;
            var path = new GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180.0f, 90.0f);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270.0f, 90.0f);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0.0f, 90.0f);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90.0f, 90.0f);
            path.CloseFigure();
            return path;
        }

        private float MeasureStatusWidth(Graphics graphics, string text)
        {
            return 26.0f + MeasureText(graphics, text, changeFont) + 16.0f + 19.0f;
        }

        private float MeasureText(Graphics graphics, string text, Font font)
        {
            return graphics.MeasureString(text ?? string.Empty, font, int.MaxValue, textFormat).Width;
        }

        private void DrawText(Graphics graphics, string text, Font font, Brush brush, float x, int canvasHeight)
        {
            var emHeight = font.FontFamily.GetEmHeight(font.Style);
            var ascent = font.FontFamily.GetCellAscent(font.Style);
            var pixelSize = font.SizeInPoints * graphics.DpiY / 72.0f;
            var ascentPixels = pixelSize * ascent / emHeight;
            var baseline = canvasHeight * 0.63f;
            var y = Math.Max(0.0f, baseline - ascentPixels);
            graphics.DrawString(text ?? string.Empty, font, brush, x, y, textFormat);
        }

        private void ApplyWindowDpi(Bitmap bitmap)
        {
            try
            {
                using (var graphics = CreateGraphics())
                {
                    renderDpiX = graphics.DpiX;
                    renderDpiY = graphics.DpiY;
                }
            }
            catch
            {
                renderDpiX = 96.0f;
                renderDpiY = 96.0f;
            }
            bitmap.SetResolution(renderDpiX, renderDpiY);
        }

        private static Color ParseColor(string value, string fallback)
        {
            return ColorTranslator.FromHtml(string.IsNullOrWhiteSpace(value) ? fallback : value);
        }

        private void DisposeRenderCaches()
        {
            if (clockBitmap != null)
            {
                clockBitmap.Dispose();
                clockBitmap = null;
                clockBitmapKey = null;
            }
            if (backgroundBitmap != null)
            {
                backgroundBitmap.Dispose();
                backgroundBitmap = null;
            }
            if (tickerBitmap != null)
            {
                tickerBitmap.Dispose();
                tickerBitmap = null;
            }
        }

        private void DisposeFonts()
        {
            if (nameFont != null)
            {
                nameFont.Dispose();
                nameFont = null;
            }
            if (priceFont != null)
            {
                priceFont.Dispose();
                priceFont = null;
            }
            if (changeFont != null)
            {
                changeFont.Dispose();
                changeFont = null;
            }
            if (signalFont != null)
            {
                signalFont.Dispose();
                signalFont = null;
            }
            if (performanceLabelFont != null)
            {
                performanceLabelFont.Dispose();
                performanceLabelFont = null;
            }
            if (clockFont != null)
            {
                clockFont.Dispose();
                clockFont = null;
            }
            if (linkFont != null)
            {
                linkFont.Dispose();
                linkFont = null;
            }
        }

        private List<Quote> GetQuoteSnapshot()
        {
            lock (quoteLock)
            {
                return quotes.ToList();
            }
        }

        private Dictionary<string, TickerSignal> GetSignalSnapshot()
        {
            lock (quoteLock)
            {
                return new Dictionary<string, TickerSignal>(signals, StringComparer.OrdinalIgnoreCase);
            }
        }

        private void WriteRuntimeProof()
        {
            if (string.IsNullOrWhiteSpace(proofPath) || config == null)
            {
                return;
            }
            try
            {
                var first = GetQuoteSnapshot().FirstOrDefault();
                var proof = new
                {
                    title = Text,
                    left = Left,
                    top = Top,
                    width = Width,
                    height = Height,
                    topMost = TopMost,
                    showInTaskbar = ShowInTaskbar,
                    visible = Visible,
                    windowState = WindowState.ToString(),
                    tickerBodyClickThrough = true,
                    controlButtonsInteractive = true,
                    appBarRegistered = appBarRegistered,
                    appBarLeft = appBarBounds.Left,
                    appBarTop = appBarBounds.Top,
                    appBarWidth = appBarBounds.Width,
                    appBarHeight = appBarBounds.Height,
                    workingAreaTop = Screen.PrimaryScreen.WorkingArea.Top,
                    controlAreaWidth = TickerLayout.ControlAreaWidth,
                    controlsWindowVisible = controlsForm.Visible,
                    fixedHeader = false,
                    scrollingTotalFirst = false,
                    viewportLeft = TickerLayout.TickerLeftWidth,
                    viewportRight = Math.Max(TickerLayout.TickerLeftWidth,
                        ClientSize.Width - TickerLayout.TickerRightWidth),
                    tickerAnnualBadge = performance == null ? "--" :
                        FormatDisplayedPerformanceRate(performance.yearReturnPct.Value),
                    tickerClock = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                    tickerLinkStatus = !stale && GetQuoteSnapshot().Count > 0 ? "LINK" : "OFFLINE",
                    performanceStatus = performanceStatus,
                    performancePath = performancePath,
                    autoBasisPath = autoBasisPath,
                    tradeLedgerPath = tradeLedgerPath,
                    autoCalculationStatus = autoCalculationStatus,
                    performanceEstimated = performanceEstimated,
                    performanceQuoteDate = performanceQuoteDate,
                    performanceEffectiveRateBase = performanceEffectiveRateBase,
                    performanceAppliedTradeCount = performanceAppliedTradeCount,
                    performanceSource = performance == null ? null : performance.source,
                    performanceAsOfDate = performance == null ? null : performance.asOfDate,
                    performanceYearProfit = performance == null ? (double?)null : performance.yearProfit,
                    performanceYearReturnPct = performance == null ? (double?)null : performance.yearReturnPct,
                    performanceItemCount = performanceItems.Count,
                    displayNameCount = displayNames.Count,
                    minuteSeriesCount = minutePrices.Count,
                    minuteTradingDates = minutePrices.ToDictionary(entry => entry.Key,
                        entry => entry.Value.TradingDate, StringComparer.OrdinalIgnoreCase),
                    holdingSymbolCount = holdingSymbols.Count,
                    displayedHoldingSymbols = GetQuoteSnapshot()
                        .Where(quote => holdingSymbols.Contains(quote.Symbol ?? string.Empty))
                        .Select(quote => quote.Symbol)
                        .ToArray(),
                    configuredHoldingNameColor = config.holdingNameColor,
                    configuredFontFamily = config.fontFamily,
                    resolvedNameFontFamily = nameFont == null ? null : nameFont.FontFamily.Name,
                    resolvedPriceFontFamily = priceFont == null ? null : priceFont.FontFamily.Name,
                    resolvedChangeFontFamily = changeFont == null ? null : changeFont.FontFamily.Name,
                    resolvedSignalFontFamily = signalFont == null ? null : signalFont.FontFamily.Name,
                    configuredFontSize = config.fontSize,
                    renderDpiX = renderDpiX,
                    renderDpiY = renderDpiY,
                    tickerBitmapDpiX = tickerBitmap == null ? 0.0f : tickerBitmap.HorizontalResolution,
                    tickerBitmapDpiY = tickerBitmap == null ? 0.0f : tickerBitmap.VerticalResolution,
                    tickerBitmapWidth = tickerBitmap == null ? 0 : tickerBitmap.Width,
                    tickerBitmapHeight = tickerBitmap == null ? 0 : tickerBitmap.Height,
                    backgroundBitmapDpiX = backgroundBitmap == null ? 0.0f : backgroundBitmap.HorizontalResolution,
                    backgroundBitmapDpiY = backgroundBitmap == null ? 0.0f : backgroundBitmap.VerticalResolution,
                    scrollingTextRendering = "ClearTypeGridFit",
                    closeMethods = "right-side button, notification-area, or stop-stock-ticker.cmd",
                    restoreMethods = "notification-area double-click/menu or launch stock-ticker.exe again",
                    stale = stale,
                    signalStatus = signalStatus,
                    signalCount = GetSignalSnapshot().Count,
                    signalPath = signalPath,
                    signalGeneratedAt = signalGeneratedAt,
                    quoteCount = GetQuoteSnapshot().Count,
                    firstSymbol = first == null ? null : first.Symbol,
                    firstQuoteTime = first == null ? null : first.QuoteTime,
                    recordedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                };
                File.WriteAllText(proofPath, new JavaScriptSerializer().Serialize(proof), Encoding.UTF8);
            }
            catch
            {
            }
        }
    }

    internal static class Program
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            EnableDpiAwareness();
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var appDir = AppDomain.CurrentDomain.BaseDirectory;
            var demo = args.Any(arg => string.Equals(arg, "--demo", StringComparison.OrdinalIgnoreCase));
            var configPath = Path.Combine(appDir, demo ? "demo" : ".", "ticker-config.json");
            if (args.Any(arg => string.Equals(arg, "--stop", StringComparison.OrdinalIgnoreCase)))
            {
                return SignalStop();
            }
            if (args.Any(arg => string.Equals(arg, "--show", StringComparison.OrdinalIgnoreCase)))
            {
                return SignalShow();
            }
            var checkIndex = Array.IndexOf(args, "--check");
            if (checkIndex >= 0)
            {
                var outputPath = checkIndex + 1 < args.Length ? args[checkIndex + 1] : Path.Combine(appDir, "check-result.txt");
                return RunChecks(Path.Combine(appDir, "demo", "ticker-config.json"), outputPath);
            }

            var verifyUi = args.Any(arg => string.Equals(arg, "--verify-ui", StringComparison.OrdinalIgnoreCase));
            var manageOnStart = args.Any(arg => string.Equals(arg, "--manage", StringComparison.OrdinalIgnoreCase));
            var proofIndex = Array.IndexOf(args, "--proof");
            var proofPath = proofIndex >= 0 && proofIndex + 1 < args.Length ? args[proofIndex + 1] : null;

            bool createdNew;
            using (var mutex = new Mutex(true, "Local\\WindowsStockTickerNative", out createdNew))
            {
                if (!createdNew)
                {
                    if (manageOnStart)
                    {
                        return SignalManage();
                    }
                    else
                    {
                        return SignalShow();
                    }
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\WindowsStockTickerStop"))
                using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WindowsStockTickerShow"))
                using (var manageEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WindowsStockTickerManage"))
                {
                    Application.Run(new TickerForm(configPath, verifyUi, proofPath, stopEvent, showEvent,
                        manageEvent, manageOnStart, demo));
                    mutex.ReleaseMutex();
                }
            }
            return 0;
        }

        private static void EnableDpiAwareness()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                {
                    return;
                }
            }
            catch (EntryPointNotFoundException)
            {
            }
            try
            {
                SetProcessDPIAware();
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        private static int SignalStop()
        {
            try
            {
                using (var stopEvent = EventWaitHandle.OpenExisting("Local\\WindowsStockTickerStop"))
                {
                    stopEvent.Set();
                }
                return 0;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                return 0;
            }
        }

        private static int SignalShow()
        {
            try
            {
                using (var showEvent = EventWaitHandle.OpenExisting("Local\\WindowsStockTickerShow"))
                {
                    showEvent.Set();
                }
                return 0;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                return 0;
            }
        }

        private static int SignalManage()
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    using (var manageEvent = EventWaitHandle.OpenExisting("Local\\WindowsStockTickerManage"))
                    {
                        manageEvent.Set();
                    }
                    return 0;
                }
                catch (WaitHandleCannotBeOpenedException)
                {
                    if (attempt == 19)
                    {
                        break;
                    }
                    Thread.Sleep(100);
                }
            }
            return 1;
        }

        private static int RunChecks(string configPath, string outputPath)
        {
            try
            {
                var sample = "v_sh600000=\"1~Test Stock~600000~10.50~10.00~10.10~0~0~0~0~0~0~0~0~0~0~0~0~0~0~0~0~0~0~0~0~0~0~0~0~20240108143000~0.50~5.00\";";
                var parsed = QuoteClient.Parse(Encoding.GetEncoding(936).GetBytes(sample));
                if (parsed.Count != 1 || parsed[0].Symbol != "sh600000" || Math.Abs(parsed[0].Price - 10.50) > 0.0001 || Math.Abs(parsed[0].ChangePct - 5.00) > 0.0001)
                {
                    throw new InvalidOperationException("SELFTEST_FAILED");
                }

                var malformed = QuoteClient.Parse(Encoding.ASCII.GetBytes("not-a-quote"));
                if (malformed.Count != 0)
                {
                    throw new InvalidOperationException("MALFORMED_RESPONSE_TEST_FAILED");
                }

                var stockFormatQuote = new Quote { Symbol = "sh699998", Price = 40.616, Change = -0.074 };
                var indexFormatQuote = new Quote { Symbol = "sh000001", Price = 3836.776, Change = 12.345 };
                var etfFormatQuote = new Quote { Symbol = "sh511260", Price = 134.884, Change = 0.047 };
                if (TickerForm.FormatQuotePrice(stockFormatQuote) != "40.62" ||
                    TickerForm.FormatQuoteChange(stockFormatQuote) != "-0.07" ||
                    TickerForm.FormatQuotePrice(indexFormatQuote) != "3836.78" ||
                    TickerForm.FormatQuoteChange(indexFormatQuote) != "+12.35" ||
                    TickerForm.FormatQuotePrice(etfFormatQuote) != "134.884" ||
                    TickerForm.FormatQuoteChange(etfFormatQuote) != "+0.047")
                {
                    throw new InvalidOperationException("QUOTE_SLOT_FORMAT_TEST_FAILED");
                }
                if (TickerForm.FormatPerformanceAmount(2345.67) != "+2,345.67" ||
                    TickerForm.FormatPerformanceRate(-2.35) != "-2.35%")
                {
                    throw new InvalidOperationException("PERFORMANCE_FORMAT_TEST_FAILED");
                }

                var serializer = new JavaScriptSerializer();
                var signalTestNow = new DateTimeOffset(2024, 1, 8, 4, 0, 0, TimeSpan.Zero);
                var generatedAt = signalTestNow.AddHours(-1.0).ToString("o", CultureInfo.InvariantCulture);
                var expiresAt = signalTestNow.AddHours(2.0).ToString("o", CultureInfo.InvariantCulture);
                var validEntry = new
                {
                    symbol = "sh600000",
                    action = "BUY",
                    executionPrice = new { low = 10.0, high = 10.8 },
                    stopLoss = 9.5,
                    expiresAt = expiresAt,
                    confidence = "high"
                };
                var wrongSchema = TickerSignalLoader.LoadJson(serializer.Serialize(new
                {
                    schemaVersion = 2,
                    generatedAt = generatedAt,
                    signals = new[] { validEntry }
                }), signalTestNow);
                if (wrongSchema.Status != "invalid" || wrongSchema.Signals.Count != 0)
                {
                    throw new InvalidOperationException("SIGNAL_SCHEMA_TEST_FAILED");
                }

                var staleSignals = TickerSignalLoader.LoadJson(serializer.Serialize(new
                {
                    schemaVersion = 1,
                    generatedAt = signalTestNow.AddHours(-25.0).ToString("o", CultureInfo.InvariantCulture),
                    signals = new[] { validEntry }
                }), signalTestNow);
                if (staleSignals.Status != "stale" || staleSignals.Signals.Count != 0)
                {
                    throw new InvalidOperationException("SIGNAL_STALE_TEST_FAILED");
                }

                var incompleteSignals = TickerSignalLoader.LoadJson(serializer.Serialize(new
                {
                    schemaVersion = 1,
                    generatedAt = generatedAt,
                    signals = new[]
                    {
                        new
                        {
                            symbol = "sh600000",
                            action = "BUY",
                            executionPrice = new { low = 10.0, high = 10.8 }
                        }
                    }
                }), signalTestNow);
                if (incompleteSignals.Status != "valid" || incompleteSignals.Signals.Count != 0)
                {
                    throw new InvalidOperationException("SIGNAL_INCOMPLETE_TEST_FAILED");
                }

                var duplicateSignals = TickerSignalLoader.LoadJson(serializer.Serialize(new
                {
                    schemaVersion = 1,
                    generatedAt = generatedAt,
                    signals = new[] { validEntry, validEntry }
                }), signalTestNow);
                if (duplicateSignals.Status != "valid" || duplicateSignals.Signals.Count != 0)
                {
                    throw new InvalidOperationException("SIGNAL_DUPLICATE_TEST_FAILED");
                }

                var config = new JavaScriptSerializer().Deserialize<TickerConfig>(File.ReadAllText(configPath, Encoding.UTF8));
                TickerForm.ValidateConfig(config);
                var performancePath = Path.Combine(Path.GetDirectoryName(configPath), "ticker-performance.json");
                var performance = TickerPerformanceLoader.LoadFile(performancePath);
                if (performance.Status != "valid")
                {
                    throw new InvalidOperationException("PERFORMANCE_SNAPSHOT_INVALID " + performance.Status);
                }
                var autoBasisPath = Path.Combine(Path.GetDirectoryName(configPath), "ticker-auto-basis.json");
                TickerAutoPerformance.AssertCalibration(autoBasisPath, performance.Document);
                var tradePath = Path.Combine(Path.GetDirectoryName(configPath), "ticker-trades.json");
                var trades = TickerTradeLedger.Load(tradePath, performance.Document.asOfDate);
                var quotes = DemoQuotes.ForSymbols(config.symbols);
                if (quotes.Count != config.symbols.Length || DemoQuotes.Minutes(quotes[0].Symbol).Prices.Length == 0)
                    throw new InvalidOperationException("DEMO_QUOTES_FAILED");
                var estimate = TickerAutoPerformance.TryCalculate(autoBasisPath, performance.Document,
                    new TickerTradeFile { schemaVersion = 1, entries = new TickerTradeRecord[0] }, quotes);
                if (estimate == null || !estimate.IsEstimate ||
                    Math.Abs(estimate.Document.yearProfit.Value - 250.0) > 0.001)
                    throw new InvalidOperationException("DEMO_PORTFOLIO_ESTIMATE_FAILED");
                var withTrade = TickerAutoPerformance.TryCalculate(autoBasisPath, performance.Document, trades, quotes);
                if (withTrade == null || !withTrade.IsEstimate ||
                    withTrade.AppliedTradeCount != 1 || Math.Abs(withTrade.Document.yearProfit.Value - 256.0) > 0.001)
                    throw new InvalidOperationException("DEMO_TRADE_ESTIMATE_FAILED");
                string[] lines =
                {
                    "PASS quote parser and formatting",
                    "PASS signal schema, freshness and duplicate handling",
                    "PASS sample configuration and intraday prices",
                    "PASS sample portfolio estimate: 250.00",
                    "PASS sample trade estimate: 256.00"
                };
                File.WriteAllLines(outputPath, lines, new UTF8Encoding(false));
                return 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(outputPath, "CHECK_FAILED " + ex.GetType().Name + " " + ex.Message, new UTF8Encoding(false));
                return 1;
            }
        }
    }
}
