namespace LancachePrefill.Common
{
    /// <summary>
    /// Attempts to automatically resolve the Lancache's IP address, allowing users to be able to run the prefill on the same machine as the Lancache.
    ///
    /// Will automatically try to detect the Lancache through the poisoned DNS entries, however if that is not possible it will then check
    /// 'localhost' to see if the Lancache is available locally.  If the server is not available on 'localhost', then 172.17.0.1 will be checked to see if
    /// the prefill is running from a docker container
    /// </summary>
    public static class LancacheIpResolver
    {
        private static IAnsiConsole _ansiConsole;
        private static DetectedServer _detectedServer;

        private static readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromMilliseconds(500) };

        // Well beyond any resolver that is going to answer at all, so this can only fire on one that has gone dark.
        private static readonly TimeSpan _dnsTimeout = TimeSpan.FromSeconds(90);

        /// <summary>
        /// User-Agent prefix of the one request a run sends at its start; the run's operation id follows it.
        /// Must stay in sync with PREFILL_RUN_USER_AGENT_PREFIX in the manager's rust-processor/src/service_utils.rs.
        /// </summary>
        public const string RunProbeUserAgentPrefix = "lancache-prefill-run/";

        /// <summary>
        /// Builds the request that tells the manager which client address the LANCache logs for this run.
        /// The heartbeat path is answered by the cache itself, so the request never causes an upstream fetch.
        /// The operation id rides in the User-Agent because every cache log format records it.
        /// </summary>
        public static HttpRequestMessage BuildRunProbeRequest(string lancacheAddress, string cdnHost, string operationId)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"http://{lancacheAddress}/lancache-heartbeat"));
            request.Headers.Host = cdnHost;
            request.Headers.TryAddWithoutValidation("User-Agent", RunProbeUserAgentPrefix + operationId);
            return request;
        }

        /// <summary>
        /// Sends the run's tagged heartbeat to the LANCache this run downloads from.  The manager records the client
        /// address the cache logs for this request as the run's prefill address.
        ///
        /// The address is resolved outside the catch, so a cache that cannot be found fails the run exactly as its
        /// first download would.  A failed send only loses the address measurement, so it is logged and the run goes on.
        /// </summary>
        public static async Task SendRunProbeAsync(IAnsiConsole ansiConsole, string cdnHost, string operationId,
            System.Threading.CancellationToken cancellationToken)
        {
            var lancacheAddress = await ResolveLancacheIpAsync(ansiConsole, cdnHost).ConfigureAwait(false);
            try
            {
                using var request = BuildRunProbeRequest(lancacheAddress, cdnHost, operationId);
                using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The probe is best effort; the run must go on whatever the send throws.
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                ansiConsole.LogMarkupLine(LightYellow(
                    $"Could not send the start request for run {operationId.EscapeMarkup()}; its traffic will not be told apart from other traffic. {ex.Message.EscapeMarkup()}"));
            }
#pragma warning restore CA1031
        }

#pragma warning disable CA1054 // Hostnames and IP literals are accepted before a request URI is constructed.
        public static async Task<string> ResolveLancacheIpAsync(IAnsiConsole ansiConsole, string cdnUrl)
