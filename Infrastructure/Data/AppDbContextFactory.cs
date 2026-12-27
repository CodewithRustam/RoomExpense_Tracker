using System.Text.Json;
using Microsoft.EntityFrameworkCore.Design;

namespace Infrastructure.Data
{
    /// <summary>
    /// Design-time factory so EF Core tooling can resolve configuration offline without invoking startup host initialization.
    /// </summary>
    public class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext(string[] args)
        {
            string? connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                string envName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Development";
                string apiDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "AppExpenseTrackerApi"));
                if (!Directory.Exists(apiDir))
                {
                    apiDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "AppExpenseTrackerApi"));
                }

                connectionString =
                    TryReadDefaultConnection(Path.Combine(apiDir, $"appsettings.{envName}.json")) ??
                    TryReadDefaultConnection(Path.Combine(apiDir, "appsettings.json"));
            }

            connectionString ??= "Server=.;Database=RoomTrackerExpense_Design;Trusted_Connection=True;TrustServerCertificate=True";

            var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
            optionsBuilder.UseSqlServer(connectionString);
            return new AppDbContext(optionsBuilder.Options);
        }

        private static string? TryReadDefaultConnection(string filePath)
        {
            if (!File.Exists(filePath))
                return null;

            try
            {
                var json = File.ReadAllText(filePath);
                using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });

                if (doc.RootElement.TryGetProperty("ConnectionStrings", out var csObj) &&
                    csObj.TryGetProperty("DefaultConnection", out var defaultConn))
                {
                    string? val = defaultConn.GetString();
                    return string.IsNullOrWhiteSpace(val) ? null : val;
                }
            }
            catch
            {
                // Fall back cleanly if design-time file is unreadable
            }

            return null;
        }
    }
}
