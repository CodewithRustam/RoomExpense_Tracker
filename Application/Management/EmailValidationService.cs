using System.Net;
using System.Net.Mail;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Services.Management
{
    public class EmailValidationService : IEmailValidationService
    {
        private static readonly Regex LocalPartRegex = new(
            @"^[a-zA-Z0-9.!#$%&'*+/=?^_`{|}~-]+$",
            RegexOptions.Compiled);

        private static readonly Regex DomainLabelRegex = new(
            @"^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$",
            RegexOptions.Compiled);

        private static readonly TimeSpan ValidDomainCacheTtl = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan InvalidDomainCacheTtl = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan DnsTimeout = TimeSpan.FromMilliseconds(1800);

        private enum DomainMailStatus
        {
            Valid,
            DoesNotExist,
            ExplicitNullMx,
            NoMailServer,
            TransientError
        }

        private readonly IMemoryCache _cache;

        public EmailValidationService(IMemoryCache cache)
        {
            _cache = cache;
        }

        /// <summary>
        /// Validates email syntax, normalizes to lowercase ASCII domain, and verifies DNS MX/A records.
        /// </summary>
        public async Task<EmailValidationResult> ValidateEmailAsync(string? email, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(email))
                return new EmailValidationResult(false, string.Empty, "Email is required.");

            string trimmed = email.Trim();
            if (trimmed.Length > 254 || trimmed.Any(char.IsWhiteSpace))
                return new EmailValidationResult(false, string.Empty, "Please enter a valid email address.");

            int atIndex = trimmed.IndexOf('@');
            if (atIndex <= 0 || atIndex != trimmed.LastIndexOf('@'))
                return new EmailValidationResult(false, string.Empty, "Please enter a valid email address.");

            string localPart = trimmed[..atIndex];
            string rawDomain = trimmed[(atIndex + 1)..];

            if (!IsValidLocalPart(localPart))
                return new EmailValidationResult(false, string.Empty, "Please enter a valid email address.");

            string? asciiDomain = NormalizeAndValidateDomain(rawDomain);
            if (asciiDomain == null)
                return new EmailValidationResult(false, string.Empty, "Please enter a valid email domain (e.g. name@gmail.com).");

            string normalizedEmail = $"{localPart.ToLowerInvariant()}@{asciiDomain}";
            if (!MailAddress.TryCreate(normalizedEmail, out var mailAddr) ||
                !string.Equals(mailAddr.Address, normalizedEmail, StringComparison.OrdinalIgnoreCase))
            {
                return new EmailValidationResult(false, string.Empty, "Please enter a valid email address.");
            }

            var (domainValid, domainError) = await VerifyDomainCanReceiveMailAsync(asciiDomain, ct);
            if (!domainValid)
                return new EmailValidationResult(false, normalizedEmail, domainError);

            return new EmailValidationResult(true, normalizedEmail);
        }

        private static bool IsValidLocalPart(string localPart)
        {
            if (localPart.Length == 0 || localPart.Length > 64)
                return false;

            if (localPart.StartsWith('.') || localPart.EndsWith('.') || localPart.Contains("..", StringComparison.Ordinal))
                return false;

            return LocalPartRegex.IsMatch(localPart);
        }

        private static string? NormalizeAndValidateDomain(string rawDomain)
        {
            if (string.IsNullOrWhiteSpace(rawDomain) || rawDomain.Length > 253)
                return null;

            string asciiDomain;
            try
            {
                asciiDomain = new IdnMapping().GetAscii(rawDomain).Trim().ToLowerInvariant();
            }
            catch
            {
                return null;
            }

            if (asciiDomain.Length > 253 || !asciiDomain.Contains('.'))
                return null;

            var labels = asciiDomain.Split('.');
            if (labels.Length < 2 || labels.Any(l => !DomainLabelRegex.IsMatch(l)))
                return null;

            string tld = labels[^1];
            if (tld.Length < 2 || tld.All(char.IsDigit))
                return null;

            return asciiDomain;
        }

        private async Task<(bool IsValid, string? ErrorMessage)> VerifyDomainCanReceiveMailAsync(
            string asciiDomain,
            CancellationToken ct)
        {
            string cacheKey = $"EmailDomainValidation_{asciiDomain}";
            if (_cache.TryGetValue<(bool IsValid, string? Error)>(cacheKey, out var cached))
                return cached;

            var mxStatus = await QueryDnsMxAsync(asciiDomain, ct);

            // RFC 5321 allows falling back to A/AAAA records when no MX records exist (and domain wasn't NXDOMAIN or null MX).
            if (mxStatus == DomainMailStatus.NoMailServer || mxStatus == DomainMailStatus.TransientError)
            {
                var hostStatus = await CheckHostAddressesAsync(asciiDomain, mxStatus == DomainMailStatus.NoMailServer, ct);
                if (hostStatus != DomainMailStatus.TransientError || mxStatus == DomainMailStatus.TransientError)
                {
                    mxStatus = hostStatus;
                }
            }

            switch (mxStatus)
            {
                case DomainMailStatus.Valid:
                {
                    var valid = (true, (string?)null);
                    _cache.Set(cacheKey, valid, ValidDomainCacheTtl);
                    return valid;
                }
                case DomainMailStatus.DoesNotExist:
                {
                    var invalid = (false, (string?)$"The email domain '{asciiDomain}' does not exist. Please check for typos.");
                    _cache.Set(cacheKey, invalid, InvalidDomainCacheTtl);
                    return invalid;
                }
                case DomainMailStatus.ExplicitNullMx:
                case DomainMailStatus.NoMailServer:
                {
                    var invalid = (false, (string?)$"The email domain '{asciiDomain}' cannot receive emails. Please check the address.");
                    _cache.Set(cacheKey, invalid, InvalidDomainCacheTtl);
                    return invalid;
                }
                default:
                    // Fail open without negative caching if DNS is temporarily unreachable from the host.
                    return (true, null);
            }
        }

        private static async Task<DomainMailStatus> QueryDnsMxAsync(string asciiDomain, CancellationToken ct)
        {
            byte[] queryPacket = BuildDnsMxQuery(asciiDomain, out ushort txId);

            foreach (var dnsServer in GetDnsServers())
            {
                try
                {
                    using var udp = new UdpClient(dnsServer.AddressFamily);
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(DnsTimeout);

                    await udp.SendAsync(queryPacket, new IPEndPoint(dnsServer, 53), timeoutCts.Token);
                    var result = await udp.ReceiveAsync(timeoutCts.Token);

                    var status = ParseDnsMxResponse(result.Buffer, txId);
                    if (status != DomainMailStatus.TransientError)
                        return status;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Single DNS server timed out; try next resolver.
                }
                catch (Exception ex) when (ex is SocketException || ex is InvalidOperationException)
                {
                    // Try next DNS server / fallback.
                }
            }

            return DomainMailStatus.TransientError;
        }

        private static async Task<DomainMailStatus> CheckHostAddressesAsync(
            string asciiDomain,
            bool noMxWasExplicit,
            CancellationToken ct)
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(DnsTimeout);

                var addresses = await Dns.GetHostAddressesAsync(asciiDomain, timeoutCts.Token);
                return addresses.Length > 0
                    ? DomainMailStatus.Valid
                    : (noMxWasExplicit ? DomainMailStatus.NoMailServer : DomainMailStatus.DoesNotExist);
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData)
            {
                return noMxWasExplicit ? DomainMailStatus.NoMailServer : DomainMailStatus.DoesNotExist;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Serilog.Log.Warning(ex, "DNS lookup unavailable while validating email domain {Domain}; skipping strict DNS rejection.", asciiDomain);
                return DomainMailStatus.TransientError;
            }
        }

        private static IReadOnlyList<IPAddress> GetDnsServers()
        {
            var servers = new List<IPAddress>();

            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;

                    foreach (var addr in ni.GetIPProperties().DnsAddresses)
                    {
                        if (addr.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr))
                        {
                            servers.Add(addr);
                        }
                    }
                }
            }
            catch
            {
                // Ignore interface enumeration failures and rely on public resolvers below.
            }

            servers.Add(IPAddress.Parse("1.1.1.1"));
            servers.Add(IPAddress.Parse("8.8.8.8"));

            return servers.Distinct().Take(2).ToList();
        }

        private static byte[] BuildDnsMxQuery(string domain, out ushort txId)
        {
            txId = (ushort)RandomNumberGenerator.GetInt32(1, ushort.MaxValue);
            using var ms = new MemoryStream(64);

            // Header: ID, Flags (RD=1), QDCOUNT=1, AN/NS/AR=0
            ms.WriteByte((byte)(txId >> 8));
            ms.WriteByte((byte)(txId & 0xFF));
            ms.WriteByte(0x01);
            ms.WriteByte(0x00);
            ms.WriteByte(0x00);
            ms.WriteByte(0x01);
            ms.Write(new byte[6]);

            foreach (var label in domain.Split('.'))
            {
                byte[] labelBytes = Encoding.ASCII.GetBytes(label);
                ms.WriteByte((byte)labelBytes.Length);
                ms.Write(labelBytes);
            }
            ms.WriteByte(0x00);

            // QTYPE = 15 (MX), QCLASS = 1 (IN)
            ms.WriteByte(0x00);
            ms.WriteByte(0x0F);
            ms.WriteByte(0x00);
            ms.WriteByte(0x01);

            return ms.ToArray();
        }

        private static DomainMailStatus ParseDnsMxResponse(byte[] resp, ushort expectedTxId)
        {
            if (resp.Length < 12)
                return DomainMailStatus.TransientError;

            ushort respTxId = (ushort)((resp[0] << 8) | resp[1]);
            if (respTxId != expectedTxId)
                return DomainMailStatus.TransientError;

            bool truncated = (resp[2] & 0x02) != 0;
            if (truncated)
                return DomainMailStatus.TransientError;

            int rcode = resp[3] & 0x0F;
            if (rcode == 3)
                return DomainMailStatus.DoesNotExist;
            if (rcode != 0)
                return DomainMailStatus.TransientError;

            int qdCount = (resp[4] << 8) | resp[5];
            int anCount = (resp[6] << 8) | resp[7];

            int offset = 12;
            for (int i = 0; i < qdCount; i++)
            {
                if (!SkipDnsName(resp, ref offset) || offset + 4 > resp.Length)
                    return DomainMailStatus.TransientError;
                offset += 4;
            }

            bool sawNullMx = false;
            for (int i = 0; i < anCount; i++)
            {
                if (!SkipDnsName(resp, ref offset) || offset + 10 > resp.Length)
                    return DomainMailStatus.TransientError;

                int rrType = (resp[offset] << 8) | resp[offset + 1];
                int rdLength = (resp[offset + 8] << 8) | resp[offset + 9];
                offset += 10;

                if (offset + rdLength > resp.Length)
                    return DomainMailStatus.TransientError;

                if (rrType == 15 && rdLength >= 3) // MX record: 2-byte preference + exchange name
                {
                    if (resp[offset + 2] == 0x00)
                    {
                        sawNullMx = true; // RFC 7505 null MX ("0 .") explicitly rejects all mail
                    }
                    else
                    {
                        return DomainMailStatus.Valid;
                    }
                }

                offset += rdLength;
            }

            return sawNullMx ? DomainMailStatus.ExplicitNullMx : DomainMailStatus.NoMailServer;
        }

        private static bool SkipDnsName(byte[] buffer, ref int offset)
        {
            while (offset < buffer.Length)
            {
                byte len = buffer[offset];
                if (len == 0)
                {
                    offset++;
                    return true;
                }

                if ((len & 0xC0) == 0xC0)
                {
                    if (offset + 1 >= buffer.Length)
                        return false;
                    offset += 2;
                    return true;
                }

                if ((len & 0xC0) != 0)
                    return false;

                offset += 1 + len;
            }

            return false;
        }
    }
}
