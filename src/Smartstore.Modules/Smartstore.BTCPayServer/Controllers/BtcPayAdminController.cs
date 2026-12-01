using Microsoft.AspNetCore.Mvc;
using Smartstore.ComponentModel;
using Smartstore.Core.Security;
using Smartstore.Engine.Modularity;
using Smartstore.Web.Controllers;
using Smartstore.Web.Modelling.Settings;
using Smartstore.BTCPayServer.Models;
using Smartstore.Core.Common.Services;
using Smartstore.Core;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using BTCPayServer.Client;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Smartstore.BTCPayServer.Configuration;
using Smartstore.BTCPayServer.Services;
using Smartstore.Core.Checkout.Payment;

namespace Smartstore.BTCPayServer.Controllers
{
    [Area("Admin")]
    [Route("[area]/btcpayserver/{action=index}/{id?}")]
    public class BtcPayAdminController : ModuleController
    {
        private readonly ICommonServices _services;
        private readonly BtcPayService _btcPayService;
        private readonly LinkGenerator _linkGenerator;
        private readonly IProviderManager _providerManager;
        private readonly ICurrencyService _currencyService;
        private readonly PaymentSettings _paymentSettings;

        public BtcPayAdminController(
            BtcPayService btcPayService,
            LinkGenerator linkGenerator,
            ICommonServices services,
            IProviderManager providerManager,
            ICurrencyService currencyService,
            PaymentSettings settings)
        {
            _btcPayService = btcPayService;
            _linkGenerator = linkGenerator;
            _providerManager = providerManager;
            _currencyService = currencyService;
            _paymentSettings = settings;
            _services = services;
        }

        [LoadSetting, AuthorizeAdmin]
        public IActionResult Configure(BtcPaySettings settings)
        {
            var model = MiniMapper.Map<BtcPaySettings, ConfigurationModel>(settings);
            var myStore = _services.StoreContext.CurrentStore;

            ViewBag.Provider = _providerManager.GetProvider("Smartstore.BTCPayServer").Metadata;
            ViewBag.StoreCurrencyCode = _currencyService.PrimaryCurrency.CurrencyCode ?? "EUR";
            ViewBag.UrlWebHook = myStore.Url + "BtcPayHook/Process";

            ViewBag.UrlWebHook = new Uri(new Uri(myStore.Url),
                _linkGenerator.GetPathByAction("Process", "BtcPayHook"));


            var sViewMsg = HttpContext.Session.GetString("ViewMsg");
            if (!string.IsNullOrEmpty(sViewMsg))
            {
                ViewBag.ViewMsg = sViewMsg;
                HttpContext.Session.SetString("ViewMsg", "");
            }

            var sViewMsgError = HttpContext.Session.GetString("ViewMsgError");
            if (!string.IsNullOrEmpty(sViewMsgError))
            {
                ViewBag.ViewMsgError = sViewMsgError;
                HttpContext.Session.SetString("ViewMsgError", "");
            }

            return View(model);
        }

        private string? GetRedirectUri(BtcPaySettings btcPaySettings)
        {
            if (string.IsNullOrEmpty(btcPaySettings?.BtcPayUrl) ||
                !Uri.TryCreate(btcPaySettings?.BtcPayUrl, UriKind.Absolute, out var btcpayUri))
            {
                return null;
            }

            var myStore = _services.StoreContext.CurrentStore;
            // the callback deliberately carries the state as its ONLY query
            // parameter: a nested query inside the authorize redirect does not
            // survive BTCPay's login round-trip (one decode level is lost,
            // which splits the callback at "&" and drops the extra parameters).
            // A plain hex state has no separators and survives; the BTCPay URL
            // is already persisted by the Configure POST, so it does not need
            // to travel in the callback.
            var adminUrl = new Uri(new Uri(myStore.Url),
                _linkGenerator.GetPathByAction(HttpContext,"GetAutomaticApiKeyConfig", "BtcPayAdmin",
                    new {state = btcPaySettings.AuthorizeState}));
            var uri = BTCPayServerClient.GenerateAuthorizeUri(btcpayUri,
                new[]
                {
                    Policies.CanCreateInvoice, // create invoices for payment
                    Policies.CanViewInvoices, // fetch created invoices to check status
                    Policies.CanModifyInvoices, // able to mark an invoice invalid in case merchant wants to void the order
                    Policies.CanModifyStoreWebhooks, // able to create the webhook required automatically
                    Policies.CanViewStoreSettings, // able to fetch rates
                    Policies.CanCreateNonApprovedPullPayments // able to create refunds
                },
                true, true, ($"SmartStore{myStore.Id}", adminUrl));
            return uri + $"&applicationName={HttpUtility.UrlEncode(myStore.Name)}";
        }

