namespace Services.Interfaces
{
    public interface IRoomCacheService
    {
        long GetRoomsEpoch(string userId);

        bool TryGetRooms(string userId, out IEnumerable<RoomResponse>? rooms);

        void SetRooms(string userId, IEnumerable<RoomResponse> rooms, long? expectedEpoch = null);

        void ClearRoomsCache(string userId);

        void ClearRoomsCache(IEnumerable<string?> userIds);
    }
}
