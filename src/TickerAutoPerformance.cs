using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace WindowsStockTicker
{
    internal sealed class TickerAutoBasis
    {
        public int schemaVersion { get; set; }
        public string anchorDate { get; set; }
        public string previousDate { get; set; }
        public double previousYearProfit { get; set; }
        public double previousYearReturnPct { get; set; }
        public string anchorPriceSource { get; set; }
        public string anchorPriceObservedAt { get; set; }
        public TickerAutoPosition[] positions { get; set; }
    }

    internal sealed class TickerAutoPosition
    {
        public string symbol { get; set; }
        public double quantity { get; set; }
        public double anchorClosePrice { get; set; }
        public double anchorDayChange { get; set; }
        public double previousYearProfit { get; set; }
        public double previousYearReturnPct { get; set; }
    }

    internal sealed class TickerAutoPerformanceResult
    {
        public TickerPerformanceDocument Document;
        public string Status;
        public bool IsEstimate;
        public string QuoteDate;
        public double EffectiveRateBase;
        public int AppliedTradeCount;
    }

    internal static class TickerAutoPerformance
    {
        private sealed class PositionState
        {
            public string Symbol;
            public double AnchorQuantity;
            public double AnchorClosePrice;
            public double AnchorYearProfit;
            public double AnchorRateBase;
            public double Quantity;
            public double TradingCashFlow;
            public double NewBuyBase;
        }

        private static readonly StringComparer SymbolComparer = StringComparer.OrdinalIgnoreCase;

        public static TickerAutoPerformanceResult TryCalculate(string basisPath,
            TickerPerformanceDocument officialAnchor, TickerTradeFile trades, IList<Quote> quotes)
        {
            try
            {
                var basis = ReadBasis(basisPath);
                AssertCalibration(basis, officialAnchor);
                return Calculate(basis, officialAnchor, trades, quotes);
            }
            catch
            {
                // A missing quote, malformed transaction or broken calibration must never
                // turn a partial portfolio estimate into a number shown as a real return.
                return null;
            }
        }

        public static void AssertCalibration(string basisPath, TickerPerformanceDocument officialAnchor)
        {
            AssertCalibration(ReadBasis(basisPath), officialAnchor);
        }

        private static TickerAutoBasis ReadBasis(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) ||
                new FileInfo(path).Length > 1024 * 1024)
            {
                throw new InvalidOperationException("ticker-auto-basis.json is missing or too large.");
            }
            var basis = new JavaScriptSerializer().Deserialize<TickerAutoBasis>(
                File.ReadAllText(path, Encoding.UTF8));
            if (basis == null || basis.schemaVersion != 1 || basis.positions == null ||
                basis.positions.Length == 0 || basis.positions.Length > 50)
            {
                throw new InvalidOperationException("Invalid automatic performance basis.");
            }
            return basis;
        }

        private static void AssertCalibration(TickerAutoBasis basis,
            TickerPerformanceDocument officialAnchor)
        {
            DateTime anchorDate;
            DateTime previousDate;
            if (officialAnchor == null || officialAnchor.items == null ||
                !DateTime.TryParseExact(basis.anchorDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out anchorDate) ||
                !DateTime.TryParseExact(basis.previousDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out previousDate) ||
                previousDate >= anchorDate ||
                !string.Equals(basis.anchorDate, officialAnchor.asOfDate, StringComparison.Ordinal) ||
                !Finite(basis.previousYearProfit) || !Finite(basis.previousYearReturnPct) ||
                !officialAnchor.yearProfit.HasValue || !officialAnchor.yearReturnPct.HasValue ||
                !Finite(officialAnchor.yearProfit.Value) || !Finite(officialAnchor.yearReturnPct.Value))
            {
                throw new InvalidOperationException("Automatic performance dates or totals do not match the official anchor.");
            }

            var rateDifference = officialAnchor.yearReturnPct.Value - basis.previousYearReturnPct;
            var profitDifference = officialAnchor.yearProfit.Value - basis.previousYearProfit;
            var effectiveBase = profitDifference / (rateDifference / 100.0);
            if (Math.Abs(rateDifference) < 0.000001 || !Finite(effectiveBase) || effectiveBase <= 0.0)
            {
                throw new InvalidOperationException("Two-day account rate calibration is invalid.");
            }

            var officialItems = new Dictionary<string, TickerPerformanceItem>(SymbolComparer);
            foreach (var item in officialAnchor.items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.symbol) ||
                    !item.yearProfit.HasValue || !item.yearReturnPct.HasValue ||
                    !Finite(item.yearProfit.Value) || !Finite(item.yearReturnPct.Value) ||
                    officialItems.ContainsKey(item.symbol))
                {
                    throw new InvalidOperationException("Invalid official security return.");
                }
                officialItems.Add(item.symbol, item);
            }
            if (officialItems.Count != basis.positions.Length)
            {
                throw new InvalidOperationException("Official anchor and position list differ.");
            }

            var seen = new HashSet<string>(SymbolComparer);
            var sumChanges = 0.0;
            foreach (var position in basis.positions)
            {
                TickerPerformanceItem item;
                if (position == null || string.IsNullOrWhiteSpace(position.symbol) ||
                    !seen.Add(position.symbol) || !officialItems.TryGetValue(position.symbol, out item) ||
                    !Finite(position.quantity) || position.quantity <= 0.0 ||
                    !Finite(position.anchorClosePrice) || position.anchorClosePrice <= 0.0 ||
                    !Finite(position.anchorDayChange) ||
                    !Finite(position.previousYearProfit) || !Finite(position.previousYearReturnPct))
                {
                    throw new InvalidOperationException("Invalid position in automatic performance basis.");
                }
                var quotedChange = RoundMoney(position.quantity * position.anchorDayChange);
                var officialChange = RoundMoney(item.yearProfit.Value - position.previousYearProfit);
                if (Math.Abs(quotedChange - officialChange) > 0.001)
                {
                    throw new InvalidOperationException("Quote and official P&L disagree for " + position.symbol);
                }
                // Both rounded display rates must admit the same positive denominator.
                var rateBase = RateBase(position.previousYearProfit,
                    position.previousYearReturnPct, item.yearProfit.Value,
                    item.yearReturnPct.Value);
                if (RoundRate(position.previousYearProfit / rateBase * 100.0) !=
                        position.previousYearReturnPct ||
                    RoundRate(item.yearProfit.Value / rateBase * 100.0) !=
                        item.yearReturnPct.Value)
                {
                    throw new InvalidOperationException("Two-day security rate calibration failed for " +
                        position.symbol);
                }
                sumChanges += quotedChange;
            }
            if (Math.Abs(RoundMoney(sumChanges) - RoundMoney(profitDifference)) > 0.001)
            {
                throw new InvalidOperationException("Two-day portfolio P&L calibration does not balance.");
            }
        }

        private static TickerAutoPerformanceResult Calculate(TickerAutoBasis basis,
            TickerPerformanceDocument officialAnchor, TickerTradeFile trades, IList<Quote> quotes)
        {
            if (quotes == null || quotes.Count == 0)
            {
                return null;
            }
            var quoteMap = new Dictionary<string, Quote>(SymbolComparer);
            foreach (var quote in quotes)
            {
                if (quote != null && !string.IsNullOrWhiteSpace(quote.Symbol))
                {
                    if (quoteMap.ContainsKey(quote.Symbol)) return null;
                    quoteMap.Add(quote.Symbol, quote);
                }
            }

            var anchorItems = officialAnchor.items.ToDictionary(item => item.symbol,
                item => item, SymbolComparer);
            var states = new Dictionary<string, PositionState>(SymbolComparer);
            foreach (var position in basis.positions)
            {
                var item = anchorItems[position.symbol];
                states.Add(position.symbol, new PositionState
                {
                    Symbol = position.symbol,
                    AnchorQuantity = position.quantity,
                    AnchorClosePrice = position.anchorClosePrice,
                    AnchorYearProfit = item.yearProfit.Value,
                    AnchorRateBase = RateBase(position.previousYearProfit,
                        position.previousYearReturnPct, item.yearProfit.Value,
                        item.yearReturnPct.Value),
                    Quantity = position.quantity
                });
            }

            DateTime quoteDate = DateTime.MinValue;
            foreach (var quote in quoteMap.Values)
            {
                DateTime parsedDate;
                if (ValidQuote(quote, out parsedDate) && parsedDate > quoteDate)
                    quoteDate = parsedDate;
            }
            if (quoteDate == DateTime.MinValue ||
                quoteDate < DateTime.ParseExact(basis.anchorDate, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture) ||
                quoteDate.Year != DateTime.ParseExact(basis.anchorDate, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture).Year)
            {
                return null;
            }

            var appliedTrades = 0;
            var netExternalTransfers = 0.0;
            var entries = trades == null || trades.entries == null
                ? new TickerTradeRecord[0] : trades.entries;
            foreach (var entry in entries.Select((value, index) => new { value, index })
                .OrderBy(pair => pair.value == null ? string.Empty : pair.value.date,
                    StringComparer.Ordinal).ThenBy(pair => pair.index))
            {
                TickerTradeRecord record = entry.value;
                DateTime tradeDate;
                if (record == null ||
                    !DateTime.TryParseExact(record.date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out tradeDate) ||
                    tradeDate <= DateTime.ParseExact(basis.anchorDate, "yyyy-MM-dd",
                        CultureInfo.InvariantCulture))
                {
                    return null;
                }
                if (tradeDate > quoteDate) continue;
                appliedTrades++;
                var kind = (record.kind ?? string.Empty).ToLowerInvariant();
                if (kind == "deposit" || kind == "withdraw")
                {
                    if (!Positive(record.amount)) return null;
                    netExternalTransfers += kind == "deposit" ? record.amount.Value : -record.amount.Value;
                    continue;
                }
                if (string.IsNullOrWhiteSpace(record.symbol)) return null;
                PositionState state;
                if (!states.TryGetValue(record.symbol, out state))
                {
                    state = new PositionState { Symbol = record.symbol };
                    states.Add(record.symbol, state);
                }
                if (kind == "buy" || kind == "sell")
                {
                    if (!Positive(record.quantity) || !Positive(record.price) ||
                        (record.fee.HasValue && (!Finite(record.fee.Value) || record.fee.Value < 0.0)))
                    {
                        return null;
                    }
                    var gross = record.quantity.Value * record.price.Value;
                    var fee = record.fee ?? 0.0;
                    if (kind == "buy")
                    {
                        state.Quantity += record.quantity.Value;
                        state.TradingCashFlow -= gross + fee;
                        state.NewBuyBase += gross + fee;
                    }
                    else
                    {
                        if (record.quantity.Value > state.Quantity + 0.000001) return null;
                        state.Quantity -= record.quantity.Value;
                        state.TradingCashFlow += gross - fee;
                    }
                }
                else if (kind == "dividend" || kind == "fee")
                {
                    if (!Positive(record.amount)) return null;
                    state.TradingCashFlow += kind == "dividend" ? record.amount.Value : -record.amount.Value;
                }
                else return null;
            }

            if (quoteDate == DateTime.ParseExact(basis.anchorDate, "yyyy-MM-dd",
                CultureInfo.InvariantCulture) && appliedTrades == 0)
            {
                foreach (var state in states.Values)
                {
                    Quote anchorQuote;
                    DateTime itemQuoteDate;
                    if (!quoteMap.TryGetValue(state.Symbol, out anchorQuote) ||
                        !ValidQuote(anchorQuote, out itemQuoteDate) ||
                        itemQuoteDate != quoteDate ||
                        Math.Abs(anchorQuote.Price - state.AnchorClosePrice) > 0.000001)
                    {
                        return null;
                    }
                }
                return new TickerAutoPerformanceResult
                {
                    Document = officialAnchor,
                    Status = "official-anchor",
                    IsEstimate = false,
                    QuoteDate = basis.anchorDate,
                    EffectiveRateBase = EffectiveRateBase(basis, officialAnchor),
                    AppliedTradeCount = 0
                };
            }

            var items = new List<TickerPerformanceItem>();
            var sumDelta = 0.0;
            foreach (var state in states.Values.OrderBy(value => value.Symbol,
                StringComparer.OrdinalIgnoreCase))
            {
                var currentValue = 0.0;
                if (state.Quantity > 0.000001)
                {
                    Quote quote;
                    DateTime itemQuoteDate;
                    if (!quoteMap.TryGetValue(state.Symbol, out quote) ||
                        !ValidQuote(quote, out itemQuoteDate) || itemQuoteDate != quoteDate)
                    {
                        return null;
                    }
                    currentValue = state.Quantity * quote.Price;
                }
                var delta = RoundMoney(currentValue -
                    state.AnchorQuantity * state.AnchorClosePrice + state.TradingCashFlow);
                sumDelta += delta;
                var profit = RoundMoney(state.AnchorYearProfit + delta);
                var denominator = state.AnchorRateBase + state.NewBuyBase;
                if (denominator <= 0.0 || !Finite(denominator))
                {
                    // A cash-only event for a security absent from the anchor still
                    // changes account P&L, but has no defensible security rate base.
                    if (state.Quantity > 0.000001) return null;
                    continue;
                }
                var rate = RoundRate(profit / denominator * 100.0);
                items.Add(new TickerPerformanceItem
                {
                    symbol = state.Symbol,
                    yearProfit = profit,
                    yearReturnPct = rate
                });
            }

            var totalProfit = RoundMoney(officialAnchor.yearProfit.Value + sumDelta);
            var totalBase = EffectiveRateBase(basis, officialAnchor) + netExternalTransfers;
            if (!Finite(totalBase) || totalBase <= 0.0) return null;
            var totalRate = RoundRate(officialAnchor.yearReturnPct.Value +
                (totalProfit - officialAnchor.yearProfit.Value) / totalBase * 100.0);
            var date = quoteDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var document = new TickerPerformanceDocument
            {
                schemaVersion = 1,
                asOfDate = date,
                source = "本机估算（根据本地基准和交易记录）",
                yearProfit = totalProfit,
                yearReturnPct = totalRate,
                items = items.ToArray()
            };
            return new TickerAutoPerformanceResult
            {
                Document = document,
                Status = "estimated",
                IsEstimate = true,
                QuoteDate = date,
                EffectiveRateBase = totalBase,
                AppliedTradeCount = appliedTrades
            };
        }

        private static double EffectiveRateBase(TickerAutoBasis basis,
            TickerPerformanceDocument officialAnchor)
        {
            return (officialAnchor.yearProfit.Value - basis.previousYearProfit) /
                ((officialAnchor.yearReturnPct.Value - basis.previousYearReturnPct) / 100.0);
        }

        private static double RateBase(double previousProfit, double previousRate,
            double anchorProfit, double anchorRate)
        {
            double low0, high0, low1, high1;
            RateBaseRange(previousProfit, previousRate, out low0, out high0);
            RateBaseRange(anchorProfit, anchorRate, out low1, out high1);
            var lower = Math.Max(low0, low1);
            var upper = Math.Min(high0, high1);
            if (!Finite(lower) || !Finite(upper) || lower <= 0.0 || upper < lower)
            {
                throw new InvalidOperationException("Annual rate denominator has no two-day overlap.");
            }
            return (lower + upper) / 2.0;
        }

        private static void RateBaseRange(double profit, double displayedRate,
            out double lower, out double upper)
        {
            if (!Finite(profit) || !Finite(displayedRate) ||
                profit == 0.0 || displayedRate == 0.0 ||
                Math.Sign(profit) != Math.Sign(displayedRate))
            {
                throw new InvalidOperationException("Cannot infer annual rate denominator.");
            }
            var absoluteRate = Math.Abs(displayedRate);
            var absoluteProfit = Math.Abs(profit);
            if (absoluteRate <= 0.005)
            {
                throw new InvalidOperationException("Displayed annual rate is too close to zero.");
            }
            lower = absoluteProfit * 100.0 / (absoluteRate + 0.005);
            upper = absoluteProfit * 100.0 / (absoluteRate - 0.005);
        }

        private static bool ValidQuote(Quote quote, out DateTime date)
        {
            date = DateTime.MinValue;
            return quote != null && Finite(quote.Price) && quote.Price > 0.0 &&
                !string.IsNullOrEmpty(quote.QuoteTime) && quote.QuoteTime.Length >= 8 &&
                DateTime.TryParseExact(quote.QuoteTime.Substring(0, 8), "yyyyMMdd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }

        private static bool Positive(double? value)
        {
            return value.HasValue && Finite(value.Value) && value.Value > 0.0;
        }

        private static bool Finite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static double RoundMoney(double value)
        {
            return Math.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        private static double RoundRate(double value)
        {
            return Math.Round(value, 2, MidpointRounding.AwayFromZero);
        }
    }
}