        [HttpPost, SaveSetting, AuthorizeAdmin]
        public async Task<IActionResult> Configure(ConfigurationModel model, BtcPaySettings settings,
            string command = null)
        {
            if (command == "delete")
            {
                settings.ApiKey = "";
                settings.BtcPayStoreID = "";
                settings.WebHookSecret = "";
                settings.BtcPayUrl = "";
                settings.AuthorizeState = null;
                settings.AuthorizeStateIssuedAtUtc = 0;
                ModelState.Clear();
                _paymentSettings.ActivePaymentMethodSystemNames.Remove("Smartstore.BTCPayServer");

                HttpContext.Session.SetString("ViewMsg", "Settings cleared and payment method deactivated");
                return Configure(settings);
            }

            if (command == "activate" && model.IsConfigured())
            {
                _paymentSettings.ActivePaymentMethodSystemNames.Add("Smartstore.BTCPayServer");

                await _services.SettingFactory.SaveSettingsAsync(_paymentSettings);

                HttpContext.Session.SetString("ViewMsg", "Payment method activated");
            }

            if (command == "getautomaticapikeyconfig")
            {
                MiniMapper.Map(model, settings);

                // a fresh one-time token is issued for every automatic
                // configuration attempt; the BTCPay callback is only accepted
                // while it presents this token and only within a short window
                settings.AuthorizeState = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                settings.AuthorizeStateIssuedAtUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

                string? result = GetRedirectUri(settings);
                if (result != null)
                {
                    return Redirect(result);
                }

                HttpContext.Session.SetString("ViewMsgError",
                    "Cannot generate automatic configuration URL. Please check your BTCPay URL.");
                return Configure(settings);
            }

            if (!ModelState.IsValid)
            {
                HttpContext.Session.SetString("ViewMsgError", "Incorrect data");
                return Configure(settings);
            }

            ModelState.Clear();
            MiniMapper.Map(model, settings);

            HttpContext.Session.SetString("ViewMsg", "Save OK");
            return RedirectToAction(nameof(Configure));
        }


        //[HttpPost, AuthorizeAdmin]
        // called back by the BTCPay server after the admin authorized the API
        // key; no antiforgery token can be sent by a server-to-server POST, so
        // the request is protected by the one-time state token instead
        [HttpPost]
        public async Task<IActionResult> GetAutomaticApiKeyConfig()
        {
            var settings = await _services.SettingFactory.LoadSettingsAsync<BtcPaySettings>(_services.StoreContext.CurrentStore.Id);

            // the callback is protected by the one-time token that was issued
            // to the admin when the automatic configuration was started
            Request.Query.TryGetValue("state", out var statex);
            var state = statex.FirstOrDefault() ?? string.Empty;
            if (!StateTokenMatches(state, settings.AuthorizeState))
            {
                return NotFound();
            }

            // the token expires quickly so that an abandoned setup does not
            // leave an indefinitely reusable callback
            var stateAgeSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - settings.AuthorizeStateIssuedAtUtc;
            if (settings.AuthorizeStateIssuedAtUtc <= 0 || stateAgeSeconds is < 0 or > MaxAuthorizeStateAgeSeconds)
            {
                return NotFound();
            }

            // the token is consumed before any provider I/O; a replayed
            // callback is rejected from this point on
            settings.AuthorizeState = null;
            settings.AuthorizeStateIssuedAtUtc = 0;
            await _services.SettingFactory.SaveSettingsAsync(settings);

            try
            {
                Request.Form.TryGetValue("apiKey", out var apiKey);
                Request.Form.TryGetValue("permissions[]", out var permissions);
                Permission.TryParse(permissions.FirstOrDefault(), out var permission);

                settings.ApiKey = apiKey;
                settings.BtcPayStoreID = permission.Scope;
                try
                {
                    if (permission.Scope is null)
                    {
                        settings.BtcPayStoreID = await _btcPayService.GetStoreId(settings);
                    }

                    if (string.IsNullOrEmpty(settings.WebHookSecret))
                    {
                        var webhookUrl = new Uri(new Uri(_services.StoreContext.CurrentStore.Url),
                            _linkGenerator.GetPathByAction("Process", "BtcPayHook"));
                        settings.WebHookSecret = await _btcPayService.CreateWebHook(settings, webhookUrl.ToString());
                    }
                }
                catch (Exception e)
                {
                }

                // fail closed: activate only when the authorization returned a
                // usable API key and store
                if (string.IsNullOrEmpty(settings.ApiKey) || string.IsNullOrEmpty(settings.BtcPayStoreID))
                {
                    await _services.SettingFactory.SaveSettingsAsync(settings);

                    HttpContext.Session.SetString("ViewMsgError",
                        "Automatic configuration failed: the BTCPay server did not return a valid API key and store. The payment method was not activated.");
                }
                else
                {
                    _paymentSettings.ActivePaymentMethodSystemNames.Add("Smartstore.BTCPayServer");

                    await _services.SettingFactory.SaveSettingsAsync(_paymentSettings);
                    await _services.SettingFactory.SaveSettingsAsync(settings);

                    HttpContext.Session.SetString("ViewMsg",
                        "Settings automatically configured and payment method activated.");

                    if (string.IsNullOrEmpty(settings.WebHookSecret))
                    {
                        HttpContext.Session.SetString("ViewMsgError",
                            "The webhook could not be created automatically. Payment status updates may be delayed until a webhook secret is configured.");
                    }
                }
            }
            catch (Exception ex)
            {
                HttpContext.Session.SetString("ViewMsgError", "Error during automatic configuration");
                Logger.Error(ex.Message);
            }

            return RedirectToAction(nameof(Configure));
        }

        /// <summary>
        /// Maximum age (in seconds) of an automatic configuration callback token
        /// </summary>
        private const int MaxAuthorizeStateAgeSeconds = 15 * 60;

        private static bool StateTokenMatches(string provided, string? expected)
        {
            if (string.IsNullOrEmpty(expected))
                return false;

            var providedBytes = Encoding.UTF8.GetBytes(provided);
            var expectedBytes = Encoding.UTF8.GetBytes(expected);

            return providedBytes.Length == expectedBytes.Length &&
                CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
        }
    }
}