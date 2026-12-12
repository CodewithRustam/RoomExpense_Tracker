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
            IEmailTemplateService emailTemplateService)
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
        }

        public async Task<List<RoomResponse>> GetRoomsForCurrentUser()
        {
            string? userId = _currentUser.UserId;
            if (string.IsNullOrEmpty(userId))
                return new List<RoomResponse>();

            if (_cacheService.TryGetRooms(userId, out var cachedRooms))
                return cachedRooms!.ToList();

            long epoch = _cacheService.GetRoomsEpoch(userId);
            var roomSummaries = await _roomRepository.GetRoomSummariesForUserAsync(userId);
            var roomResponses = _mapper.MapToRoomResponses(roomSummaries).ToList();

            _cacheService.SetRooms(userId, roomResponses, epoch);
            return roomResponses;
        }

        public async Task<bool> IsValidRoomAsync(int roomId)
        {
            return await _roomRepository.IsValidRoomAsync(roomId);
        }

        public async Task<RoomDetailsViewModel?> GetRoomDetails(int roomId, string? month, bool isFromSettled)
        {
            var room = await _roomRepository.GetRoomDetails(roomId, _currentUser.UserId);
            return _mapper.MapToRoomDetailsViewModel(room, month, isFromSettled);
        }

        public async Task<ApiResponse> CreateRoomAsync(RoomViewModel viewModel)
        {
            string currentUserId = _currentUser.UserId!;

            if (await _roomRepository.UserHasRoomWithNameAsync(viewModel.Name, currentUserId))
            {
                return ApiResponse.Fail("You are already a member of a group with this name.");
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
                    Name = creatorUser?.UserName,
                    Email = creatorUser?.Email,
                    IsPending = false,
                    JoinedDate = DateTimeProvider.NowIST,
                    CreatedDate = DateTimeProvider.NowIST,
                    CreatedByUserId = currentUserId
                };

                await _memberRepository.AddAsync(creatorMember);

                var invitationsToSend = new List<(string Email, string Name, string Token)>();
                var affectedUserIds = new List<string?> { currentUserId };

                if (viewModel.Members != null && viewModel.Members.Any())
                {
                    foreach (var invitee in viewModel.Members)
                    {
                        if (string.IsNullOrWhiteSpace(invitee.Email)) continue;

                        var normalizedEmail = invitee.Email.Trim().ToLowerInvariant();
                        var inviteeName = string.IsNullOrWhiteSpace(invitee.Name) ? "Friend" : invitee.Name.Trim();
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

                var inviterName = creatorUser?.UserName ?? "A friend";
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

            if (string.IsNullOrWhiteSpace(viewModel.Email))
                return ApiResponse.Fail("Email is required.");

            var room = await _roomRepository.GetTrackedRoomWithMembersAsync(viewModel.RoomId);
            if (room == null)
                return ApiResponse.Fail("Room not found.");

            if (!room.Members.Any(m => m.ApplicationUserId == currentUserId && !m.IsDeleted))
                return ApiResponse.Fail("You are not authorized to add members to this room.");

            var inviterUser = await _userManager.FindByIdAsync(currentUserId);
            var inviterName = inviterUser?.UserName ?? "A friend";

            var normalizedEmail = viewModel.Email.Trim().ToLowerInvariant();
            var existingMember = room.Members.FirstOrDefault(m =>
                !m.IsDeleted && m.Email != null && m.Email.Equals(normalizedEmail, StringComparison.OrdinalIgnoreCase));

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

                _cacheService.ClearRoomsCache(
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

            var hasFinancialRecords = await _memberRepository.HasFinancialRecordsAsync(roomId, memberId);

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

                await _uow.SaveAsync();
                await _uow.CommitTransactionAsync();

                var affectedUserIds = await _memberRepository.GetActiveMemberApplicationUserIdsAsync(roomId);
                _cacheService.ClearRoomsCache(affectedUserIds.Append(membership.ApplicationUserId));

                return ApiResponse.SuccessRes("Member removed successfully.");
            }
            catch (Exception ex)
            {
                await _uow.RollbackTransactionAsync();
                Serilog.Log.Error(ex, "An error occurred while removing member {MemberId} from room {RoomId}", memberId, roomId);
                return ApiResponse.Fail("An error occurred while removing the member.");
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
                        member.Name = currentUser.UserName ?? invitation.InvitedName;
                    }
                    member.IsPending = false;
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
                        Name = currentUser.UserName ?? invitation.InvitedName,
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

                _cacheService.ClearRoomsCache(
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
