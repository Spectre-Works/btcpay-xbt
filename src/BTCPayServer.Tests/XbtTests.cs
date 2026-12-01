using System;
using BTCPayServer.Plugins.Xbt;
using Newtonsoft.Json.Linq;
using Xunit;

namespace BTCPayServer.Tests;

public class XbtTests
{
    [Fact]
    public void MissingXbtNetworkNeverFallsBackToBtc()
    {
        var bitcoin = new BTCPayNetwork { CryptoCode = "BTC" };
        var provider = new BTCPayNetworkProvider(new[] { bitcoin },
            new NBXplorer.NBXplorerNetworkProvider(NBitcoin.ChainName.Mainnet), new BTCPayServer.Logging.Logs());
        Assert.Same(bitcoin, provider.GetNetwork("BTC"));
        Assert.Null(provider.GetNetwork("XBT"));
        Assert.Null(provider.GetNetwork("xbt"));
        Assert.False(provider.Support("XBT"));
    }

    [Fact]
    public void XbtProvidesNoWalletUriForTheSharedBitcoinAddressFormat()
    {
        var id = Payments.PaymentTypes.CHAIN.GetPaymentMethodId("XBT");
        var network = new NBXplorer.NBXplorerNetworkProvider(NBitcoin.ChainName.Mainnet)
            .GetFromCryptoCode("XBT").NBitcoinNetwork;
        Assert.Equal(NBitcoin.Network.Main.UriScheme, network.UriScheme);
        var link = new XbtCopyPaymentLink(id);
        Assert.Equal(id, link.PaymentMethodId);
        Assert.Null(link.GetPaymentLink(new Services.Invoices.PaymentPrompt(), null));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsToggleOnlyOnChain(bool chain)
    {
        var blob = new Data.StoreBlob();
        var other = Payments.PaymentTypes.CHAIN.GetPaymentMethodId("BTC");
        blob.SetExcluded(other, true);
        new XbtSettings { OnChainEnabled = chain }.Apply(blob);
        var read = XbtSettings.From(blob);
        Assert.Equal(chain, read.OnChainEnabled);
        Assert.True(blob.IsExcluded(other));
    }
    [Fact]
    public async System.Threading.Tasks.Task CurrencyDropdownIncludesXbtSats()
    {
        var table = new Services.Rates.CurrencyNameTable(new Services.Rates.CurrencyDataProvider[] {
            new Services.Rates.AssemblyCurrencyDataProvider(typeof(Rating.BidAsk).Assembly, "BTCPayServer.Rating.Currencies.json"),
            new Services.Rates.InMemoryCurrencyDataProvider(new[] {
                new Services.Rates.CurrencyData { Code = "XBT", Name = "Bitcoin BLAKE2b", Crypto = true },
                new Services.Rates.CurrencyData { Code = "BTCB2", Name = "Bitcoin BLAKE2b (XBT)", Crypto = true },
                new Services.Rates.CurrencyData { Code = "XBTSATS", Name = "XBT sats", Crypto = true }
            })
        }, Microsoft.Extensions.Logging.Abstractions.NullLogger<Services.Rates.CurrencyNameTable>.Instance);
        await table.ReloadCurrencyData(default);
        var context = new Microsoft.AspNetCore.Razor.TagHelpers.TagHelperContext(
            new Microsoft.AspNetCore.Razor.TagHelpers.TagHelperAttributeList(),
            new System.Collections.Generic.Dictionary<object, object>(), "test");
        var output = new Microsoft.AspNetCore.Razor.TagHelpers.TagHelperOutput("input",
            new Microsoft.AspNetCore.Razor.TagHelpers.TagHelperAttributeList(),
            (cache, encoder) => System.Threading.Tasks.Task.FromResult<Microsoft.AspNetCore.Razor.TagHelpers.TagHelperContent>(
                new Microsoft.AspNetCore.Razor.TagHelpers.DefaultTagHelperContent()));
        new TagHelpers.CurrenciesSuggestionsTagHelper(table).Process(context, output);
        var html = output.PostElement.GetContent();
        Assert.Contains("value=\"XBTSATS\">XBTSATS - XBT sats</option>", html);
        Assert.Contains("value=\"XBT\">", html);
        Assert.Contains("value=\"BTCB2\">", html);
        Assert.DoesNotContain("value=\"USDC\">", html);
    }

    [Fact]
    public void Btcb2IsExactlyOneXbtWithoutAnExchangeQuote()
    {
        var rules = Rating.RateRules.Parse(string.Join("\n", XbtPlugin.RateRules));
        foreach (var pair in new[] { "BTCB2_XBT", "XBT_BTCB2" })
        {
            var rule = rules.GetRuleFor(Rating.CurrencyPair.Parse(pair));
            Assert.True(rule.Reevaluate());
            Assert.Equal(1m, rule.BidAsk.Bid);
        }
        var sats = rules.GetRuleFor(new Rating.CurrencyPair("BTCB2", "XBTSATS"));
        Assert.True(sats.Reevaluate());
        Assert.Equal(100000000m, sats.BidAsk.Bid);
    }
    [Fact]
    public void XbtSatsConversionIsExactAndIndependentOfExchange()
    {
        var rules = Rating.RateRules.Parse(string.Join("\n", XbtPlugin.RateRules));
        var forward = rules.GetRuleFor(new Rating.CurrencyPair("XBT", XbtPlugin.SatsCurrency));
        Assert.True(forward.Reevaluate());
        Assert.Equal(100000000m, forward.BidAsk.Bid);
        var reverse = rules.GetRuleFor(new Rating.CurrencyPair(XbtPlugin.SatsCurrency, "XBT"));
        Assert.True(reverse.Reevaluate());
        Assert.Equal(0.00001m, 1000m * reverse.BidAsk.Bid);
        var btcSats = rules.GetRuleFor(new Rating.CurrencyPair("SATS", "BTC"));
        Assert.True(btcSats.Reevaluate());
        Assert.Equal(0.00000001m, btcSats.BidAsk.Bid);
    }

    [Fact]
    public void UsdPricingUsesNonKycUsdtAndKrakenWithoutBtc()
    {
        var rules = Rating.RateRules.Parse(string.Join("\n", XbtPlugin.RateRules));
        var rule = rules.GetRuleFor(new Rating.CurrencyPair("XBT", "USD"));
        rule.ExchangeRates.SetRate("nonkyc", Rating.CurrencyPair.Parse("XBT_USDT"), new Rating.BidAsk(400m));
        rule.ExchangeRates.SetRate("kraken", Rating.CurrencyPair.Parse("USDT_USD"), new Rating.BidAsk(0.999m, 1.001m));
        Assert.True(rule.Reevaluate());
        Assert.Equal(399.6m, rule.BidAsk.Bid);
        Assert.Equal(400.4m, rule.BidAsk.Ask);
        Assert.DoesNotContain("BTC", rule.ToString());
    }

    [Fact]
    public void XbtBtcHasNoImplicitAliasRule()
    {
        var rules = Rating.RateRules.Parse(string.Join("\n", XbtPlugin.RateRules));
        var rule = rules.GetRuleFor(new Rating.CurrencyPair("XBT", "BTC"));
        Assert.False(rule.Reevaluate());
    }

    static JObject Ticker() => JObject.FromObject(new {
        ticker_id = "XBT_USDT", type = "market", base_currency = "XBT",
        target_currency = "USDT", last_price = "401.5"
    });
    static JArray Trades(DateTimeOffset at) => JArray.FromObject(new[] {
        new { price = "400.00", timestamp = at.ToUnixTimeMilliseconds() }
    });

    [Fact]
    public void NonKycPricesXbtFromTheLatestTrade()
    {
        var now = DateTimeOffset.UtcNow;
        var rate = Assert.Single(NonKycRateProvider.Parse(Ticker(), Trades(now), now));
        Assert.Equal("XBT_USDT", rate.CurrencyPair.ToString());
        Assert.Equal(400m, rate.BidAsk.Bid);
    }

    [Fact]
    public void RejectsInvalidNonKycMarketsAndTrades()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Throws<FormatException>(() => NonKycRateProvider.Parse(Ticker(), Trades(now.AddMinutes(-6)), now));
        Assert.Throws<FormatException>(() => NonKycRateProvider.Parse(Ticker(), Trades(now.AddSeconds(31)), now));
        Assert.Throws<FormatException>(() => NonKycRateProvider.Parse(Ticker(), new JArray(), now));
        var ticker = Ticker();
        ticker["base_currency"] = "BTC";
        Assert.Throws<FormatException>(() => NonKycRateProvider.Parse(ticker, Trades(now), now));
        ticker = Ticker();
        ticker["ticker_id"] = "BTCB2_USDT";
        Assert.Throws<FormatException>(() => NonKycRateProvider.Parse(ticker, Trades(now), now));
        ticker = Ticker();
        ticker["last_price"] = "600";
        Assert.Throws<FormatException>(() => NonKycRateProvider.Parse(ticker, Trades(now), now));
        var trades = Trades(now);
        trades[0]!["price"] = "-1";
        Assert.Throws<FormatException>(() => NonKycRateProvider.Parse(Ticker(), trades, now));
    }
}
