namespace AppExpenseTrackerApi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class HistoryController : ApiControllerBase
    {
        private readonly IExpenseServices _expenseServices;

        public HistoryController(IExpenseServices expenseServices)
        {
            _expenseServices = expenseServices;
        }

        [HttpGet("months")]
        public async Task<IActionResult> GetMonths(CancellationToken ct = default)
        {
            var months = await _expenseServices.GetExpenseMonthsByUserId(ct);
            return Ok(ApiResponse<IReadOnlyList<string>>.SuccessRes(months, "Months retrieved successfully."));
        }

        [HttpGet("expenses")]
        public async Task<IActionResult> GetExpenses([FromQuery] string month, CancellationToken ct = default)
        {
            var response = await _expenseServices.GetUserExpensesForApi(month, ct);
            return FromResponse(response);
        }
    }
}
