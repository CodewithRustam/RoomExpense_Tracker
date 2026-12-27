using ExpenseTrakcerHepler;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Infrastructure.Data
{
    /// <summary>
    /// Singleton-safe EF Core SaveChanges interceptor that stamps IST audit timestamps and user IDs
    /// without preventing DbContext pooling.
    /// </summary>
    public sealed class AuditingSaveChangesInterceptor : SaveChangesInterceptor
    {
        private readonly ICurrentUserService _currentUserService;

        public AuditingSaveChangesInterceptor(ICurrentUserService currentUserService)
        {
            _currentUserService = currentUserService;
        }

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            ApplyAuditInformation(eventData.Context);
            return base.SavingChanges(eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            ApplyAuditInformation(eventData.Context);
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        private void ApplyAuditInformation(DbContext? context)
        {
            if (context == null)
                return;

            var currentUserId = _currentUserService.UserId;
            var now = DateTimeProvider.NowIST;

            foreach (var entry in context.ChangeTracker.Entries<IAuditableEntity>())
            {
                if (entry.State == EntityState.Added)
                {
                    if (entry.Entity.CreatedDate == default)
                    {
                        entry.Entity.CreatedDate = now;
                    }
                    if (string.IsNullOrEmpty(entry.Entity.CreatedByUserId) && !string.IsNullOrEmpty(currentUserId))
                    {
                        entry.Entity.CreatedByUserId = currentUserId;
                    }
                }
                else if (entry.State == EntityState.Modified)
                {
                    entry.Entity.UpdatedDate = now;
                    if (!string.IsNullOrEmpty(currentUserId))
                    {
                        entry.Entity.UpdatedByUserId = currentUserId;
                    }
                }
            }
        }
    }
}
