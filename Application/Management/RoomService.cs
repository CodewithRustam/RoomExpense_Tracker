namespace Services.Management
{
    public class RoomService : IRoomServices
    {
        private readonly IUnitOfWork _uow;
        private readonly IRoomRepository _roomRepository;
        private readonly IMemberRepository _memberRepository;
        private readonly IRoomInvitationRepository _invitationRepository;
        private readonly IExpenseRepository _expenseRepository;
        private readonly ICurrentUserService _currentUser;
        private readonly UserManager<ApplicationUser> _userManager;

        private readonly IRoomMapper _mapper;
        private readonly IRoomCacheService _cacheService;
        private readonly IExpenseCacheService _expenseCacheService;
        private readonly IEmailSender _emailSender;
        private readonly IConfiguration _configuration;
        private readonly IEmailTemplateService _emailTemplateService;
        private readonly IEmailValidationService _emailValidationService;

        public RoomService(
            IUnitOfWork uow,
            IRoomRepository roomRepository,
            IMemberRepository memberRepository,
            IRoomInvitationRepository invitationRepository,
            IExpenseRepository expenseRepository,
            ICurrentUserService currentUser,
            UserManager<ApplicationUser> userManager,
            IRoomMapper mapper,
            IRoomCacheService cacheService,
            IExpenseCacheService expenseCacheService,
            IEmailSender emailSender,
            IConfiguration configuration,
            IEmailTemplateService emailTemplateService,
            IEmailValidationService emailValidationService)
        {
            _uow = uow;
            _roomRepository = roomRepository;
            _memberRepository = memberRepository;
            _invitationRepository = invitationRepository;
            _expenseRepository = expenseRepository;
            _currentUser = currentUser;
            _userManager = userManager;
            _mapper = mapper;
            _cacheService = cacheService;
            _expenseCacheService = expenseCacheService;
            _emailSender = emailSender;
            _configuration = configuration;
            _emailTemplateService = emailTemplateService;
            _emailValidationService = emailValidationService;
        }

        public async Task<List<RoomResponse>> GetRoomsForCurrentUser(CancellationToken ct = default)
        {
            string? userId = _currentUser.UserId;
            if (string.IsNullOrEmpty(userId))
                return new List<RoomResponse>();

            if (_cacheService.TryGetRooms(userId, out var cachedRooms))
                return cachedRooms!.ToList();

            long epoch = _cacheService.GetRoomsEpoch(userId);
            var roomSummaries = await _roomRepository.GetRoomSummariesForUserAsync(userId, ct);
            var roomResponses = _mapper.MapToRoomResponses(roomSummaries).ToList();

            _cacheService.SetRooms(userId, roomResponses, epoch);
            return roomResponses;
        }

        public async Task<bool> IsValidRoomAsync(int roomId)
        {
            return await _roomRepository.IsValidRoomAsync(roomId);
        }

        public async Task<ApiResponse> CreateRoomAsync(RoomViewModel viewModel)
        {
            string currentUserId = _currentUser.UserId!;

            if (await _roomRepository.UserHasRoomWithNameAsync(viewModel.Name, currentUserId))
            {
                return ApiResponse.Fail("You are already a member of a group with this name.");
            }

            var validatedInvitees = new List<(string Email, string Name)>();
            if (viewModel.Members != null)
            {
                foreach (var invitee in viewModel.Members)
                {
                    if (string.IsNullOrWhiteSpace(invitee.Email)) continue;

                    var emailValidation = await _emailValidationService.ValidateEmailAsync(invitee.Email);
                    if (!emailValidation.IsValid)
                    {
                        return ApiResponse<int>.Fail(0, emailValidation.ErrorMessage ?? "Please enter a valid member email address.");
                    }

                    string inviteeName = string.IsNullOrWhiteSpace(invitee.Name) ? "Friend" : invitee.Name.Trim();
                    validatedInvitees.Add((emailValidation.NormalizedEmail, inviteeName));
                }
            }

            await _uow.BeginTransactionAsync();

            try
            {
                var room = new Room
                {
                    Name = viewModel.Name,
                    CreatedByUserId = currentUserId,
                    CreatedDate = DateTimeProvider.NowIST,
                    IsDeleted = false
                };

                await _roomRepository.AddAsync(room);
                await _uow.SaveAsync();

                var creatorUser = await _userManager.FindByIdAsync(currentUserId);

                var creatorMember = new Member
                {
                    RoomId = room.RoomId,
                    ApplicationUserId = currentUserId,
                    Name = creatorUser?.DisplayName,
                    Email = creatorUser?.Email,
                    IsPending = false,
                    JoinedDate = DateTimeProvider.NowIST,
                    CreatedDate = DateTimeProvider.NowIST,
                    CreatedByUserId = currentUserId
                };

                await _memberRepository.AddAsync(creatorMember);

                var invitationsToSend = new List<(string Email, string Name, string Token)>();
                var affectedUserIds = new List<string?> { currentUserId };

                if (validatedInvitees.Count > 0)
                {
                    foreach (var (normalizedEmail, inviteeName) in validatedInvitees)
                    {
                        var existingUser = await _userManager.FindByEmailAsync(normalizedEmail);
                        if (existingUser != null)
                        {
                            affectedUserIds.Add(existingUser.Id);
                        }

                        await _memberRepository.AddAsync(new Member
                        {
                            RoomId = room.RoomId,
                            ApplicationUserId = existingUser?.Id,
                            Name = inviteeName,
                            Email = normalizedEmail,
                            IsPending = true,
                            JoinedDate = DateTimeProvider.NowIST,
                            CreatedDate = DateTimeProvider.NowIST,
                            CreatedByUserId = currentUserId
                        });

                        var token = Guid.NewGuid().ToString("N");
                        await _invitationRepository.AddAsync(new RoomInvitation
                        {
                            RoomId = room.RoomId,
                            InvitedEmail = normalizedEmail,
                            InvitedName = inviteeName,
                            Token = token,
                            Status = InvitationStatus.Pending,
                            ExpiresAt = DateTimeProvider.NowIST.AddDays(7),
                            CreatedDate = DateTimeProvider.NowIST,
                            CreatedByUserId = currentUserId
                        });

                        invitationsToSend.Add((normalizedEmail, inviteeName, token));
                    }
                }

                await _uow.SaveAsync();
                await _uow.CommitTransactionAsync();

                _cacheService.ClearRoomsCache(affectedUserIds);

                var inviterName = creatorUser?.DisplayName ?? "A friend";
                foreach (var item in invitationsToSend)
                {
                    await TrySendInvitationEmailAsync(inviterName, room.Name ?? "Room", item.Token, item.Email, item.Name);
                }

                return ApiResponse<int>.SuccessRes(room.RoomId, "Room created and invitations sent successfully.");
            }
            catch (Exception ex)
            {
                await _uow.RollbackTransactionAsync();
                Serilog.Log.Error(ex, "An error occurred while creating the room and processing invitations.");
                return ApiResponse<int>.Fail(0, "An error occurred while creating the room and processing invitations.");
            }
        }

        public async Task<ApiResponse> AddMemberAsync(AddMemberViewModel viewModel)
        {
            string currentUserId = _currentUser.UserId!;

            var emailValidation = await _emailValidationService.ValidateEmailAsync(viewModel.Email);
            if (!emailValidation.IsValid)
                return ApiResponse.Fail(emailValidation.ErrorMessage ?? "Please enter a valid email address.");

            var room = await _roomRepository.GetTrackedRoomWithMembersAsync(viewModel.RoomId);
            if (room == null)
                return ApiResponse.Fail("Room not found.");

            if (!room.Members.Any(m => m.ApplicationUserId == currentUserId && !m.IsDeleted))
                return ApiResponse.Fail("You are not authorized to add members to this room.");

            var inviterUser = await _userManager.FindByIdAsync(currentUserId);
            var inviterName = inviterUser?.DisplayName ?? "A friend";

            var normalizedEmail = emailValidation.NormalizedEmail;
            var existingMember = room.Members.FirstOrDefault(m =>
                !m.IsDeleted
                && (m.IsPending || m.LeftDate == null)
                && m.Email != null
                && m.Email.Equals(normalizedEmail, StringComparison.OrdinalIgnoreCase));

            if (existingMember != null && !existingMember.IsPending)
                return ApiResponse.Fail("This user is already an active member of the room.");

            await _uow.BeginTransactionAsync();

            string token = Guid.NewGuid().ToString("N");
            string inviteeName = string.IsNullOrWhiteSpace(viewModel.Name) ? (existingMember?.Name ?? "Friend") : viewModel.Name.Trim();
            string? addedExistingUserId = null;

            try
            {
                var existingUser = await _userManager.FindByEmailAsync(normalizedEmail);
                addedExistingUserId = existingUser?.Id;

                if (existingMember == null)
                {
                    existingMember = new Member
                    {
                        RoomId = room.RoomId,
                        ApplicationUserId = existingUser?.Id,
                        Name = inviteeName,
                        Email = normalizedEmail,
                        IsPending = true,
                        JoinedDate = DateTimeProvider.NowIST,
                        CreatedDate = DateTimeProvider.NowIST,
                        CreatedByUserId = currentUserId
                    };
                    await _memberRepository.AddAsync(existingMember);
                }
                else
                {
                    existingMember.Name = inviteeName;
                    existingMember.IsPending = true;
                    existingMember.LeftDate = null;
                    if (existingUser != null && string.IsNullOrEmpty(existingMember.ApplicationUserId))
                    {
                        existingMember.ApplicationUserId = existingUser.Id;
                    }
                    existingMember.UpdatedDate = DateTimeProvider.NowIST;
                    existingMember.UpdatedByUserId = currentUserId;
                }

                var existingInvitations = await _invitationRepository.GetTrackedPendingInvitationsAsync(room.RoomId, normalizedEmail);
                foreach (var oldInvite in existingInvitations)
                {
                    oldInvite.Status = InvitationStatus.Revoked;
                    oldInvite.UpdatedDate = DateTimeProvider.NowIST;
                    oldInvite.UpdatedByUserId = currentUserId;
                }

                await _invitationRepository.AddAsync(new RoomInvitation
                {
                    RoomId = room.RoomId,
                    InvitedEmail = normalizedEmail,
                    InvitedName = inviteeName,
                    Token = token,
                    Status = InvitationStatus.Pending,
                    ExpiresAt = DateTimeProvider.NowIST.AddDays(7),
                    CreatedDate = DateTimeProvider.NowIST,
                    CreatedByUserId = currentUserId
                });

                await _uow.SaveAsync();
                await _uow.CommitTransactionAsync();

                await InvalidateRoomAndLedgerCachesAsync(
                    room.RoomId,
                    room.Members
                        .Select(m => m.ApplicationUserId)
                        .Append(addedExistingUserId)
                        .Append(currentUserId));
            }
            catch (Exception ex)
            {
                await _uow.RollbackTransactionAsync();
                Serilog.Log.Error(ex, "Error while adding member / creating invitation for {Email}", viewModel.Email);
                return ApiResponse.Fail("An error occurred while adding the member.");
            }

            bool emailSent = await TrySendInvitationEmailAsync(inviterName, room.Name ?? "Room", token, normalizedEmail, inviteeName);
            if (!emailSent)
                return ApiResponse.SuccessRes("Member added, but could not send email notification. Please check email settings.");

            return ApiResponse.SuccessRes("Invitation sent successfully! An email has been dispatched with a link to join the room.");
        }

        public async Task<ApiResponse> RemoveMemberAsync(int roomId, int memberId)
        {
            string? currentUserId = _currentUser.UserId;
            if (string.IsNullOrEmpty(currentUserId) || !await _memberRepository.IsActiveMemberAsync(roomId, currentUserId))
                return ApiResponse.Fail("You are not authorized to remove members from this room.");

            var membership = await _memberRepository.GetTrackedMembershipAsync(roomId, memberId);
            if (membership == null)
                return ApiResponse.Fail("Member not found in this room.");

            return await OffboardMembershipAsync(membership, roomId, currentUserId, "Member removed successfully.");
        }

        public async Task<ApiResponse> UpdateRoomNameAsync(int roomId, string name, CancellationToken ct = default)
        {
            string? currentUserId = _currentUser.UserId;
            if (string.IsNullOrEmpty(currentUserId))
                return ApiResponse.Fail("You are not authorized to update this room.");

            string trimmedName = name.Trim();
            if (string.IsNullOrWhiteSpace(trimmedName))
                return ApiResponse.Fail("Room name is required.");

            var room = await _roomRepository.GetTrackedRoomWithMembersAsync(roomId);
            if (room == null)
                return ApiResponse.Fail("Room not found.");

            if (!room.Members.Any(m => m.ApplicationUserId == currentUserId && !m.IsDeleted && m.LeftDate == null))
                return ApiResponse.Fail("You are not authorized to rename this room.");

            if (await _roomRepository.UserHasRoomWithNameAsync(trimmedName, currentUserId, excludeRoomId: roomId))
                return ApiResponse.Fail("You are already a member of another room with this name.");

            room.Name = trimmedName;
            room.UpdatedDate = DateTimeProvider.NowIST;
            room.UpdatedByUserId = currentUserId;
            await _uow.SaveAsync();

            var affectedUserIds = room.Members
                .Where(m => !m.IsDeleted)
                .Select(m => m.ApplicationUserId)
                .Append(currentUserId);
            await InvalidateRoomAndLedgerCachesAsync(roomId, affectedUserIds);

            return ApiResponse<object>.SuccessRes(new { roomId = room.RoomId, name = room.Name }, "Room renamed successfully.");
        }

        public async Task<ApiResponse> LeaveRoomAsync(int roomId, CancellationToken ct = default)
        {
            string? currentUserId = _currentUser.UserId;
            if (string.IsNullOrEmpty(currentUserId))
                return ApiResponse.Fail("User is not authenticated.");

            var room = await _roomRepository.GetTrackedRoomWithMembersAsync(roomId);
            if (room == null)
                return ApiResponse.Fail("Room not found.");

            var myMembership = room.Members.FirstOrDefault(m =>
                m.ApplicationUserId == currentUserId && !m.IsDeleted && m.LeftDate == null);

            if (myMembership == null)
                return ApiResponse.Fail("You are not an active member of this room.");

            int activeConfirmedMembers = room.Members.Count(m => !m.IsDeleted && m.LeftDate == null && !m.IsPending);
            if (activeConfirmedMembers <= 1)
                return ApiResponse.Fail("You are the last active member in this room. Delete the room instead.");

            return await OffboardMembershipAsync(myMembership, roomId, currentUserId, "You have left the room.");
        }

        private async Task<ApiResponse> OffboardMembershipAsync(
            Member membership,
            int roomId,
            string actorUserId,
            string successMessage)
        {
            var hasFinancialRecords = await _memberRepository.HasFinancialRecordsAsync(roomId, membership.MemberId);

            await _uow.BeginTransactionAsync();
            try
            {
                if (hasFinancialRecords)
                {
                    // Soft offboard: preserve full historical audit while excluding from future expenses
                    membership.LeftDate = DateTimeProvider.NowIST;
                }
                else
                {
                    membership.IsDeleted = true;
                    membership.LeftDate = DateTimeProvider.NowIST;
                }

                if (!string.IsNullOrWhiteSpace(membership.Email))
                {
                    var pendingInvites = await _invitationRepository.GetTrackedPendingInvitationsAsync(
                        roomId,
                        membership.Email.Trim().ToLowerInvariant());

                    foreach (var invite in pendingInvites)
                    {
                        invite.Status = InvitationStatus.Revoked;
                        invite.UpdatedDate = DateTimeProvider.NowIST;
                        invite.UpdatedByUserId = actorUserId;
                    }
                }

                await _uow.SaveAsync();
                await _uow.CommitTransactionAsync();

                var affectedUserIds = await _memberRepository.GetActiveMemberApplicationUserIdsAsync(roomId);
                await InvalidateRoomAndLedgerCachesAsync(
                    roomId,
                    affectedUserIds.Append(membership.ApplicationUserId).Append(actorUserId));

                return ApiResponse.SuccessRes(successMessage);
            }
            catch (Exception ex)
            {
                await _uow.RollbackTransactionAsync();
                Serilog.Log.Error(ex, "An error occurred while offboarding member {MemberId} from room {RoomId}", membership.MemberId, roomId);
                return ApiResponse.Fail("An error occurred while updating room membership.");
            }
        }

        public async Task<ApiResponse<InvitationDetailsResponse>> GetInvitationDetailsAsync(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
                return ApiResponse<InvitationDetailsResponse>.Fail(null!, "Invalid invitation token.");

            var invitation = await _invitationRepository.GetByTokenWithRoomAndCreatorAsync(token);
            if (invitation == null)
                return ApiResponse<InvitationDetailsResponse>.Fail(null!, "Invitation not found or invalid link.");

            bool isExpired = invitation.ExpiresAt < DateTimeProvider.NowIST;

            var inviter = !string.IsNullOrEmpty(invitation.CreatedByUserId)
                ? await _userManager.FindByIdAsync(invitation.CreatedByUserId)
                : invitation.Room.CreatedByUser;

            var existingUser = !string.IsNullOrWhiteSpace(invitation.InvitedEmail)
                ? await _userManager.FindByEmailAsync(invitation.InvitedEmail.Trim().ToLowerInvariant())
                : null;

            var response = new InvitationDetailsResponse
            {
                RoomId = invitation.RoomId,
                RoomName = invitation.Room.Name ?? "Unnamed Room",
                InviterName = inviter?.UserName ?? "A friend",
                InvitedEmail = invitation.InvitedEmail,
                InvitedName = invitation.InvitedName,
                Status = invitation.Status.ToString(),
                IsExpired = isExpired,
                ExpiresAt = invitation.ExpiresAt,
                IsRegisteredUser = existingUser != null
            };

            return ApiResponse<InvitationDetailsResponse>.SuccessRes(response, "Invitation details retrieved successfully.");
        }

        public async Task<ApiResponse<List<RoomInvitationItemResponse>>> GetPendingInvitationsForCurrentUserAsync(CancellationToken ct = default)
        {
            string? currentUserId = _currentUser.UserId;
            if (string.IsNullOrEmpty(currentUserId))
                return ApiResponse<List<RoomInvitationItemResponse>>.Fail(null, "User is not authenticated.");

            var user = await _userManager.FindByIdAsync(currentUserId);
            if (user == null || string.IsNullOrWhiteSpace(user.Email))
                return ApiResponse<List<RoomInvitationItemResponse>>.Fail(null, "User email not found.");

            var nowIst = DateTimeProvider.NowIST;
            var invites = await _invitationRepository.GetPendingInvitationsForEmailAsync(user.Email.Trim().ToLowerInvariant(), nowIst, ct);
            var items = await MapInvitationItemsAsync(invites, includeToken: true, nowIst);

            return ApiResponse<List<RoomInvitationItemResponse>>.SuccessRes(items, "Pending invitations retrieved successfully.");
        }

        public async Task<ApiResponse<List<RoomInvitationItemResponse>>> GetRoomInvitationsAsync(int roomId, CancellationToken ct = default)
        {
            string? currentUserId = _currentUser.UserId;
            if (string.IsNullOrEmpty(currentUserId) || !await _memberRepository.IsActiveMemberAsync(roomId, currentUserId))
                return ApiResponse<List<RoomInvitationItemResponse>>.Fail(null, "You are not authorized to view invitations for this room.");

            var invites = await _invitationRepository.GetInvitationsByRoomIdAsync(roomId, ct);
            var items = await MapInvitationItemsAsync(invites, includeToken: false, DateTimeProvider.NowIST, includePendingToken: true);

            return ApiResponse<List<RoomInvitationItemResponse>>.SuccessRes(items, "Room invitations retrieved successfully.");
        }

        public async Task<ApiResponse> ResendInvitationAsync(int invitationId, CancellationToken ct = default)
        {
            string? currentUserId = _currentUser.UserId;
            if (string.IsNullOrEmpty(currentUserId))
                return ApiResponse.Fail("User is not authenticated.");

            var invitation = await _invitationRepository.GetTrackedByIdWithRoomAndMembersAsync(invitationId, ct);
            if (invitation == null)
                return ApiResponse.Fail("Invitation not found.");

            if (!invitation.Room.Members.Any(m => m.ApplicationUserId == currentUserId && !m.IsDeleted && m.LeftDate == null))
                return ApiResponse.Fail("You are not authorized to resend this invitation.");

            if (invitation.Status == InvitationStatus.Accepted)
                return ApiResponse.Fail("This invitation has already been accepted.");

            if (invitation.Status == InvitationStatus.Revoked)
                return ApiResponse.Fail("Revoked invitations cannot be resent. Add the member again to send a new invitation.");

            invitation.Token = Guid.NewGuid().ToString("N");
            invitation.Status = InvitationStatus.Pending;
            invitation.ExpiresAt = DateTimeProvider.NowIST.AddDays(7);
            invitation.UpdatedDate = DateTimeProvider.NowIST;
            invitation.UpdatedByUserId = currentUserId;
            await _uow.SaveAsync();

            var inviterUser = await _userManager.FindByIdAsync(currentUserId);
            string inviterName = inviterUser?.DisplayName ?? "A friend";

            bool sent = await TrySendInvitationEmailAsync(
                inviterName,
                invitation.Room.Name ?? "Room",
                invitation.Token,
                invitation.InvitedEmail,
                invitation.InvitedName);

            string message = sent
                ? "Invitation resent successfully."
                : "Invitation renewed, but could not send email notification.";

            return ApiResponse<object>.SuccessRes(new { token = invitation.Token }, message);
        }

        public async Task<ApiResponse> RevokeInvitationAsync(int invitationId, CancellationToken ct = default)
        {
            string? currentUserId = _currentUser.UserId;
            if (string.IsNullOrEmpty(currentUserId))
                return ApiResponse.Fail("User is not authenticated.");

            var invitation = await _invitationRepository.GetTrackedByIdWithRoomAndMembersAsync(invitationId, ct);
            if (invitation == null)
                return ApiResponse.Fail("Invitation not found.");

            if (!invitation.Room.Members.Any(m => m.ApplicationUserId == currentUserId && !m.IsDeleted && m.LeftDate == null))
                return ApiResponse.Fail("You are not authorized to revoke this invitation.");

            if (invitation.Status == InvitationStatus.Accepted)
                return ApiResponse.Fail("Accepted invitations cannot be revoked. Remove the member from the room instead.");

            invitation.Status = InvitationStatus.Revoked;
            invitation.UpdatedDate = DateTimeProvider.NowIST;
            invitation.UpdatedByUserId = currentUserId;

            var pendingMember = invitation.Room.Members.FirstOrDefault(m =>
                !m.IsDeleted
                && m.IsPending
                && !string.IsNullOrWhiteSpace(m.Email)
                && string.Equals(m.Email.Trim(), invitation.InvitedEmail.Trim(), StringComparison.OrdinalIgnoreCase));

            string? invitedUserId = pendingMember?.ApplicationUserId;
            if (pendingMember != null)
            {
                bool hasFinancialRecords = await _memberRepository.HasFinancialRecordsAsync(invitation.RoomId, pendingMember.MemberId);
                if (!hasFinancialRecords)
                {
                    pendingMember.IsDeleted = true;
                }

                pendingMember.LeftDate = DateTimeProvider.NowIST;
                pendingMember.UpdatedDate = DateTimeProvider.NowIST;
                pendingMember.UpdatedByUserId = currentUserId;
            }

            await _uow.SaveAsync();

            await InvalidateRoomAndLedgerCachesAsync(
                invitation.RoomId,
                invitation.Room.Members
                    .Select(m => m.ApplicationUserId)
                    .Append(invitedUserId)
                    .Append(currentUserId));

            return ApiResponse.SuccessRes("Invitation revoked successfully.");
        }

        private async Task<List<RoomInvitationItemResponse>> MapInvitationItemsAsync(
            IReadOnlyList<RoomInvitation> invites,
            bool includeToken,
            DateTime nowIst,
            bool includePendingToken = false)
        {
            var inviterNames = new Dictionary<string, string>();
            var creatorIds = invites
                .Select(i => i.CreatedByUserId)
                .Where(id => !string.IsNullOrEmpty(id))
                .Distinct()
                .ToList();

            foreach (var creatorId in creatorIds)
            {
                var u = await _userManager.FindByIdAsync(creatorId!);
                if (u != null && !string.IsNullOrEmpty(u.DisplayName))
                {
                    inviterNames[creatorId!] = u.DisplayName;
                }
            }

            return invites.Select(i =>
            {
                bool isExpired = i.Status == InvitationStatus.Pending && i.ExpiresAt < nowIst;
                string statusText = isExpired
                    ? InvitationStatus.Expired.ToString()
                    : i.Status.ToString();

                bool exposeToken = includeToken
                    || (includePendingToken && i.Status == InvitationStatus.Pending && !isExpired);

                string inviterName = !string.IsNullOrEmpty(i.CreatedByUserId) && inviterNames.TryGetValue(i.CreatedByUserId, out var name)
                    ? name
                    : (i.Room?.CreatedByUser?.DisplayName ?? "A friend");

                var baseUrl = (_configuration["FrontendSettings:BaseUrl"] ?? "https://splitx-exp.netlify.app").TrimEnd('/');

                return new RoomInvitationItemResponse
                {
                    Id = i.Id,
                    RoomId = i.RoomId,
                    RoomName = i.Room?.Name ?? "Unnamed Room",
                    InvitedEmail = i.InvitedEmail,
                    InvitedName = i.InvitedName,
                    Token = exposeToken ? i.Token : null,
                    Status = statusText,
                    ExpiresAt = i.ExpiresAt,
                    AcceptedAt = i.AcceptedAt,
                    CreatedDate = i.CreatedDate,
                    InviterName = inviterName,
                    InviteUrl = exposeToken && !string.IsNullOrWhiteSpace(i.Token)
                        ? $"{baseUrl}/join-room?token={i.Token}"
                        : null
                };
            }).ToList();
        }

        public async Task<ApiResponse> AcceptInvitationAsync(string token, string currentUserId)
        {
            if (string.IsNullOrWhiteSpace(token))
                return ApiResponse.Fail("Invalid invitation token.");

            var invitation = await _invitationRepository.GetTrackedByTokenWithRoomAndMembersAsync(token);
            if (invitation == null)
                return ApiResponse.Fail("Invitation not found or invalid link.");

            if (invitation.Status == InvitationStatus.Accepted)
                return ApiResponse<int>.SuccessRes(invitation.RoomId, "You have already accepted this invitation.");

            if (invitation.Status == InvitationStatus.Revoked)
                return ApiResponse.Fail("This invitation has been revoked.");

            if (invitation.ExpiresAt < DateTimeProvider.NowIST)
            {
                invitation.Status = InvitationStatus.Expired;
                invitation.UpdatedDate = DateTimeProvider.NowIST;
                invitation.UpdatedByUserId = currentUserId;
                await _uow.SaveAsync();
                return ApiResponse.Fail("This invitation link has expired. Please ask for a new invite.");
            }

            var currentUser = await _userManager.FindByIdAsync(currentUserId);
            if (currentUser == null)
                return ApiResponse.Fail("User not found.");

            await _uow.BeginTransactionAsync();

            try
            {
                var normalizedEmail = invitation.InvitedEmail.Trim().ToLowerInvariant();
                var member = await _memberRepository.GetTrackedInvitationMemberAsync(invitation.RoomId, currentUserId, normalizedEmail);

                if (member != null)
                {
                    member.ApplicationUserId = currentUserId;
                    member.Email = currentUser.Email ?? normalizedEmail;
                    if (string.IsNullOrEmpty(member.Name) || member.Name == "Friend")
                    {
                        member.Name = !string.IsNullOrWhiteSpace(currentUser.DisplayName) ? currentUser.DisplayName : invitation.InvitedName;
                    }
                    member.IsPending = false;
                    member.LeftDate = null;
                    member.JoinedDate = DateTimeProvider.NowIST;
                    member.UpdatedDate = DateTimeProvider.NowIST;
                    member.UpdatedByUserId = currentUserId;
                }
                else
                {
                    await _memberRepository.AddAsync(new Member
                    {
                        RoomId = invitation.RoomId,
                        ApplicationUserId = currentUserId,
                        Name = !string.IsNullOrWhiteSpace(currentUser.DisplayName) ? currentUser.DisplayName : invitation.InvitedName,
                        Email = currentUser.Email ?? normalizedEmail,
                        IsPending = false,
                        JoinedDate = DateTimeProvider.NowIST,
                        CreatedDate = DateTimeProvider.NowIST,
                        CreatedByUserId = currentUserId
                    });
                }

                invitation.Status = InvitationStatus.Accepted;
                invitation.AcceptedAt = DateTimeProvider.NowIST;
                invitation.UpdatedDate = DateTimeProvider.NowIST;
                invitation.UpdatedByUserId = currentUserId;

                await _uow.SaveAsync();
                await _uow.CommitTransactionAsync();

                await InvalidateRoomAndLedgerCachesAsync(
                    invitation.RoomId,
                    invitation.Room.Members
                        .Select(m => m.ApplicationUserId)
                        .Append(currentUserId));

                return ApiResponse<int>.SuccessRes(invitation.RoomId, $"You have successfully joined '{invitation.Room.Name}'!");
            }
            catch (Exception ex)
            {
                await _uow.RollbackTransactionAsync();
                Serilog.Log.Error(ex, "Failed to accept invitation for token {Token} by user {UserId}", token, currentUserId);
                return ApiResponse.Fail("An error occurred while accepting the invitation.");
            }
        }

        public async Task ClaimPendingInvitationsAsync(string email, string userId)
        {
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(userId)) return;

            var normalizedEmail = email.Trim().ToLowerInvariant();
            var pendingMembers = await _memberRepository.GetTrackedPendingMembersByEmailAsync(normalizedEmail);

            foreach (var member in pendingMembers)
            {
                member.ApplicationUserId = userId;
                member.UpdatedDate = DateTimeProvider.NowIST;
                member.UpdatedByUserId = userId;
            }

            if (pendingMembers.Any())
            {
                await _uow.SaveAsync();
                _cacheService.ClearRoomsCache(userId);
            }
        }

        public async Task<ApiResponse> DeleteRoomAsync(int roomId)
        {
            string? currentUserId = _currentUser.UserId;
            if (string.IsNullOrEmpty(currentUserId))
                return ApiResponse.Fail("You are not authorized to delete this room.");

            var room = await _roomRepository.GetTrackedRoomWithMembersAsync(roomId);
            if (room == null)
                return ApiResponse.Fail("Room not found.");

            if (!room.Members.Any(m => m.ApplicationUserId == currentUserId && !m.IsDeleted))
                return ApiResponse.Fail("You are not authorized to delete this room.");

            await _uow.BeginTransactionAsync();
            try
            {
                var applicationUserIds = await _memberRepository.GetActiveMemberApplicationUserIdsAsync(roomId);
                var affectedMonths = await _expenseRepository.GetDistinctExpenseMonthsAsync(roomId);

                foreach (var member in room.Members)
                {
                    member.IsDeleted = true;
                }
                room.IsDeleted = true;

                await _uow.SaveAsync();
                await _uow.CommitTransactionAsync();

                _expenseCacheService.ClearCachesOnRoomDeleted(roomId, applicationUserIds, affectedMonths);

                return ApiResponse.SuccessRes("Room deleted successfully.");
            }
            catch (Exception ex)
            {
                await _uow.RollbackTransactionAsync();
                Serilog.Log.Error(ex, "An error occurred while deleting room {RoomId}", roomId);
                return ApiResponse.Fail("An error occurred while deleting the room.");
            }
        }

        private async Task InvalidateRoomAndLedgerCachesAsync(int roomId, IEnumerable<string?> affectedUserIds)
        {
            var affectedMonths = (await _expenseRepository.GetDistinctExpenseMonthsAsync(roomId))
                .Append(DateTimeProvider.NowIST);

            _expenseCacheService.ClearCachesOnRoomDeleted(roomId, affectedUserIds, affectedMonths);
        }

        private async Task<bool> TrySendInvitationEmailAsync(
            string inviterName,
            string roomName,
            string token,
            string recipientEmail,
            string recipientName)
        {
            var baseUrl = _configuration["FrontendSettings:BaseUrl"] ?? "https://splitx-exp.netlify.app";
            var joinUrl = $"{baseUrl}/join-room?token={token}";

            try
            {
                var (subject, body) = await _emailTemplateService.GetRoomInvitationEmailAsync(inviterName, roomName, joinUrl, recipientName);
                await _emailSender.SendEmailAsync(recipientEmail, subject, body);
                return true;
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Failed to send invitation email to {Email}", recipientEmail);
                return false;
            }
        }
    }
}
