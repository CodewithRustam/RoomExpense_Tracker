using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Serilog;

namespace AppExpenseTrackerApi.Middlewares
{
    public class LogEnrichmentMiddleware
    {
        private const int MaxLoggedPayloadLength = 4096;
        private static readonly Regex RoomIdRegex = new(@"""roomId""\s*:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SensitivePasswordRegex = new(@"(""[^""]*password[^""]*""\s*:\s*"")((?:\\.|[^""\\])*)("")", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private readonly RequestDelegate _next;

        public LogEnrichmentMiddleware(RequestDelegate next)
        {
            _next = next;
        }

        public async Task InvokeAsync(HttpContext context, ICurrentUserService currentUser, IDiagnosticContext diagnosticContext)
        {
            var path = context.Request.Path;
            if (!path.StartsWithSegments("/api"))
            {
                await _next(context);
                return;
            }

            var sw = Stopwatch.StartNew();
            var userId = currentUser?.UserName;
            var pathValue = path.Value ?? string.Empty;

            string roomIdStr = context.Request.Query["roomId"].ToString();
            string requestData = HttpMethods.IsGet(context.Request.Method)
                ? context.Request.QueryString.Value ?? string.Empty
                : await ReadRequestBodyAsync(context);

            if (string.IsNullOrEmpty(roomIdStr) && !string.IsNullOrEmpty(requestData))
            {
                var match = RoomIdRegex.Match(requestData);
                if (match.Success)
                {
                    roomIdStr = match.Groups[1].Value;
                }
            }

            if (pathValue.Contains("/account/", StringComparison.OrdinalIgnoreCase))
            {
                requestData = MaskSensitiveData(requestData);
            }

            // Skip MemoryStream response buffering on GET requests to avoid large heap allocations under load
            if (HttpMethods.IsGet(context.Request.Method))
            {
                try
                {
                    await _next(context);
                }
                finally
                {
                    sw.Stop();
                    diagnosticContext.Set("UserId", userId);
                    diagnosticContext.Set("RequestUrl", pathValue);
                    diagnosticContext.Set("RequestData", Truncate(requestData));
                    diagnosticContext.Set("ResponseData", string.Empty);
                    diagnosticContext.Set("StatusCode", context.Response.StatusCode);
                    diagnosticContext.Set("TimeTakenMs", sw.Elapsed.TotalMilliseconds);
                    diagnosticContext.Set("RoomId", int.TryParse(roomIdStr, out int roomIdInt) ? roomIdInt : null);
                }
                return;
            }

            var originalBodyStream = context.Response.Body;
            using var responseBodyMemoryStream = new MemoryStream();
            context.Response.Body = responseBodyMemoryStream;

            try
            {
                await _next(context);

                responseBodyMemoryStream.Position = 0;
                string responseData = await ReadTruncatedResponseAsync(responseBodyMemoryStream);

                responseBodyMemoryStream.Position = 0;
                await responseBodyMemoryStream.CopyToAsync(originalBodyStream);

                sw.Stop();

                diagnosticContext.Set("UserId", userId);
                diagnosticContext.Set("RequestUrl", pathValue);
                diagnosticContext.Set("RequestData", Truncate(requestData));
                diagnosticContext.Set("ResponseData", responseData);
                diagnosticContext.Set("StatusCode", context.Response.StatusCode);
                diagnosticContext.Set("TimeTakenMs", sw.Elapsed.TotalMilliseconds);
                diagnosticContext.Set("RoomId", int.TryParse(roomIdStr, out int roomIdInt) ? roomIdInt : null);
            }
            catch (Exception)
            {
                sw.Stop();
                throw;
            }
            finally
            {
                context.Response.Body = originalBodyStream;
            }
        }

        private static async Task<string> ReadRequestBodyAsync(HttpContext context)
        {
            context.Request.EnableBuffering();
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);
            var body = await reader.ReadToEndAsync();
            context.Request.Body.Position = 0;
            return body;
        }

        private static async Task<string> ReadTruncatedResponseAsync(MemoryStream stream)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);
            char[] buffer = new char[MaxLoggedPayloadLength + 1];
            int charsRead = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
            bool truncated = charsRead > MaxLoggedPayloadLength;
            int length = truncated ? MaxLoggedPayloadLength : charsRead;
            return truncated
                ? string.Concat(new ReadOnlySpan<char>(buffer, 0, length), "...[truncated]")
                : new string(buffer, 0, length);
        }

        private static string MaskSensitiveData(string json)
        {
            if (string.IsNullOrEmpty(json))
                return json;

            return SensitivePasswordRegex.Replace(json, "$1*******$3");
        }

        private static string Truncate(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= MaxLoggedPayloadLength)
                return value;

            return string.Concat(value.AsSpan(0, MaxLoggedPayloadLength), "...[truncated]");
        }
    }
}
