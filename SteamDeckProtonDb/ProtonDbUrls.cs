using System;
using System.Net;

namespace SteamDeckProtonDb
{
    /// <summary>
    /// Checks for the configurable API URL and for links that come from API responses.
    /// </summary>
    internal static class ProtonDbUrls
    {
        internal const string DefaultApiUrlFormat = "https://www.protondb.com/api/v1/reports/summaries/{0}.json";

        internal static string GetAppPage(int appId)
        {
            return $"https://www.protondb.com/app/{appId}";
        }

        internal static bool IsValidApiUrlFormat(string format)
        {
            return TryBuildApiUri(format, 123, out _);
        }

        /// <summary>
        /// Fills in the App ID. Fails unless the format has a {0} placeholder and gives an HTTPS URL,
        /// or an HTTP URL on this computer.
        /// </summary>
        internal static bool TryBuildApiUri(string format, int appId, out Uri uri)
        {
            uri = null;
            if (string.IsNullOrWhiteSpace(format) || !format.Contains("{0}"))
            {
                return false;
            }

            try
            {
                if (Uri.TryCreate(string.Format(format, appId), UriKind.Absolute, out var parsed)
                    && (parsed.Scheme == Uri.UriSchemeHttps || IsLocalHttp(parsed)))
                {
                    uri = parsed;
                    return true;
                }

                return false;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        /// <summary>
        /// True for HTTP to localhost or a loopback address. That traffic never leaves the computer.
        /// </summary>
        internal static bool IsLocalHttp(Uri uri)
        {
            return uri.Scheme == Uri.UriSchemeHttp
                && (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                    || (IPAddress.TryParse(uri.DnsSafeHost, out var address) && IPAddress.IsLoopback(address)));
        }

        /// <summary>
        /// Returns the link if it is an HTTPS page on protondb.com, otherwise the game's standard ProtonDB page.
        /// </summary>
        internal static string GetSafeLink(string url, int appId)
        {
            return TryGetProtonDbUri(url, out var uri) ? uri.AbsoluteUri : GetAppPage(appId);
        }

        internal static bool IsSafeLink(string url)
        {
            return TryGetProtonDbUri(url, out _);
        }

        private static bool TryGetProtonDbUri(string url, out Uri uri)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out uri)
                && uri.Scheme == Uri.UriSchemeHttps
                && uri.IsDefaultPort
                && !uri.GetLeftPart(UriPartial.Authority).Contains("@")
                && (uri.Host.Equals("protondb.com", StringComparison.OrdinalIgnoreCase)
                    || uri.Host.EndsWith(".protondb.com", StringComparison.OrdinalIgnoreCase));
        }
    }
}
