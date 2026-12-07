using Microsoft.AspNetCore.SignalR;

namespace Fruvi.Api.Hubs;

/// <summary>
/// Real-time sync hub bridging the Fruvi OS Desk, Web Mobile App, and future .NET MAUI Mobile App.
/// </summary>
public sealed class FruviHub : Hub
{
    public Task JoinChannel(string channel) => Groups.AddToGroupAsync(Context.ConnectionId, channel);
    public Task LeaveChannel(string channel) => Groups.RemoveFromGroupAsync(Context.ConnectionId, channel);
}
