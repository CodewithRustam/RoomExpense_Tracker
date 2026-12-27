using System.Security.Cryptography;

namespace AppExpenseTrackerApi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class ExpensesController : ApiControllerBase
    {
        private static readonly TimeSpan ExportTokenTtl = TimeSpan.FromMinutes(2);
        private readonly IRoomServices _roomServices;
        private readonly IExpenseServices _expenseServices;
        private readonly ISettlementServices _settlementServices;
        private readonly IValidator<ExpenseViewModel> _validator;
        private readonly IAppCacheStore _cacheStore;
        private readonly IRateLimitService _rateLimitService;

        public ExpensesController(
            IRoomServices roomServices,
            IExpenseServices expenseServices,
            ISettlementServices settlementServices,
            IValidator<ExpenseViewModel> validator,
            IAppCacheStore cacheStore,
            IRateLimitService rateLimitService)
        {
            _roomServices = roomServices;
            _expenseServices = expenseServices;
            _settlementServices = settlementServices;
            _validator = validator;
            _cacheStore = cacheStore;
            _rateLimitService = rateLimitService;
        }

        [HttpPost]
        public async Task<IActionResult> Add([FromBody] ExpenseViewModel expViewModel)
        {
            var validationError = await GetValidationErrorAsync(expViewModel);
            if (validationError != null)
                return BadRequest(ApiResponse.Fail(validationError));

            var response = await _expenseServices.AddExpenses(expViewModel);
            return FromResponse(response);
        }

        [HttpPut("{id:int}")]
        public async Task<IActionResult> UpdateExpense(int id, [FromBody] ExpenseViewModel expenseViewModel)
        {
            expenseViewModel.ExpenseId = id;
            var validationError = await GetValidationErrorAsync(expenseViewModel);
            if (validationError != null)
                return BadRequest(ApiResponse.Fail(validationError));

            var response = await _expenseServices.UpdateExpenses(expenseViewModel);
            return FromResponse(response);
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> DeleteExpense(int id)
        {
            var response = await _expenseServices.DeleteExpense(id);
            return FromResponse(response);
        }

        [HttpGet("/api/rooms/{roomId:int}/ledger")]
        public async Task<IActionResult> GetRoomLedger(int roomId, [FromQuery] string? month, [FromQuery] int? page = null, [FromQuery] int? pageSize = null, CancellationToken ct = default)
        {
            if (roomId <= 0 || !await _roomServices.IsValidRoomAsync(roomId))
                return BadRequest(ApiResponse.Fail("Invalid room ID or room not found."));

            bool includeRoomInfo = string.IsNullOrEmpty(month) && (!page.HasValue || page.Value <= 1);
            var response = await _expenseServices.GetRoomExpensesForApi(roomId, month, includeRoomInfo, page, pageSize, ct);
            return FromResponse(response);
        }

        [HttpGet("/api/rooms/{roomId:int}/settlements/preview")]
        public async Task<IActionResult> GetSettlementPreview(int roomId, [FromQuery] int memberId, [FromQuery] string month, CancellationToken ct = default)
        {
            var response = await _expenseServices.GetSettlementDetails(roomId, memberId, month, ct);
            return FromResponse(response);
        }

        [HttpPost("/api/rooms/{roomId:int}/settlements")]
        public async Task<IActionResult> Settle(int roomId, [FromBody] SettlementRequest settlementRequestVM)
        {
            if (settlementRequestVM == null)
                return BadRequest(ApiResponse.Fail("Invalid settlement request."));

            if (string.IsNullOrEmpty(GetCurrentUserId()))
                return Unauthorized(ApiResponse.Fail("User is not authenticated."));

            if (settlementRequestVM.SettlementAmount <= 0)
                return BadRequest(ApiResponse.Fail("Amount must be greater than zero."));

            if (!DateTime.TryParseExact(settlementRequestVM.MonthLabel + "-01", "yyyy-MM-dd", null, DateTimeStyles.None, out var settlementForMonth) &&
                !DateTimeParser.ParseMonthYear(settlementRequestVM.MonthLabel, out settlementForMonth))
                return BadRequest(ApiResponse.Fail("Invalid month format."));

            settlementRequestVM.RoomId = roomId;
            settlementRequestVM.SettlementMonth = settlementForMonth;
            var result = await _settlementServices.SettleExpenseAsync(settlementRequestVM);

            if (!result.Success)
                return BadRequest(ApiResponse.Fail(result.Message));

            return Ok(ApiResponse<string>.SuccessRes(null, result.Message));
        }

        [HttpGet("/api/rooms/{roomId:int}/settlements")]
        public async Task<IActionResult> GetSettlements(int roomId, [FromQuery] string? month = null, CancellationToken ct = default)
        {
            var response = await _settlementServices.GetRoomSettlementsAsync(roomId, month, ct);
            return FromResponse(response);
        }

        [HttpDelete("/api/settlements/{id:int}")]
        public async Task<IActionResult> DeleteSettlement(int id, CancellationToken ct = default)
        {
            var response = await _settlementServices.DeleteSettlementAsync(id, ct);
            return FromResponse(response);
        }

        [HttpGet("/api/rooms/{roomId:int}/export")]
        public async Task<IActionResult> ExportRoomReport(
            int roomId,
            [FromQuery] string? month = null,
            [FromQuery] string format = "csv",
            CancellationToken ct = default)
        {
            var response = await _expenseServices.ExportRoomReportAsync(roomId, month, format, ct);
            if (!response.Success || response.Data == null)
                return FromResponse(response);

            return File(response.Data.Content, response.Data.ContentType, response.Data.FileName);
        }

        [HttpPost("/api/rooms/{roomId:int}/export-link")]
        public async Task<IActionResult> CreateExportDownloadLink(
            int roomId,
            [FromQuery] string? month = null,
            [FromQuery] string format = "csv",
            CancellationToken ct = default)
        {
            var userId = GetCurrentUserId();
            if (string.IsNullOrEmpty(userId))
                return Unauthorized(ApiResponse.Fail("User is not authenticated."));

            if (_rateLimitService.IsRateLimited($"RateLimit_ExportLink_User_{userId}", 10, TimeSpan.FromMinutes(1)))
            {
                return StatusCode(
                    StatusCodes.Status429TooManyRequests,
                    ApiResponse.Fail("Too many export requests. Please wait a minute."));
            }

            var response = await _expenseServices.ExportRoomReportAsync(roomId, month, format, ct);
            if (!response.Success || response.Data == null)
                return FromResponse(response);

            string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');

            _cacheStore.Set($"ExportToken_{token}", response.Data, ExportTokenTtl);

            return Ok(ApiResponse<object>.SuccessRes(new
            {
                token,
                path = $"exports/{token}",
                fileName = response.Data.FileName
            }, "Export download link ready."));
        }

        [AllowAnonymous]
        [HttpGet("/api/exports/{token}")]
        public IActionResult DownloadByExportToken(string token)
        {
            string clientIp = GetClientIpAddress();
            if (_rateLimitService.IsRateLimited($"RateLimit_ExportDownload_IP_{clientIp}", 30, TimeSpan.FromMinutes(1)))
            {
                return StatusCode(
                    StatusCodes.Status429TooManyRequests,
                    ApiResponse.Fail("Too many download attempts. Please wait a minute."));
            }

            if (string.IsNullOrWhiteSpace(token) || token.Length > 128)
                return NotFound(ApiResponse.Fail("Invalid or expired download link."));

            if (!_cacheStore.TryGetValue<ExportFileResult>($"ExportToken_{token}", out var fileResult) || fileResult == null)
                return NotFound(ApiResponse.Fail("Download link has expired. Please export again."));

            Response.Headers["Cache-Control"] = "no-store, no-cache";
            Response.Headers["X-Robots-Tag"] = "noindex";

            return File(fileResult.Content, fileResult.ContentType, fileResult.FileName);
        }

        private async Task<string?> GetValidationErrorAsync(ExpenseViewModel model)
        {
            var validationResult = await _validator.ValidateAsync(model);
            if (!validationResult.IsValid)
            {
                return validationResult.Errors.FirstOrDefault()?.ErrorMessage ?? "Validation failed.";
            }
            return null;
        }
    }
}
