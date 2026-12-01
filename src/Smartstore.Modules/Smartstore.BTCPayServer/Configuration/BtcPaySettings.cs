using Smartstore.Core.Configuration;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Smartstore.BTCPayServer.Configuration
{
    /// <summary>
    /// Represents settings of BtcPay payment plugin
    /// </summary>
    // BindNever: the settings instance is provided by the [LoadSetting] filter;
    // request binding of the (empty) settings type on the Configure GET would
    // otherwise leave an invalid ModelState entry that renders the fields
    // with a false validation error state
    [BindNever]
    public class BtcPaySettings : ISettings
    {
        /// <summary>
        /// The url of your BTCPay instance
        /// </summary>
        // nullable: a non-nullable string implicitly becomes [Required] for
        // model binding (NRT), and the empty settings instance bound on the
        // Configure GET would then leave a false validation error state
        public string? BtcPayUrl { get; set; }

        /// <summary>
        /// The API Key value generated in your BTCPay instance
        /// </summary>
        public string? ApiKey { get; set; }

        /// <summary>
        /// The BTCPay StoreID
        /// </summary>
        public string? BtcPayStoreID { get; set; }

        /// <summary>
        /// The WebHook Secret value generated in your BTCPay instance
        /// </summary>
        public string? WebHookSecret { get; set; }

        /// <summary>
        /// One-time token that protects the automatic configuration callback
        /// (a fresh token is issued each time an admin starts the automatic
        /// configuration and is required by the callback)
        /// </summary>
        public string? AuthorizeState { get; set; }

        /// <summary>
        /// Unix timestamp (UTC) of when the automatic configuration callback
        /// token was issued; callbacks are rejected once the token is expired
        /// </summary>
        public long AuthorizeStateIssuedAtUtc { get; set; }

        public decimal AdditionalFee { get; set; }

        public bool AdditionalFeePercentage { get; set; }

    }
}