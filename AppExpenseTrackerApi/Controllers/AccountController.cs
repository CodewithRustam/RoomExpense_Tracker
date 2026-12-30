namespace AppExpenseTrackerApi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AccountController : ApiControllerBase
    {
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IEmailSender _emailSender;
        private readonly IPasswordResetLinkService _passwordResetLinkService;
        private readonly IConfiguration _configuration;
        private readonly ITokenService _tokenService;
        private readonly IRateLimitService _rateLimitService;
        private readonly IRoomServices _roomServices;
        private readonly IEmailTemplateService _emailTemplateService;
        private readonly IAccountService _accountService;
        private readonly IEmailValidationService _emailValidationService;

        public AccountController(
            SignInManager<ApplicationUser> signInManager,
            UserManager<ApplicationUser> userManager,
            IEmailSender emailSender,
            IPasswordResetLinkService passwordResetLinkService,
            IConfiguration configuration,
            ITokenService tokenService,
            IRateLimitService rateLimitService,
            IRoomServices roomServices,
            IEmailTemplateService emailTemplateService,
            IAccountService accountService,
            IEmailValidationService emailValidationService)
        {
            _signInManager = signInManager;
            _userManager = userManager;
            _emailSender = emailSender;
            _passwordResetLinkService = passwordResetLinkService;
            _configuration = configuration;
            _tokenService = tokenService;
            _rateLimitService = rateLimitService;
            _roomServices = roomServices;
            _emailTemplateService = emailTemplateService;
            _accountService = accountService;
            _emailValidationService = emailValidationService;
        }

        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] LoginViewModel model, CancellationToken ct = default)
        {
            if (!ModelState.IsValid)
                return BadRequest(ApiResponse.Fail("Invalid request data."));

            string clientIp = GetClientIpAddress();
            string ipRateLimitKey = $"RateLimit_Login_IP_{clientIp}";

            // IP Rate Limit: 10 attempts per minute
            if (_rateLimitService.IsRateLimited(ipRateLimitKey, 10, TimeSpan.FromMinutes(1)))
            {
                return StatusCode(StatusCodes.Status429TooManyRequests, ApiResponse.Fail("Too many login attempts from your connection. Please wait 1 minute before trying again."));
            }

            // User-based Rate Limit: 5 failed attempts per minute
            var identifier = model.UserName?.Trim().ToLowerInvariant() ?? string.Empty;
            string userRateLimitKey = $"RateLimit_Login_User_{identifier}";

            if (!string.IsNullOrEmpty(identifier) && _rateLimitService.IsRateLimited(userRateLimitKey, 5, TimeSpan.FromMinutes(1)))
            {
                return StatusCode(StatusCodes.Status429TooManyRequests, ApiResponse.Fail("Too many failed attempts for this account. Please wait 1 minute before trying again."));
            }

            var user = await _userManager.FindByNameAsync(model.UserName!) ?? await _userManager.FindByEmailAsync(model.UserName!);

            if (user == null || await _userManager.IsLockedOutAsync(user) || !await _userManager.CheckPasswordAsync(user, model.Password!))
                return Unauthorized(ApiResponse.Fail("Invalid login attempt."));

            // On successful login, clear the user rate limit counter
            if (!string.IsNullOrEmpty(identifier))
            {
                _rateLimitService.Reset(userRateLimitKey);
            }

            string? deviceFingerprint = Request.Headers["X-Device-Fingerprint"].FirstOrDefault();
            var authPayload = await _accountService.IssueAuthTokensAsync(user, deviceFingerprint, "Login successful", ct);
            return Ok(authPayload);
        }

        [HttpPost("register")]
        public async Task<IActionResult> Register([FromBody] RegisterViewModel model)
        {
            if (!ModelState.IsValid)
                return BadRequest(ApiResponse<List<string>>.Fail(GetModelStateErrors(), "Validation failed."));

            string clientIp = GetClientIpAddress();
            string ipRateLimitKey = $"RateLimit_Register_IP_{clientIp}";

            // IP Rate Limit: Max 3 registration attempts per 5 minutes per IP
            if (_rateLimitService.IsRateLimited(ipRateLimitKey, 3, TimeSpan.FromMinutes(5)))
            {
                return StatusCode(StatusCodes.Status429TooManyRequests, ApiResponse.Fail("Too many registration attempts from this connection. Please try again in 5 minutes."));
            }

            var emailValidation = await _emailValidationService.ValidateEmailAsync(model.Email);
            if (!emailValidation.IsValid)
                return BadRequest(ApiResponse.Fail(emailValidation.ErrorMessage ?? "Please enter a valid email address."));

            var existingUser = await _userManager.FindByEmailAsync(emailValidation.NormalizedEmail);
            if (existingUser != null)
                return Conflict(ApiResponse.Fail("Email is already registered."));

            string firstName = string.IsNullOrWhiteSpace(model.FirstName)
                ? model.UserName!.Trim()
                : model.FirstName.Trim();
            string? lastName = string.IsNullOrWhiteSpace(model.LastName) ? null : model.LastName.Trim();

            var user = new ApplicationUser
            {
                UserName = model.UserName!.Trim(),
                FirstName = firstName,
                LastName = lastName,
                Email = emailValidation.NormalizedEmail
            };

            var result = await _userManager.CreateAsync(user, model.Password!);

            if (result.Succeeded)
            {
                // Auto-link any pending room memberships created for this email
                await _roomServices.ClaimPendingInvitationsAsync(user.Email!, user.Id);

                // Note: If you are strictly using JWTs, SignInManager is cookie-based and may be unnecessary here.
                await _signInManager.SignInAsync(user, isPersistent: false);
                return Ok(ApiResponse.SuccessRes("Registration successful."));
            }

            var identityErrors = result.Errors.Select(e => e.Description).ToList();
            return BadRequest(ApiResponse<List<string>>.Fail(identityErrors, "User registration failed."));
        }

        [HttpPost("forgot-password")]
        public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordViewModel model)
        {
            if (!ModelState.IsValid)
                return BadRequest(ApiResponse<List<string>>.Fail(GetModelStateErrors(), "Validation failed."));

            try
            {
                // 1. IP-based Rate Limit: Protect server & database against spam/DDoS from fake emails
                string clientIp = GetClientIpAddress();
                string ipRateLimitKey = $"RateLimit_ForgotPassword_IP_{clientIp}";

                if (_rateLimitService.IsRateLimited(ipRateLimitKey, 5, TimeSpan.FromMinutes(1)))
                {
                    return StatusCode(StatusCodes.Status429TooManyRequests, ApiResponse.Fail("Too many requests from your connection. Please wait 1 minute."));
                }

                const string genericSuccessMessage = "If an account with that email exists, a password reset link has been sent.";

                // 2. Database User Lookup: return generic response even when user does not exist to prevent account enumeration
                var emailNormalized = model.Email!.Trim().ToLowerInvariant();
                var user = await _userManager.FindByEmailAsync(emailNormalized);

                if (user == null || string.IsNullOrEmpty(user.Email))
                    return Ok(ApiResponse.SuccessRes(genericSuccessMessage));

                // 3. Per-Email Rate Limit: suppress duplicate emails silently without disclosing account existence
                string emailRateLimitKey = $"RateLimit_ForgotPassword_Email_{emailNormalized}";
                if (_rateLimitService.IsRateLimited(emailRateLimitKey, 1, TimeSpan.FromMinutes(1)))
                {
                    return Ok(ApiResponse.SuccessRes(genericSuccessMessage));
                }

                string shortCode = await _passwordResetLinkService.AddPasswordResetLink(user.Email);
                if (string.IsNullOrEmpty(shortCode))
                    return Ok(ApiResponse.SuccessRes(genericSuccessMessage));

                var baseUrl = _configuration["FrontendSettings:BaseUrl"] ?? "https://splitx-exp.netlify.app";
                string resetUrl = $"{baseUrl}/reset/reset-password?code={shortCode}";

                string memberName = string.IsNullOrEmpty(user.DisplayName) ? "User" : user.DisplayName;
                string body = await _emailTemplateService.GetPasswordResetEmailAsync(resetUrl, memberName);

                await _emailSender.SendEmailAsync(user.Email, "Reset Your Password", body);

                return Ok(ApiResponse.SuccessRes(genericSuccessMessage));
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Error in ForgotPassword for email {Email}", model?.Email);
                return BadRequest(ApiResponse.Fail("Failed to process password reset request. Please try again later."));
            }
        }

        [HttpPost("reset-password")]
        public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordVM model)
        {
            if (!ModelState.IsValid)
            {
                var validationErrors = GetModelStateErrors();
                return BadRequest(ApiResponse<List<string>>.Fail(validationErrors, string.Join(", ", validationErrors)));
            }

            string clientIp = GetClientIpAddress();
            string ipRateLimitKey = $"RateLimit_ResetPassword_IP_{clientIp}";

            // IP Rate Limit: Max 5 reset attempts per 5 minutes per IP
            if (_rateLimitService.IsRateLimited(ipRateLimitKey, 5, TimeSpan.FromMinutes(5)))
            {
                return StatusCode(StatusCodes.Status429TooManyRequests, ApiResponse.Fail("Too many password reset attempts from this connection. Please wait 5 minutes before trying again."));
            }

            var resetLink = await _passwordResetLinkService.GetPasswordResetDetailsByShortCode(model.Code!);

            if (resetLink == null)
                return BadRequest(ApiResponse.Fail("Invalid password reset link."));

            if (resetLink.Expiry < DateTimeProvider.NowIST)
                return BadRequest(ApiResponse.Fail("Password link is Expired."));

            var user = await _userManager.FindByEmailAsync(resetLink.Email!);
            if (user == null)
                return BadRequest(ApiResponse.Fail("Invalid user."));

            var result = await _userManager.ResetPasswordAsync(user, resetLink.Token!, model.Password!);

            if (result.Succeeded)
            {
                await _passwordResetLinkService.DeletePasswordResetLink(resetLink);
                return Ok(ApiResponse.SuccessRes("Password reset successful"));
            }

            var errors = result.Errors.Select(e => e.Description).ToList();
            return BadRequest(ApiResponse<List<string>>.Fail(errors, string.Join(", ", errors)));
        }

        [HttpPost("reset-token/verify")]
        public async Task<IActionResult> VerifyResetPasswordLink([FromBody] VerifyEmailLinkVM verifyEmailLink)
        {
            if (!ModelState.IsValid)
                return BadRequest(ApiResponse.Fail("Invalid request data."));

            string clientIp = GetClientIpAddress();
            string ipRateLimitKey = $"RateLimit_VerifyResetLink_IP_{clientIp}";

            // IP Rate Limit: Max 10 verification attempts per 1 minute
            if (_rateLimitService.IsRateLimited(ipRateLimitKey, 10, TimeSpan.FromMinutes(1)))
            {
                return StatusCode(StatusCodes.Status429TooManyRequests, ApiResponse.Fail("Too many verification attempts from this connection. Please wait 1 minute."));
            }

            var resetLink = await _passwordResetLinkService.GetPasswordResetDetailsByShortCode(verifyEmailLink.Code!);

            if (resetLink == null)
                return BadRequest(ApiResponse.Fail("Invalid password reset link."));

            if (resetLink.Expiry < DateTimeProvider.NowIST)
                return BadRequest(ApiResponse.Fail("Password link is Expired."));

            return Ok(ApiResponse.SuccessRes("Token is valid"));
        }

        [Authorize]
        [HttpGet("me")]
        public async Task<IActionResult> GetMe(CancellationToken ct = default)
        {
            var userId = GetCurrentUserId();
            if (string.IsNullOrEmpty(userId))
                return Unauthorized(ApiResponse.Fail("User is not authenticated."));

            var response = await _accountService.GetProfileAsync(userId, ct);
            return FromNotFoundOrBadRequest(response);
        }

        [Authorize]
        [HttpGet("summary")]
        public async Task<IActionResult> GetAccountSummary(CancellationToken ct = default)
        {
            var userId = GetCurrentUserId();
            if (string.IsNullOrEmpty(userId))
                return Unauthorized(ApiResponse.Fail("User is not authenticated."));

            var response = await _accountService.GetAccountSummaryAsync(userId, ct);
            return FromNotFoundOrBadRequest(response);
        }

        [Authorize]
        [HttpPut("profile")]
        public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest request, CancellationToken ct = default)
        {
            if (!ModelState.IsValid)
                return BadRequest(ApiResponse<List<string>>.Fail(GetModelStateErrors(), "Validation failed."));

            var userId = GetCurrentUserId();
            if (string.IsNullOrEmpty(userId))
                return Unauthorized(ApiResponse.Fail("User is not authenticated."));

            string? deviceFingerprint = Request.Headers["X-Device-Fingerprint"].FirstOrDefault();
            var response = await _accountService.UpdateProfileAsync(userId, request, deviceFingerprint, ct);
            return FromResponse(response);
        }

        [Authorize]
        [HttpPost("change-password")]
        public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken ct = default)
        {
            if (!ModelState.IsValid)
                return BadRequest(ApiResponse<List<string>>.Fail(GetModelStateErrors(), "Validation failed."));

            var userId = GetCurrentUserId();
            if (string.IsNullOrEmpty(userId))
                return Unauthorized(ApiResponse.Fail("User is not authenticated."));

            var response = await _accountService.ChangePasswordAsync(userId, request, ct);
            return FromResponse(response);
        }

        [Authorize]
        [HttpDelete]
        public async Task<IActionResult> DeleteAccount([FromBody] DeleteAccountRequest? request = null, CancellationToken ct = default)
        {
            var userId = GetCurrentUserId();
            if (string.IsNullOrEmpty(userId))
                return Unauthorized(ApiResponse.Fail("User is not authenticated."));

            var response = await _accountService.DeleteAccountAsync(userId, request, ct);
            return FromResponse(response);
        }

        [AllowAnonymous]
        [HttpPost("refresh-token")]
        public async Task<IActionResult> RefreshToken([FromBody] RefreshTokenRequest request, CancellationToken ct = default)
        {
            if (!ModelState.IsValid)
                return BadRequest(ApiResponse.Fail("Invalid refresh token request."));

            string clientIp = GetClientIpAddress();
            if (_rateLimitService.IsRateLimited($"RateLimit_RefreshToken_IP_{clientIp}", 20, TimeSpan.FromMinutes(1)))
            {
                return StatusCode(StatusCodes.Status429TooManyRequests, ApiResponse.Fail("Too many token refresh attempts. Please slow down."));
            }

            string? deviceFingerprint = Request.Headers["X-Device-Fingerprint"].FirstOrDefault();
            var response = await _accountService.RefreshTokenAsync(request.RefreshToken, deviceFingerprint, ct);

            if (!response.Success)
                return Unauthorized(ApiResponse.Fail(response.Message));

            return Ok(response.Data);
        }

        [Authorize]
        [HttpPost("support-feedback")]
        public async Task<IActionResult> SubmitSupportFeedback([FromBody] SupportFeedbackRequest request)
        {
            if (!ModelState.IsValid)
                return BadRequest(ApiResponse<List<string>>.Fail(GetModelStateErrors(), "Validation failed."));

            var userId = GetCurrentUserId();
            if (string.IsNullOrEmpty(userId))
                return Unauthorized(ApiResponse.Fail("User is not authenticated."));

            if (_rateLimitService.IsRateLimited($"RateLimit_SupportFeedback_User_{userId}", 5, TimeSpan.FromMinutes(5)))
            {
                return StatusCode(
                    StatusCodes.Status429TooManyRequests,
                    ApiResponse.Fail("Too many feedback submissions. Please try again in a few minutes."));
            }

            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
                return Unauthorized(ApiResponse.Fail("User not found."));

            string supportEmail = _configuration["SmtpSettings:SupportEmail"]
                ?? _configuration["SmtpSettings:FromEmail"]
                ?? string.Empty;

            if (string.IsNullOrWhiteSpace(supportEmail))
                return BadRequest(ApiResponse.Fail("Support contact email is not configured."));

            string safeCategory = System.Net.WebUtility.HtmlEncode(request.Category.Trim().ToUpperInvariant());
            string safeMessage = System.Net.WebUtility.HtmlEncode(request.Message.Trim()).Replace("\n", "<br/>");
            string safeName = System.Net.WebUtility.HtmlEncode(user.DisplayName);
            string safeEmail = System.Net.WebUtility.HtmlEncode(user.Email ?? "N/A");
            string safeVersion = System.Net.WebUtility.HtmlEncode(request.AppVersion ?? "unknown");

            string subject = $"[SplitX App Feedback] {safeCategory} - {user.DisplayName}";
            string htmlBody = $@"
                <h3>SplitX Support Feedback</h3>
                <p><strong>Category:</strong> {safeCategory}</p>
                <p><strong>User:</strong> {safeName} ({safeEmail})</p>
                <p><strong>App Version:</strong> {safeVersion}</p>
                <p><strong>Submitted (IST):</strong> {DateTimeProvider.NowIST:yyyy-MM-dd HH:mm}</p>
                <hr/>
                <p>{safeMessage}</p>";

            await _emailSender.SendEmailAsync(supportEmail, subject, htmlBody);
            return Ok(ApiResponse.SuccessRes("Thank you! Your feedback has been sent to support."));
        }

        #region Helpers

        private List<string> GetModelStateErrors()
        {
            return ModelState.Values
                .SelectMany(v => v.Errors)
                .Select(e => e.ErrorMessage)
                .ToList();
        }

        #endregion
    }
}