using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;

namespace Fruvi.Api.Hubs;

/// <summary>
/// Tempo real. O cliente não escolhe canal: o servidor decide pelo login quem entra em qual grupo.
/// Visitante só recebe avisos públicos (catálogo, cupons, horários).
/// </summary>
public sealed class FruviHub(RealtimeConnections connections) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var userId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (Context.User?.Identity?.IsAuthenticated == true && !string.IsNullOrEmpty(userId))
        {
            connections.Add(userId, Context.ConnectionId, Context.Abort);
            await Groups.AddToGroupAsync(Context.ConnectionId, RealtimeEvents.UserGroup(userId));
            if (Context.User.IsInRole("admin"))
                await Groups.AddToGroupAsync(Context.ConnectionId, RealtimeEvents.StaffGroup);
        }
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>Conexões abertas por usuário, para derrubar quando a sessão é encerrada.</summary>
public sealed class RealtimeConnections
{
    private readonly ConcurrentDictionary<string, (string UserId, Action Abort)> _open = new();

    public void Add(string userId, string connectionId, Action abort) => _open[connectionId] = (userId, abort);
    public void Remove(string connectionId) => _open.TryRemove(connectionId, out _);

    public void Drop(string userId)
    {
        foreach (var (id, c) in _open)
            if (c.UserId == userId && _open.TryRemove(id, out _)) c.Abort();
    }
}

/// <summary>Único lugar que envia eventos: cada envio declara quem pode receber.</summary>
public static class RealtimeEvents
{
    public const string Name = "StateChanged";
    public const string StaffGroup = "staff";
    public static string UserGroup(string userId) => "user:" + userId;

    /// <summary>Equipe e o dono do registro. Sem dono conhecido, só a equipe.</summary>
    public static IReadOnlyList<string> Audience(string? ownerUserId) =>
        string.IsNullOrEmpty(ownerUserId) ? [StaffGroup] : [StaffGroup, UserGroup(ownerUserId)];

    /// <summary>Dado público. Nunca colocar aqui pedido, pessoa, custo ou margem.</summary>
    public static Task PublicChangedAsync(this IHubContext<FruviHub> hub, object payload, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync(Name, payload, ct);

    public static Task PrivateChangedAsync(this IHubContext<FruviHub> hub, string? ownerUserId, object payload, CancellationToken ct = default) =>
        hub.Clients.Groups(Audience(ownerUserId)).SendAsync(Name, payload, ct);

    public static Task OwnerChangedAsync(this IHubContext<FruviHub> hub, string userId, object payload, CancellationToken ct = default) =>
        string.IsNullOrEmpty(userId) ? Task.CompletedTask : hub.Clients.Group(UserGroup(userId)).SendAsync(Name, payload, ct);

    /// <summary>O estoque é público; o pedido que o mexeu não é.</summary>
    public static Task StockChangedAsync(this IHubContext<FruviHub> hub, CancellationToken ct = default) =>
        hub.PublicChangedAsync(new { area = "catalog" }, ct);
}
