using System;
using System.Collections.Generic;
using System.Linq;

namespace WindowsStockTicker
{
    internal static class DemoQuotes
    {
        public static List<Quote> ForSymbols(IEnumerable<string> symbols)
        {
            return symbols.Select(symbol =>
            {
                bool first = string.Equals(symbol, "sh699998", StringComparison.OrdinalIgnoreCase);
                return new Quote
                {
                    Symbol = symbol, Code = symbol.Substring(2),
                    Name = first ? "演示证券 A" : "演示证券 B",
                    Price = first ? 11.50 : 20.20, Change = first ? 0.50 : -0.30,
                    ChangePct = first ? 4.55 : -1.46, QuoteTime = "20240108150000"
                };
            }).ToList();
        }

        public static MinutePrices Minutes(string symbol)
        {
            var quote = ForSymbols(new[] { symbol })[0];
            var previous = quote.Price - quote.Change;
            return new MinutePrices
            {
                TradingDate = "20240108",
                Prices = new[] { previous, previous + 0.14, previous - 0.10, previous + 0.09, quote.Price }
            };
        }
    }
}
