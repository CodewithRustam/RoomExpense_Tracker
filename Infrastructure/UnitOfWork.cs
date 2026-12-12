using System.Collections.Concurrent;
using System.Reflection;
using Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure
{
    public class UnitOfWork : IUnitOfWork
    {
        private static readonly ConcurrentDictionary<Type, Type?> CustomRepositoryTypes = new();
        private readonly AppDbContext _context;
        private readonly IServiceProvider _serviceProvider;
        private readonly Dictionary<Type, object> _repositories = new();
        private IDbContextTransaction? _currentTransaction;

        public UnitOfWork(AppDbContext context, IServiceProvider serviceProvider)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        }

        public IRepository<TEntity> Repository<TEntity>() where TEntity : class
        {
            var entityType = typeof(TEntity);

            if (!_repositories.TryGetValue(entityType, out var repositoryInstance))
            {
                var customRepoType = CustomRepositoryTypes.GetOrAdd(entityType, static t =>
                    Assembly.GetExecutingAssembly()
                        .GetTypes()
                        .FirstOrDefault(candidate => typeof(IRepository<>).MakeGenericType(t).IsAssignableFrom(candidate)
                                                     && !candidate.IsInterface
                                                     && !candidate.IsAbstract));

                if (customRepoType != null)
                {
                    repositoryInstance = ActivatorUtilities.CreateInstance(_serviceProvider, customRepoType, _context);
                }
                else
                {
                    var genericRepoType = typeof(Repository<>).MakeGenericType(entityType);
                    repositoryInstance = ActivatorUtilities.CreateInstance(_serviceProvider, genericRepoType, _context);
                }

                _repositories[entityType] = repositoryInstance;
            }

            return (IRepository<TEntity>)repositoryInstance;
        }

        public async Task BeginTransactionAsync()
        {
            _currentTransaction ??= await _context.Database.BeginTransactionAsync();
        }

        public async Task CommitTransactionAsync()
        {
            if (_currentTransaction != null)
            {
                await _currentTransaction.CommitAsync();
                await _currentTransaction.DisposeAsync();
                _currentTransaction = null;
            }
        }

        public async Task RollbackTransactionAsync()
        {
            if (_currentTransaction != null)
            {
                await _currentTransaction.RollbackAsync();
                await _currentTransaction.DisposeAsync();
                _currentTransaction = null;
            }
        }

        public async Task<int> SaveAsync() => await _context.SaveChangesAsync();

        public void Dispose()
        {
            _currentTransaction?.Dispose();
            _context.Dispose();
        }
    }
}
