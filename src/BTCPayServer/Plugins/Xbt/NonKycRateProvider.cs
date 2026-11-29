using System;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BTCPayServer.Rating;
using BTCPayServer.Services.Rates;
using Newtonsoft.Json.Linq;

namespace BTCPayServer.Plugins.Xbt;

public sealed class NonKycRateProvider(IHttpClientFactory factory) : IRateProvider
{
    public const string TickerEndpoint = "https://api.nonkyc.io/api/v2/ticker/BTCB2_USDT";
    public const string TradesEndpoint = "https://api.nonkyc.io/api/v2/market/trades?symbol=BTCB2%2FUSDT&limit=1";
    public RateSourceInfo RateSourceInfo => new("nonkyc", "NonKYC BTCB2/USDT", TickerEndpoint);

    public async Task<PairRate[]> GetRatesAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var client = factory.CreateClient(nameof(NonKycRateProvider));
        client.DefaultRequestHeaders.UserAgent.ParseAdd("XBTPAY-Market-Quote/1.0");
        var ticker = client.GetStringAsync(TickerEndpoint, timeout.Token);
        var trades = client.GetStringAsync(TradesEndpoint, timeout.Token);
        await Task.WhenAll(ticker, trades);
        return Parse(JObject.Parse(await ticker), JArray.Parse(await trades), DateTimeOffset.UtcNow);
    }

    public static PairRate[] Parse(JObject ticker, JArray trades, DateTimeOffset now)
    {
        if (ticker.Value<string>("ticker_id") != "BTCB2_USDT" ||
            ticker.Value<string>("type") != "market" ||
            ticker.Value<string>("base_currency") != "BTCB2" ||
            ticker.Value<string>("target_currency") != "USDT")
            throw new FormatException("NonKYC did not return the BLAKE2b BTCB2/USDT market");

        if (trades.First is not JObject trade ||
            trade["timestamp"]?.Type != JTokenType.Integer ||
            trade.Value<long>("timestamp") < now.AddMinutes(-5).ToUnixTimeMilliseconds() ||
            trade.Value<long>("timestamp") > now.AddSeconds(30).ToUnixTimeMilliseconds())
            throw new FormatException("NonKYC trade is missing, stale or has an invalid timestamp");

        if (!decimal.TryParse(trade.Value<string>("price"), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var price) || price <= 0 ||
            !decimal.TryParse(ticker.Value<string>("last_price"), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var last) || last <= 0 ||
            Math.Abs(last / price - 1m) > 0.02m)
            throw new FormatException("NonKYC ticker and trade prices are invalid or disagree");

        return new[] { new PairRate(new CurrencyPair("XBT", "USDT"), new BidAsk(price, price)) };
    }
}
