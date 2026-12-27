namespace AppExpenseTrackerApi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class ExpensesController : ApiControllerBase
    {
        private readonly IRoomServices _roomServices;
        private readonly IExpenseServices _expenseServices;
        private readonly ISettlementServices _settlementServices;
        private readonly IValidator<ExpenseViewModel> _validator;

        public ExpensesController(
            IRoomServices roomServices,
            IExpenseServices expenseServices,
            ISettlementServices settlementServices,
            IValidator<ExpenseViewModel> validator)
        {
            _roomServices = roomServices;
            _expenseServices = expenseServices;
            _settlementServices = settlementServices;
            _validator = validator;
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