#pragma warning restore CA1054
        {
            ArgumentNullException.ThrowIfNull(ansiConsole);
            ArgumentException.ThrowIfNullOrWhiteSpace(cdnUrl);

            _ansiConsole ??= ansiConsole;

            // Returned cached server if previously detected
            if (_detectedServer != null)
            {
                return _detectedServer.IpAddress.ToString();
            }

            // Check for explicit Lancache IP override via environment variable (useful for Docker)
            var lancacheIpOverride = Environment.GetEnvironmentVariable("LANCACHE_IP");
            if (!string.IsNullOrWhiteSpace(lancacheIpOverride))
            {
                _ansiConsole.LogMarkupLine($"Using Lancache server from LANCACHE_IP environment variable: {Cyan(lancacheIpOverride)}");
                if (IPAddress.TryParse(lancacheIpOverride, out var ip))
                {
                    _detectedServer = new DetectedServer(lancacheIpOverride, ip);
                    return lancacheIpOverride;
                }
                // If it's a hostname, resolve it
                var addresses = await ResolveHostAddressesAsync(lancacheIpOverride).ConfigureAwait(false);
                var ipv4 = addresses.FirstOrDefault(e => e.AddressFamily == AddressFamily.InterNetwork);
                if (ipv4 != null)
                {
                    _detectedServer = new DetectedServer(lancacheIpOverride, ipv4);
                    return ipv4.ToString();
                }
                throw new LancacheNotFoundException($"Could not resolve LANCACHE_IP '{lancacheIpOverride}' to an IP address");
            }

            await _ansiConsole.StatusSpinner().StartAsync("Detecting Lancache server...", async _ =>
            {
                _detectedServer = await DetectLancacheServerAsync(cdnUrl).ConfigureAwait(false);
            }).ConfigureAwait(false);

            if (_detectedServer != null)
            {
                _ansiConsole.LogMarkupLine($"Detected Lancache server at {Cyan(_detectedServer.Url)} [[{MediumPurple(_detectedServer.IpAddress)}]]");
                return _detectedServer.IpAddress.ToString();
            }

            // If no server was detected, checks for common configuration issues
            await DetectPublicIpAsync(cdnUrl).ConfigureAwait(false);
            await IsLancacheServerRunningAsync(cdnUrl).ConfigureAwait(false);

            throw new LancacheNotFoundException("Unable to detect Lancache server!");
        }

        private static async Task<DetectedServer> DetectLancacheServerAsync(string cdnUrl)
        {
            // Tries to resolve poisoned DNS record, then localhost, then Docker's host, and finally the local machine
            var localMachineName = Dns.GetHostName();
            var possibleLancacheUrls = new List<string> { cdnUrl, "localhost" };

            // Add Docker gateway by reading network interface (works in any container)
            var defaultGateway = GetDefaultGateway();
            if (defaultGateway != null)
            {
                possibleLancacheUrls.Add(defaultGateway.ToString());
            }
            possibleLancacheUrls.Add(localMachineName);

            foreach (var url in possibleLancacheUrls)
            {
                _ansiConsole.LogMarkupVerbose($"Checking for Lancache at {Cyan(url)}");
                //TODO make this do ipv6 correctly
                // Gets a list of ipv4 addresses, Lancache cannot use ipv6 currently
                var ipAddresses = (await ResolveHostAddressesAsync(url).ConfigureAwait(false))
                    .Where(e => e.AddressFamily == AddressFamily.InterNetwork)
                    .ToArray();

                // If there are no private IPs, then continue onto the next url.  Lancache's IP must resolve to an RFC 1918 address
                if (!ipAddresses.Any(e => e.IsPrivateAddress()))
                {
                    continue;
                }

                // DNS hostnames can possibly resolve to more than one IP address (one-to-many), so we must check each one for a Lancache server
                foreach (var ip in ipAddresses)
                {
                    try
                    {
                        // If the IP resolves to a private subnet, then we want to query the Lancache server to see if it is actually there.
                        var response = await _httpClient.GetAsync(new Uri($"http://{ip}/lancache-heartbeat")).ConfigureAwait(false);
                        if (response.Headers.Contains("X-LanCache-Processed-By"))
                        {
                            return new DetectedServer(url, ip);
                        }
                    }
                    catch (Exception e) when (e is HttpRequestException | e is TaskCanceledException)
                    {
                        // Target machine refused connection errors are to be expected if there is no Lancache at that IP address.
                        // We will be catching those exceptions as well as timeout exceptions, so we can try the next IP address.
                    }
                }
            }
            return null;
        }

        private static async Task DetectPublicIpAsync(string cdnUrl)
        {
            var ipAddresses = await ResolveHostAddressesAsync(cdnUrl).ConfigureAwait(false);
            var resolvedIp = ipAddresses.First(e => e.AddressFamily == AddressFamily.InterNetwork);

            if (ipAddresses.Any(e => e.IsPrivateAddress()))
            {
                return;
            }

            // If a public IP address is resolved, then it means that the Lancache is not configured properly, and we would end up downloading from the internet.
            _ansiConsole.MarkupLine(LightYellow($" Warning!  {White(cdnUrl)} is resolving to a public IP address {Cyan($"({resolvedIp})")}.\n" +
                                                        $" {White(cdnUrl)} must resolve to a private RFC1918 address to work correctly.\n" +
                                                         " Please check your Lancache configuration and try again.\n"));

            throw new LancacheNotFoundException($"Lancache server is resolving to a public IP : {resolvedIp}");
        }

        private static async Task IsLancacheServerRunningAsync(string cdnUrl)
        {
            var ipAddresses = await ResolveHostAddressesAsync(cdnUrl).ConfigureAwait(false);
            var resolvedIp = ipAddresses.First(e => e.AddressFamily == AddressFamily.InterNetwork);

            try
            {
                // Attempting to see if the Lancache server at the resolved IP is running
                await _httpClient.GetAsync(new Uri($"http://{resolvedIp}/lancache-heartbeat")).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException | e is TaskCanceledException)
            {
                _ansiConsole.MarkupLine(Red($" Error!  {White(cdnUrl)} is resolving to a private IP address {Cyan($"({resolvedIp})")},\n" +
                                            " however no Lancache can be found at that address.  The Lancache server may possibly not be running." +
                                            " Please check your configuration, and try again.\n"));
                throw new LancacheNotFoundException($"No Lancache server detected at {resolvedIp}");
            }
        }

        /// <summary>
        /// Resolves a hostname to its addresses, bounded so that a DNS server which accepts the query and then
        /// never answers fails detection instead of stalling it silently.  The overload of GetHostAddressesAsync
        /// used here takes neither a timeout nor a token, so the bound has to be applied around it.
        ///
        /// Throws LancacheNotFoundException rather than the raw TimeoutException because a resolver that has gone
        /// dark means no app can be prefilled at all, and callers already treat that exception as a reason to stop
        /// the run rather than fail one app and move on to the next.
        /// </summary>
        private static async Task<IPAddress[]> ResolveHostAddressesAsync(string host)
        {
            try
            {
                return await Dns.GetHostAddressesAsync(host).WaitAsync(_dnsTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException e)
            {
                throw new LancacheNotFoundException(
                    $"DNS did not answer within {_dnsTimeout.TotalSeconds} seconds while looking up '{host}'.  " +
                    "The Lancache cannot be found until name resolution works, so check that the DNS server this machine uses, " +
                    "typically a lancache-dns container, is running and reachable.", e);
            }
        }

        /// <summary>
        /// Gets the default gateway IP from the container's network interface.
        /// In Docker, this will be the bridge network gateway (e.g., 172.17.0.1).
        /// </summary>
        private static IPAddress GetDefaultGateway()
        {
            try
            {
                return NetworkInterface
                    .GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up)
                    .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .SelectMany(n => n.GetIPProperties()?.GatewayAddresses ?? Enumerable.Empty<GatewayIPAddressInformation>())
                    .Select(g => g?.Address)
                    .FirstOrDefault(a => a != null && a.AddressFamily == AddressFamily.InterNetwork);
            }
#pragma warning disable CA1031 // Network enumeration is optional and platform implementations throw different exceptions.
            catch
            {
                return null;
            }
#pragma warning restore CA1031
        }

        private sealed class DetectedServer
        {
            public string Url { get; }
            public IPAddress IpAddress { get; }

            public DetectedServer(string url, IPAddress ipAddress)
            {
                Url = url;
                IpAddress = ipAddress;
            }
        }
    }
}
