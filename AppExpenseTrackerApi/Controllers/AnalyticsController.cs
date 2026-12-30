namespace AppExpenseTrackerApi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class AnalyticsController : ApiControllerBase
    {
        private readonly IExpenseServices _expenseServices;

        public AnalyticsController(IExpenseServices expenseServices)
        {
            _expenseServices = expenseServices;
        }

        [HttpGet("portfolio")]
        public async Task<IActionResult> GetPortfolio(CancellationToken ct = default)
        {
            var response = await _expenseServices.GetPortfolioOverviewAsync(ct);
            return FromResponse(response);
        }

        [HttpGet("dashboard")]
        public async Task<IActionResult> GetDashboard([FromQuery] int roomId, [FromQuery] string range = "6m", [FromQuery] bool summaryOnly = false, CancellationToken ct = default)
        {
            var response = await _expenseServices.GetDashboardAnalyticsAsync(roomId, range, summaryOnly, ct);
            return FromResponse(response);
        }

        [HttpGet("monthly")]
        public async Task<IActionResult> GetMonthly([FromQuery] int roomId, [FromQuery] string? month = null, CancellationToken ct = default)
        {
            var response = await _expenseServices.GetMonthlyExpensesTrend(roomId, month, ct);
            return FromResponse(response);
        }
    }
}
