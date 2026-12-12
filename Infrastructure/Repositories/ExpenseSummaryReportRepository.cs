using Domain.Entities;
using Domain.Interfaces;
using Infrastructure.Data;

namespace Infrastructure.Repositories
{
    public class ExpenseSummaryReportRepository : Repository<DailyReportLog>, IExpenseSummaryReportRepository
    {
        public ExpenseSummaryReportRepository(AppDbContext context) : base(context)
        {
        }

        public Task<List<DailyReportLog>> AddDailyReportLog(DailyReportLog dailyReportLog)
        {
            throw new NotImplementedException();
        }
    }
}
