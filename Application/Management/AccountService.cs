namespace Services.Management
{
    public class AccountService : IAccountService
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IMemberRepository _memberRepo;
        private readonly IRefreshTokenRepository _refreshTokenRepo;
        private readonly IUserDeviceRepository _userDeviceRepo;
        private readonly IExpenseRepository _expenseRepo;
        private readonly IRoomCacheService _roomCacheService;
        private readonly IExpenseCacheService _expenseCacheService;
        private readonly ITokenService _tokenService;
        private readonly IUnitOfWork _uow;

        public AccountService(
            UserManager<ApplicationUser> userManager,
            IMemberRepository memberRepo,
            IRefreshTokenRepository refreshTokenRepo,
            IUserDeviceRepository userDeviceRepo,
            IExpenseRepository expenseRepo,
            IRoomCacheService roomCacheService,
            IExpenseCacheService expenseCacheService,
            ITokenService tokenService,
            IUnitOfWork uow)
        {
            _userManager = userManager;
            _memberRepo = memberRepo;
            _refreshTokenRepo = refreshTokenRepo;
            _userDeviceRepo = userDeviceRepo;
            _expenseRepo = expenseRepo;
            _roomCacheService = roomCacheService;
            _expenseCacheService = expenseCacheService;
            _tokenService = tokenService;
            _uow = uow;
        }

        public async Task<AuthTokenResponse> IssueAuthTokensAsync(
            ApplicationUser user,
            string? deviceFingerprint,
            string successMessage,
            CancellationToken ct = default)
        {
            string rawRefreshToken = _tokenService.GenerateRefreshToken();
            DateTime expiresAt = DateTime.UtcNow.AddDays(30);

            await _refreshTokenRepo.AddAsync(new UserRefreshToken
            {
                UserId = user.Id,
                TokenHash = _tokenService.HashRefreshToken(rawRefreshToken),
                DeviceFingerprintHash = _tokenService.ComputeFingerprintHash(deviceFingerprint),
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = expiresAt
            });
            await _uow.SaveAsync();

            return BuildAuthTokenResponse(user, deviceFingerprint, rawRefreshToken, expiresAt, successMessage);
        }

        public async Task<ApiResponse<AuthTokenResponse>> RefreshTokenAsync(
            string refreshToken,
            string? deviceFingerprint,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(refreshToken))
                return ApiResponse<AuthTokenResponse>.Fail(null, "Refresh token is required.");

            string tokenHash = _tokenService.HashRefreshToken(refreshToken.Trim());
            var existing = await _refreshTokenRepo.GetTrackedActiveByHashAsync(tokenHash, ct);

            if (existing == null || existing.ExpiresAt <= DateTime.UtcNow)
                return ApiResponse<AuthTokenResponse>.Fail(null, "Invalid or expired refresh token.");

            if (existing.User == null || await _userManager.IsLockedOutAsync(existing.User))
                return ApiResponse<AuthTokenResponse>.Fail(null, "Account is unavailable.");

            if (!string.IsNullOrEmpty(existing.DeviceFingerprintHash) &&
                !_tokenService.ValidateDeviceFingerprint(existing.DeviceFingerprintHash, deviceFingerprint))
            {
                existing.RevokedAt = DateTime.UtcNow;
                await _uow.SaveAsync();
                return ApiResponse<AuthTokenResponse>.Fail(null, "Unauthorized device fingerprint for refresh token.");
            }

            string rawNextRefresh = _tokenService.GenerateRefreshToken();
            DateTime expiresAt = DateTime.UtcNow.AddDays(30);

            existing.RevokedAt = DateTime.UtcNow;
            await _refreshTokenRepo.AddAsync(new UserRefreshToken
            {
                UserId = existing.UserId,
                TokenHash = _tokenService.HashRefreshToken(rawNextRefresh),
                DeviceFingerprintHash = !string.IsNullOrWhiteSpace(deviceFingerprint)
                    ? _tokenService.ComputeFingerprintHash(deviceFingerprint)
                    : existing.DeviceFingerprintHash,
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = expiresAt
            });
            await _uow.SaveAsync();

            var payload = BuildAuthTokenResponse(
                existing.User,
                deviceFingerprint,
                rawNextRefresh,
                expiresAt,
                "Token refreshed successfully.");

            return ApiResponse<AuthTokenResponse>.SuccessRes(payload, "Token refreshed successfully.");
        }

        public async Task<ApiResponse<UserProfileResponse>> GetProfileAsync(string userId, CancellationToken ct = default)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null || await _userManager.IsLockedOutAsync(user))
                return ApiResponse<UserProfileResponse>.Fail(null, "User not found.");

            bool hasDevice = await _userDeviceRepo.HasDeviceForUserAsync(userId, ct) || !string.IsNullOrWhiteSpace(user.DeviceToken);
            return ApiResponse<UserProfileResponse>.SuccessRes(MapProfile(user, hasDevice), "Profile retrieved successfully.");
        }

        public async Task<ApiResponse<UpdateProfileResponse>> UpdateProfileAsync(
            string userId,
            UpdateProfileRequest request,
            string? deviceFingerprint,
            CancellationToken ct = default)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null || await _userManager.IsLockedOutAsync(user))
                return ApiResponse<UpdateProfileResponse>.Fail(null, "User not found.");

            string? requestedFirst = !string.IsNullOrWhiteSpace(request.FirstName)
                ? request.FirstName.Trim()
                : request.UserName?.Trim();
            if (string.IsNullOrWhiteSpace(requestedFirst))
                return ApiResponse<UpdateProfileResponse>.Fail(null, "First name is required.");

            string? requestedLast = string.IsNullOrWhiteSpace(request.LastName) ? null : request.LastName.Trim();
            if (requestedFirst.Length > 50 || (requestedLast?.Length ?? 0) > 50)
                return ApiResponse<UpdateProfileResponse>.Fail(null, "First and last name cannot exceed 50 characters.");

            bool nameChanged =
                !string.Equals(user.FirstName ?? string.Empty, requestedFirst, StringComparison.Ordinal) ||
                !string.Equals(user.LastName ?? string.Empty, requestedLast ?? string.Empty, StringComparison.Ordinal);
            string? normalizedPhone = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim();
            bool phoneChanged = !string.Equals(user.PhoneNumber, normalizedPhone, StringComparison.Ordinal);

            bool hasDeviceNoChange = await _userDeviceRepo.HasDeviceForUserAsync(userId, ct) || !string.IsNullOrWhiteSpace(user.DeviceToken);
            if (!nameChanged && !phoneChanged)
            {
                return ApiResponse<UpdateProfileResponse>.SuccessRes(
                    new UpdateProfileResponse
                    {
                        Profile = MapProfile(user, hasDeviceNoChange)
                    },
                    "No changes detected.");
            }

            // Leave user.UserName strictly for login; update FirstName/LastName for display everywhere
            user.FirstName = requestedFirst;
            user.LastName = requestedLast;
            user.PhoneNumber = normalizedPhone;
            user.UpdatedDate = DateTimeProvider.NowIST;
            user.UpdatedBy = userId;

            var identityResult = await _userManager.UpdateAsync(user);
            if (!identityResult.Succeeded)
            {
                string err = string.Join(", ", identityResult.Errors.Select(e => e.Description));
                return ApiResponse<UpdateProfileResponse>.Fail(null, err);
            }

            if (nameChanged)
            {
                string updatedDisplayName = user.DisplayName;
                var memberships = await _memberRepo.GetTrackedMembersByUserIdAsync(userId, ct);
                var touchedRoomIds = new HashSet<int>();

                foreach (var member in memberships.Where(m => !m.IsDeleted))
                {
                    member.Name = updatedDisplayName;
                    member.UpdatedDate = DateTimeProvider.NowIST;
                    member.UpdatedByUserId = userId;
                    touchedRoomIds.Add(member.RoomId);
                }

                if (memberships.Count > 0)
                {
                    await _uow.SaveAsync();
                    var affectedUserIds = new HashSet<string?> { userId };

                    foreach (int roomId in touchedRoomIds)
                    {
                        var roomUsers = await _memberRepo.GetActiveMemberApplicationUserIdsAsync(roomId);
                        foreach (var uid in roomUsers) affectedUserIds.Add(uid);
                        var months = (await _expenseRepo.GetDistinctExpenseMonthsAsync(roomId))
                            .Append(DateTimeProvider.NowIST);
                        _expenseCacheService.ClearCachesOnRoomDeleted(roomId, affectedUserIds, months);
                    }

                    _roomCacheService.ClearRoomsCache(affectedUserIds);
                }
            }

            string? clientToken = null;
            bool isEncrypted = false;
            if (nameChanged)
            {
                string rawJwt = _tokenService.GenerateJwtToken(user, deviceFingerprint);
                isEncrypted = !string.IsNullOrWhiteSpace(deviceFingerprint);
                clientToken = isEncrypted ? _tokenService.EncryptTokenForClient(rawJwt, deviceFingerprint!) : rawJwt;
            }

            return ApiResponse<UpdateProfileResponse>.SuccessRes(
                new UpdateProfileResponse
                {
                    Profile = MapProfile(user, hasDeviceNoChange),
                    Token = clientToken,
                    Encrypted = isEncrypted
                },
                "Profile updated successfully.");
        }

        public async Task<ApiResponse> ChangePasswordAsync(
            string userId,
            ChangePasswordRequest request,
            CancellationToken ct = default)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null || await _userManager.IsLockedOutAsync(user))
                return ApiResponse.Fail("User not found.");

            var result = await _userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
            if (!result.Succeeded)
                return ApiResponse.Fail(string.Join(", ", result.Errors.Select(e => e.Description)));

            await _refreshTokenRepo.RevokeAllActiveForUserAsync(userId, DateTime.UtcNow, ct);
            await _userDeviceRepo.RemoveDeviceTokenAsync(userId, null, ct);
            return ApiResponse.SuccessRes("Password changed successfully.");
        }

        public async Task<ApiResponse> DeleteAccountAsync(
            string userId,
            DeleteAccountRequest? request,
            CancellationToken ct = default)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
                return ApiResponse.Fail("User not found.");

            if (!string.IsNullOrWhiteSpace(request?.Password) && await _userManager.HasPasswordAsync(user))
            {
                bool passwordValid = await _userManager.CheckPasswordAsync(user, request.Password);
                if (!passwordValid)
                    return ApiResponse.Fail("Incorrect password.");
            }

            var memberships = await _memberRepo.GetTrackedMembersByUserIdAsync(userId, ct);
            var touchedRooms = new HashSet<int>();

            foreach (var member in memberships.Where(m => !m.IsDeleted))
            {
                bool hasFinancialRecords = await _memberRepo.HasFinancialRecordsAsync(member.RoomId, member.MemberId);
                if (hasFinancialRecords)
                {
                    member.LeftDate = DateTimeProvider.NowIST;
                }
                else
                {
                    member.IsDeleted = true;
                    member.LeftDate = DateTimeProvider.NowIST;
                }

                member.UpdatedDate = DateTimeProvider.NowIST;
                member.UpdatedByUserId = userId;
                touchedRooms.Add(member.RoomId);
            }

            await _refreshTokenRepo.RevokeAllActiveForUserAsync(userId, DateTime.UtcNow, ct);
            await _userDeviceRepo.RemoveDeviceTokenAsync(userId, null, ct);

            // Anonymize and lock account instead of hard-deleting AspNetUsers (avoids cascade-deleting shared Rooms)
            string anonSuffix = Guid.NewGuid().ToString("N")[..12];
            user.UserName = $"deleted_{anonSuffix}";
            user.FirstName = "Deleted";
            user.LastName = "User";
            user.Email = $"deleted_{user.Id}@deleted.local";
            user.EmailConfirmed = false;
            user.PhoneNumber = null;
            user.DeviceToken = null;
            user.PasswordHash = null;
            user.SecurityStamp = Guid.NewGuid().ToString();
            user.LockoutEnabled = true;
            user.LockoutEnd = DateTimeOffset.MaxValue;
            user.UpdatedDate = DateTimeProvider.NowIST;
            user.UpdatedBy = userId;

            await _uow.SaveAsync();
            var updateResult = await _userManager.UpdateAsync(user);
            if (!updateResult.Succeeded)
            {
                return ApiResponse.Fail(string.Join(", ", updateResult.Errors.Select(e => e.Description)));
            }

            var allAffectedUsers = new HashSet<string?> { userId };
            foreach (int roomId in touchedRooms)
            {
                var roomUsers = await _memberRepo.GetActiveMemberApplicationUserIdsAsync(roomId);
                foreach (var uid in roomUsers) allAffectedUsers.Add(uid);
                var months = await _expenseRepo.GetDistinctExpenseMonthsAsync(roomId);
                _expenseCacheService.ClearCachesOnRoomDeleted(roomId, allAffectedUsers, months);
            }
            _roomCacheService.ClearRoomsCache(allAffectedUsers);

            return ApiResponse.SuccessRes("Account deleted successfully.");
        }

        private AuthTokenResponse BuildAuthTokenResponse(
            ApplicationUser user,
            string? deviceFingerprint,
            string rawRefreshToken,
            DateTime expiresAt,
            string message)
        {
            string jwt = _tokenService.GenerateJwtToken(user, deviceFingerprint);
            bool isEncrypted = !string.IsNullOrWhiteSpace(deviceFingerprint);

            return new AuthTokenResponse
            {
                Success = true,
                Message = message,
                Token = isEncrypted ? _tokenService.EncryptTokenForClient(jwt, deviceFingerprint!) : jwt,
                RefreshToken = rawRefreshToken,
                ExpiresAt = expiresAt,
                Encrypted = isEncrypted
            };
        }

        private static UserProfileResponse MapProfile(ApplicationUser user, bool hasDeviceToken) => new()
        {
            Id = user.Id,
            UserName = user.UserName ?? string.Empty,
            FirstName = user.FirstName ?? string.Empty,
            LastName = user.LastName,
            FullName = user.DisplayName,
            Email = user.Email ?? string.Empty,
            PhoneNumber = user.PhoneNumber,
            EmailConfirmed = user.EmailConfirmed,
            HasDeviceToken = hasDeviceToken,
            UpdatedDate = user.UpdatedDate
        };
    }
}
