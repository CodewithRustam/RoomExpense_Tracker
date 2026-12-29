namespace Services.Management.AuthService
{
    public class CurrentUserService : ICurrentUserService
    {
        private readonly IHttpContextAccessor _httpContextAccessor;

        public CurrentUserService(IHttpContextAccessor httpContextAccessor)
        {
            _httpContextAccessor = httpContextAccessor;
        }

        public string? UserId =>
            _httpContextAccessor.HttpContext?.User?.FindFirstValue(ClaimTypes.NameIdentifier);

        public string? Email =>
            _httpContextAccessor.HttpContext?.User?.FindFirstValue(ClaimTypes.Email);

        public string? UserName =>
           _httpContextAccessor.HttpContext?.User?.FindFirstValue(ClaimTypes.Name);

        public string? DisplayName =>
            _httpContextAccessor.HttpContext?.User?.FindFirstValue("full_name")
            ?? UserName;
    }
}
