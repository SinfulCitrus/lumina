using Microsoft.AspNetCore.SignalR;

namespace Lumina.Server.Hubs;

public class EventsHub : Hub
{
    public override Task OnConnectedAsync() => base.OnConnectedAsync();

    // Watch Together (LAN Sync Party)
    public async Task JoinWatchRoom(string roomCode, string displayName)
    {
        var group = NormalizeRoom(roomCode);
        await Groups.AddToGroupAsync(Context.ConnectionId, group);
        await Clients.OthersInGroup(group).SendAsync("WatchRoomEvent", new
        {
            type = "joined",
            displayName,
            roomCode = group
        });
    }

    public async Task LeaveWatchRoom(string roomCode, string displayName)
    {
        var group = NormalizeRoom(roomCode);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, group);
        await Clients.OthersInGroup(group).SendAsync("WatchRoomEvent", new
        {
            type = "left",
            displayName,
            roomCode = group
        });
    }

    public Task SyncPlayback(string roomCode, string mediaItemId, double positionSeconds, bool isPlaying, string senderName)
    {
        var group = NormalizeRoom(roomCode);
        return Clients.OthersInGroup(group).SendAsync("WatchRoomSync", new
        {
            mediaItemId,
            positionSeconds,
            isPlaying,
            senderName,
            sentAtUtc = DateTime.UtcNow
        });
    }

    private static string NormalizeRoom(string code) =>
        $"watch_{code.Trim().ToUpperInvariant()}";
}
